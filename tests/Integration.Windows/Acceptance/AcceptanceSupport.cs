using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DeviceControl.App.Windows.Actions.Audio;
using DeviceControl.App.Windows.Hotkeys;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;
using DeviceControl.Integration.Windows.Hotkeys;
using Xunit;

namespace DeviceControl.Integration.Windows.Acceptance;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AcceptanceCollection
{
    public const string Name = "M1-8 acceptance";
}

internal sealed class TempDirectory : IDisposable
{
    internal TempDirectory(string purpose)
    {
        Root = Path.Combine(
            Path.GetTempPath(),
            "devicecontrol-acceptance-" + purpose + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    internal string Root { get; }

    internal string PathFor(string name) => Path.Combine(Root, name);

    internal string WriteFile(string name, string content)
    {
        var path = PathFor(name);
        File.WriteAllText(path, content);
        return path;
    }

    internal string WriteFile(string name, byte[] content)
    {
        var path = PathFor(name);
        File.WriteAllBytes(path, content);
        return path;
    }

    public void Dispose()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!Directory.Exists(Root))
                {
                    return;
                }

                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A handler may still be flushing; retry briefly, then leave the temp folder to the OS.
                Thread.Sleep(50);
            }
        }
    }
}

internal sealed class RecordingNotificationSink : INotificationSink
{
    private readonly List<(string Title, string Message)> messages = new();
    private readonly object gate = new();

    internal IReadOnlyList<(string Title, string Message)> Messages
    {
        get
        {
            lock (gate)
            {
                return messages.ToArray();
            }
        }
    }

    internal string AllText => string.Join(
        "\n",
        Messages.Select(message => message.Title + ": " + message.Message));

    public void Show(string title, string message)
    {
        lock (gate)
        {
            messages.Add((title, message));
        }
    }
}

internal sealed class RecordingActionHandler : IActionHandler
{
    private readonly ActionHandlerResult result;
    private int callCount;

    internal RecordingActionHandler(string mechanism, ActionHandlerResult result)
    {
        Mechanism = mechanism;
        this.result = result;
    }

    public string Mechanism { get; }

    internal int CallCount => Volatile.Read(ref callCount);

    internal ActionContext? LastContext { get; private set; }

    public ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionContext context,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref callCount);
        LastContext = context;
        return ValueTask.FromResult(result);
    }
}

internal sealed class RecordingAudioPlayer : IAudioPlayer
{
    private readonly List<string> calls = new();
    private readonly object gate = new();

    internal IReadOnlyList<string> Calls
    {
        get
        {
            lock (gate)
            {
                return calls.ToArray();
            }
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            calls.Add("stop");
        }
    }

    public bool TryPlay(string filePath)
    {
        lock (gate)
        {
            calls.Add("play:" + filePath);
        }

        return true;
    }
}

internal static class AcceptanceConfig
{
    internal static ConfigAction LaunchAction(string actionId, string executable) => new()
    {
        Id = actionId,
        Type = ConfigActionType.Launch,
        Executable = executable,
        Arguments = Array.Empty<string>(),
    };

    internal static ConfigAction AudioAction(string actionId, string file) => new()
    {
        Id = actionId,
        Type = ConfigActionType.Audio,
        File = file,
    };

    internal static ConfigDocument WithTrigger(ConfigAction action, string hotkey) => new()
    {
        SchemaVersion = ConfigDocument.CurrentSchemaVersion,
        Settings = BaseSettings,
        Actions = new[] { action },
        Triggers = new[] { new ConfigTrigger { Hotkey = hotkey, Action = action.Id } },
    };

    internal static void Write(string path, ConfigDocument document) =>
        File.WriteAllText(path, JsonSerializer.Serialize(document, ConfigJson.Options) + Environment.NewLine);

    internal static void WriteRaw(string path, string text) => File.WriteAllText(path, text);

    private static ConfigSettings BaseSettings => new()
    {
        Logging = new ConfigLogging { Level = ConfigLogLevel.Info },
        Autostart = false,
    };
}

internal static class SyntheticKeys
{
    internal const int VkK = 0x4B;
    internal const int MakeK = 0x25;
    internal const int VkM = 0x4D;
    internal const int MakeM = 0x32;

    private const int MakeControl = 0x1D;
    private const int MakeAlt = 0x38;

