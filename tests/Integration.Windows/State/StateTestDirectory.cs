using System.Text.Json;
using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.State;

namespace DeviceControl.Integration.Windows.State;

internal sealed class StateTestDirectory : IDisposable
{
    public StateTestDirectory()
    {
        Root = Path.Combine(
            Path.GetTempPath(),
            "DeviceControl.state.tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string StatePath => Path.Combine(Root, "state.json");

    public void WriteState(string content) => File.WriteAllText(StatePath, content);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A failing cleanup must not fail the test's actual assertion.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static StateDocument Document(params object[] entries)
    {
        var devices = entries.OfType<StateDeviceEntry>().ToArray();
        var mechanisms = entries.OfType<StateMechanismEntry>().ToArray();
        var rules = entries.OfType<StateFirewallRuleEntry>().ToArray();

        return new StateDocument
        {
            WrittenAtUtc = DateTimeOffset.UnixEpoch,
            AppInstanceId = Guid.Parse("9f1c2b7e-4a55-4c2e-9a1f-6d3f0c2b8e11"),
            Devices = devices,
            Mechanisms = mechanisms,
            FirewallRules = rules,
        };
    }

    public static string Serialize(StateDocument document) =>
        JsonSerializer.Serialize(document, StateJson.Options) + "\n";
}

internal sealed class RecordingLogger : ILogger
{
    private readonly List<LogEntry> _entries = [];
    private readonly Lock _gate = new();

    public LogLevel MinimumLevel => LogLevel.Trace;

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    public bool IsEnabled(LogLevel level) => level != LogLevel.Off;

    public void Log(LogEntry entry)
    {
        lock (_gate)
        {
            _entries.Add(entry);
        }
    }

    public void Log(LogLevel level, string message, string? eventName = null) =>
        Log(new LogEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Level = level,
            Event = eventName,
            Message = message,
        });

    public void Trace(string message, string? eventName = null) => Log(LogLevel.Trace, message, eventName);

    public void Debug(string message, string? eventName = null) => Log(LogLevel.Debug, message, eventName);

    public void Info(string message, string? eventName = null) => Log(LogLevel.Information, message, eventName);

    public void Warning(string message, string? eventName = null) => Log(LogLevel.Warning, message, eventName);

    public void Error(string message, string? eventName = null) => Log(LogLevel.Error, message, eventName);

    public void Flush()
    {
    }
}