    internal static bool PressCtrlAlt(
        RawInputHotkeyProvider provider,
        int keyVirtualKey,
        int keyMakeCode)
    {
        // The provider reads modifier state from the physical keyboard; a synthetic sequence
        // has to synthesize that state too, otherwise the modifiers are correctly treated as up.
        SyntheticPhysicalKeyboard.Instance.Hold(TestRawInput.VkControl, TestRawInput.VkAlt);
        Feed(provider, TestRawInput.VkControl, MakeControl, keyDown: true);
        Feed(provider, TestRawInput.VkAlt, MakeAlt, keyDown: true);
        var fired = Feed(provider, keyVirtualKey, keyMakeCode, keyDown: true);
        Feed(provider, keyVirtualKey, keyMakeCode, keyDown: false);
        Feed(provider, TestRawInput.VkAlt, MakeAlt, keyDown: false);
        Feed(provider, TestRawInput.VkControl, MakeControl, keyDown: false);
        SyntheticPhysicalKeyboard.Instance.Release(TestRawInput.VkControl, TestRawInput.VkAlt);
        return fired;
    }

    private static bool Feed(
        RawInputHotkeyProvider provider,
        int virtualKey,
        int makeCode,
        bool keyDown) =>
        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(virtualKey, makeCode, keyDown));
}

internal sealed class AcceptanceHost : IDisposable
{
    private readonly List<ActionCompleted> completions = new();
    private readonly List<HotkeyCombo> pressedCombos = new();
    private readonly object gate = new();
    private bool disposed;

    private AcceptanceHost(
        string configPath,
        Action<ActionHandlerRegistry>? registerHandlers,
        string? logDirectory)
    {
        Notifications = new RecordingNotificationSink();
        Hotkeys = new RawInputHotkeyProvider(SyntheticPhysicalKeyboard.Instance.IsDown, TimeSpan.FromSeconds(5));
        // The repeat guard is covered by Core tests; zero keeps acceptance sequences deterministic.
        Dispatcher = new ActionDispatcher(new ActionDispatcherOptions
        {
            RepeatGuardWindow = TimeSpan.Zero,
        });
        var effectiveLogDirectory = logDirectory
            ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath))!, "logs");
        Host = new AppHost(configPath, Hotkeys, Dispatcher, Notifications, logDirectory: effectiveLogDirectory);
        if (registerHandlers is not null)
        {
            Host.RegisterHandlers(registerHandlers);
        }

        Dispatcher.Completed += OnCompleted;
        Hotkeys.Pressed += OnPressed;
    }

    internal AppHost Host { get; }

    internal RawInputHotkeyProvider Hotkeys { get; }

    internal ActionDispatcher Dispatcher { get; }

    internal RecordingNotificationSink Notifications { get; }

    internal IReadOnlyList<ActionCompleted> Completions
    {
        get
        {
            lock (gate)
            {
                return completions.ToArray();
            }
        }
    }

    internal IReadOnlyList<HotkeyCombo> PressedCombos
    {
        get
        {
            lock (gate)
            {
                return pressedCombos.ToArray();
            }
        }
    }

    internal static AcceptanceHost Create(
        string configPath,
        Action<ActionHandlerRegistry>? registerHandlers = null,
        string? logDirectory = null) =>
        new(configPath, registerHandlers, logDirectory);

    internal bool PressCtrlAlt(int keyVirtualKey, int keyMakeCode) =>
        SyntheticKeys.PressCtrlAlt(Hotkeys, keyVirtualKey, keyMakeCode);

    internal int CompletionCountFor(string actionId) =>
        Completions.Count(completed => string.Equals(completed.ActionId, actionId, StringComparison.Ordinal));

    internal async Task<ActionCompleted> WaitForCompletionAsync(
        string actionId,
        int expectedCount = 1)
    {
        await AcceptanceSupport.WaitUntilAsync(
            () => CompletionCountFor(actionId) >= expectedCount,
            $"completion #{expectedCount} of action '{actionId}'");

        return Completions.Last(completed =>
            string.Equals(completed.ActionId, actionId, StringComparison.Ordinal));
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        try
        {
            Host.Dispose();
        }
        finally
        {
            // Idempotent: the host already stopped the listener during shutdown.
            Hotkeys.Dispose();
        }
    }

    private void OnCompleted(ActionCompleted completed)
    {
        lock (gate)
        {
            completions.Add(completed);
        }
    }

    private void OnPressed(object? sender, HotkeyPressedEventArgs args)
    {
        lock (gate)
        {
            pressedCombos.Add(args.Combo);
        }
    }
}

internal sealed record ActionLogLine(
    DateTimeOffset Timestamp,
    string Level,
    string Event,
    string ActionId,
    string Trigger,
    string Layer,
    double DurationMs,
    string Result,
    string? Message,
    string Raw);

internal static class ActionLogFile
{
    internal static IReadOnlyList<ActionLogLine> Read(string path, long offset = 0)
    {
        if (!File.Exists(path))
        {
            return Array.Empty<ActionLogLine>();
        }

        string text;
        using (var stream = new FileStream(
                   path,
                   FileMode.Open,
                   FileAccess.Read,
                   FileShare.ReadWrite | FileShare.Delete))
        {
            if (offset > stream.Length)
            {
                // The file was rotated away; start from the beginning of the new file.
                offset = 0;
            }

            stream.Seek(offset, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            text = reader.ReadToEnd();
        }

        var lines = new List<ActionLogLine>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                Assert.Fail("log line is not valid JSON: " + line);
                return lines;
            }

            using (document)
            {
                var root = document.RootElement;
                if (!string.Equals(
                        GetOptionalString(root, "event"),
                        ActionLogObserver.EventName,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                lines.Add(new ActionLogLine(
                    RequireTimestamp(root, line),
                    RequireString(root, "level", line),
                    ActionLogObserver.EventName,
                    RequireString(root, "actionId", line),
                    RequireString(root, "trigger", line),
                    RequireString(root, "layer", line),
                    RequireNumber(root, "durationMs", line),
                    RequireString(root, "result", line),
                    GetOptionalString(root, "message"),
                    line));
            }
        }

        return lines;
    }

    internal static async Task<ActionLogLine> WaitForActionAsync(
        string path,
        long offset,
        string actionId)
    {
        ActionLogLine? found = null;
        await AcceptanceSupport.WaitUntilAsync(
            () =>
            {
                found = Read(path, offset).LastOrDefault(line =>
                    string.Equals(line.ActionId, actionId, StringComparison.Ordinal));
                return found is not null;
            },
            $"the log line for action '{actionId}'");

        return found!;
    }

    private static string? GetOptionalString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string RequireString(JsonElement root, string name, string raw)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            Assert.Fail($"log line is missing the string field '{name}': {raw}");
        }

        return root.GetProperty(name).GetString()!;
    }

    private static double RequireNumber(JsonElement root, string name, string raw)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            Assert.Fail($"log line is missing the numeric field '{name}': {raw}");
        }

        return root.GetProperty(name).GetDouble();
    }

    private static DateTimeOffset RequireTimestamp(JsonElement root, string raw)
    {
        if (!root.TryGetProperty("timestamp", out var value)
            || value.ValueKind != JsonValueKind.String
            || !value.TryGetDateTimeOffset(out _))
        {
            Assert.Fail($"log line is missing an ISO-8601 'timestamp': {raw}");
        }

        return root.GetProperty("timestamp").GetDateTimeOffset();
    }
}

internal static class AcceptanceSupport
{
    internal const string WhoamiPath = @"C:\Windows\System32\whoami.exe";

    internal static async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail("Timed out after 10 seconds waiting for " + description + ".");
    }

    internal static string DescribeErrors(IReadOnlyList<ConfigError> errors) =>
        errors.Count == 0 ? "(none)" : string.Join("; ", errors.Select(error => error.ToString()));

    internal static int ParseVerifiedProcessId(ActionResult result)
    {
        var verified = result.VerifiedState;
        Assert.False(
            string.IsNullOrWhiteSpace(verified),
            "an Ok launch result must carry a verified state with the started pid, but it was empty.");

        var parts = verified!.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(
            parts.Length >= 2 && string.Equals(parts[0], "process", StringComparison.Ordinal),
            "expected the verified state 'process <pid> started (<file>)' but got: " + verified);
        Assert.True(
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var processId),
            "the verified state must contain a numeric pid, but got: " + verified);
        Assert.True(processId > 0, "the verified pid must be positive, but got: " + verified);
        Assert.NotEqual(
            Environment.ProcessId,
            processId);
        return processId;
    }

    internal static void WaitForProcessToExit(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            Assert.True(
                process.WaitForExit(10_000),
                $"process {processId} did not exit within 10 seconds; the acceptance test must not leak processes.");
        }
        catch (ArgumentException)
        {
            // Already gone: the process started and finished, which is what the test proves.
        }
    }

    internal static byte[] SilentWav(int sampleRate = 8000, int milliseconds = 100)
    {
        const short channels = 1;
        const short bitsPerSample = 16;
        var sampleCount = sampleRate * milliseconds / 1000;
        var dataLength = sampleCount * channels * bitsPerSample / 8;
        var buffer = new byte[44 + dataLength];

        Encoding.ASCII.GetBytes("RIFF").CopyTo(buffer, 0);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4), 36 + dataLength);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(buffer, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(buffer, 12);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(22), channels);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(24), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(28), sampleRate * channels * bitsPerSample / 8);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(32), (short)(channels * bitsPerSample / 8));
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(34), bitsPerSample);
        Encoding.ASCII.GetBytes("data").CopyTo(buffer, 36);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(40), dataLength);

        return buffer;
    }
}
