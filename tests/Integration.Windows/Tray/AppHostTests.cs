using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;
using Microsoft.Win32;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class AppHostTests
{
    [Fact]
    public void Start_WithMissingConfig_DoesNotStartHotkeysAndReportsTheError()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            using var harness = CreateHost(path);

            var result = harness.Host.Start();

            Assert.False(result.Success);
            Assert.NotEmpty(result.Errors);
            Assert.Equal(0, harness.Hotkeys.StartCount);
            Assert.False(harness.Hotkeys.IsRunning);
            Assert.Contains("configuration error", harness.Sink.AllText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Reload_KeepsOldBindingsWhenTheConfigIsInvalid()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+M", "mic.toggle")));

            using var harness = CreateHost(path);
            Assert.True(harness.Host.Start().Success);
            Assert.Single(harness.Hotkeys.Bindings);

            File.WriteAllText(path, "{ this is not json }");
            var reload = harness.Host.Reload();

            Assert.False(reload.Success);
            Assert.Single(harness.Hotkeys.Bindings);
            Assert.Equal("mic.toggle", harness.Hotkeys.Bindings[0].ActionId);
            Assert.True(harness.Hotkeys.IsRunning);
            Assert.Contains("configuration error", harness.Sink.AllText, StringComparison.OrdinalIgnoreCase);

            var snapshot = harness.Host.Snapshot();
            Assert.False(snapshot.ConfigValid);
            Assert.True(snapshot.HotkeysRunning);
            Assert.Equal(1, snapshot.TriggerCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Reload_SwapsBindingsWhenTheConfigIsValid()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+M", "mic.toggle")));

            using var harness = CreateHost(path);
            Assert.True(harness.Host.Start().Success);

            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+C", "camera.toggle")));
            var reload = harness.Host.Reload();

            Assert.True(reload.Success);
            Assert.Single(harness.Hotkeys.Bindings);
            Assert.Equal("camera.toggle", harness.Hotkeys.Bindings[0].ActionId);
            Assert.Contains("Configuration reloaded", harness.Sink.AllText, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RestoreDefaultConfig_WritesTheDefaultKeepsABackupAndShowsOneMessage()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+C", "camera.toggle")));

            using var harness = CreateHost(path);
            Assert.True(harness.Host.Start().Success);
            var before = harness.Sink.Messages.Count;

            var result = harness.Host.RestoreDefaultConfig();

            Assert.True(result.Success);
            Assert.True(result.HotkeysRunning);
            Assert.Equal(2, result.TriggerCount);
            Assert.Equal(2, harness.Hotkeys.Bindings.Count);
            Assert.Contains(harness.Hotkeys.Bindings, binding => binding.ActionId == "mic.off");
            Assert.Contains(harness.Hotkeys.Bindings, binding => binding.ActionId == "mic.toggle");

            // Exactly one balloon: the restore must not also emit the plain reload message.
            Assert.Equal(before + 1, harness.Sink.Messages.Count);
            var message = harness.Sink.Messages[^1].Message;
            Assert.Contains("Default config restored", message, StringComparison.Ordinal);
            Assert.Contains(".bak-", message, StringComparison.Ordinal);
            Assert.Contains("2 hotkey(s) active", message, StringComparison.Ordinal);

            var loaded = ConfigLoader.LoadFile(path);
            Assert.True(loaded.IsSuccess, string.Join("; ", loaded.Errors));
            Assert.Equal(2, loaded.Config!.Triggers.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RestoreDefaultConfig_RecoversFromAnInvalidFile()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, "{ this is not json }");

            using var harness = CreateHost(path);
            Assert.False(harness.Host.Start().Success);
            Assert.False(harness.Hotkeys.IsRunning);

            var result = harness.Host.RestoreDefaultConfig();

            Assert.True(result.Success);
            Assert.True(result.HotkeysRunning);
            Assert.Equal(2, harness.Hotkeys.Bindings.Count);

            var restoreMessages = harness.Sink.Messages
                .Where(entry => entry.Message.Contains("Default config restored", StringComparison.Ordinal))
                .ToArray();
            Assert.Single(restoreMessages);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Start_WithUnparseableHotkey_DoesNotStartHotkeys()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            // Schema validation rejects Ctrl+Alt+A+B (a combo needs one key), and the host
            // must refuse it without starting hotkeys.
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+A+B", "mic.toggle")));

            using var harness = CreateHost(path);
            var result = harness.Host.Start();

            Assert.False(result.Success);
            Assert.Equal(0, harness.Hotkeys.StartCount);
            Assert.False(harness.Hotkeys.IsRunning);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Start_WithInvalidConfigAndInjectedLogDirectory_WritesConfigRejectedEntryIntoInjectedDirectory()
    {
        var directory = NewTempDirectory();
        var logDirectory = Path.Combine(directory, "custom-logs");
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, "{ this is not valid json }");

            using var harness = CreateHost(path, logDirectory: logDirectory);
            var result = harness.Host.Start();

            Assert.False(result.Success);
            harness.Host.Shutdown();

            Assert.True(Directory.Exists(logDirectory));
            var logFiles = Directory.GetFiles(logDirectory, "*.log", SearchOption.TopDirectoryOnly);
            Assert.NotEmpty(logFiles);
            var content = string.Join(Environment.NewLine, logFiles.Select(File.ReadAllText));
            Assert.Contains("config.rejected", content, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task HotkeyPress_DispatchesToTheRegisteredHandler()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+M", "mic.toggle")));

            using var harness = CreateHost(path);
            var handler = new RecordingActionHandler(ActionHandlerResult.Ok("muted"));
            harness.Host.RegisterHandlers(registry => registry.Register("mic.toggle", handler));

            Assert.True(harness.Host.Start().Success);
            harness.Hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle");

            await WaitUntilAsync(() => harness.Sink.Messages.Count > 0, "the handler completion notification");

            Assert.Equal(1, handler.CallCount);
            Assert.NotNull(handler.LastContext);
            Assert.Equal(ActionLayer.L2Device, handler.LastContext!.Layer);
            Assert.Equal("hotkey", handler.LastContext.Trigger);
            Assert.Equal("mic", handler.LastContext.DeviceKey);
            Assert.Contains("muted", harness.Sink.AllText, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task HotkeyPress_WithoutAHandler_FailsWithTheBuildMessage()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+M", "mic.off")));

            using var harness = CreateHost(path);
            Assert.True(harness.Host.Start().Success);
            harness.Hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.off");

            await WaitUntilAsync(() => harness.Sink.Messages.Count > 0, "the placeholder failure notification");

            Assert.Contains(
                "is not available.",
                harness.Sink.AllText,
                StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void HandlerProviders_AreRerunForEveryValidConfiguration()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+M", "mic.toggle")));

            var provider = new TestHandlerProvider();
            using var harness = CreateHost(path, providers: new[] { provider });

            Assert.True(harness.Host.Start().Success);
            Assert.Equal(1, provider.Calls);
            Assert.Single(provider.Config!.Triggers);

            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+C", "camera.toggle")));
            Assert.True(harness.Host.Reload().Success);

            Assert.Equal(2, provider.Calls);
            Assert.Single(provider.Config!.Triggers);
            Assert.True(harness.Host.Handlers.TryResolve("mic.off", out _));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Shutdown_IsIdempotentAndReleasesTheInstanceGuard()
    {
        var directory = NewTempDirectory();
        var guardName = "DeviceControl.Tests." + Guid.NewGuid().ToString("N");
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+M", "mic.toggle")));

            var guard = new SingleInstanceGuard(guardName);
            Assert.True(guard.TryAcquire());

            var harness = CreateHost(path, guard: guard);
            Assert.True(harness.Host.Start().Success);

            harness.Host.Shutdown();
            harness.Host.Shutdown();

            Assert.Equal(1, harness.Hotkeys.StopCount);
            Assert.False(harness.Hotkeys.IsRunning);

            using var next = new SingleInstanceGuard(guardName);
            Assert.True(next.TryAcquire());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Reload_WhenHotkeysCannotStart_ReportsTheFailureAndNotActiveHotkeys()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+M", "mic.toggle")));

            using var harness = CreateHost(path);
            harness.Hotkeys.ThrowOnStart = true;

            var start = harness.Host.Start();
            Assert.True(start.Success);
            Assert.False(harness.Hotkeys.IsRunning);
            Assert.Contains("Hotkeys could not start", harness.Sink.AllText, StringComparison.Ordinal);

            var reload = harness.Host.Reload();

            Assert.True(reload.Success);
            Assert.False(reload.HotkeysRunning);
            Assert.False(harness.Host.Snapshot().HotkeysRunning);
            Assert.Equal(2, harness.Hotkeys.StartCount);
            Assert.Contains(
                "hotkeys did NOT start",
                harness.Sink.Messages[^1].Message,
                StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("hotkey(s) active", harness.Sink.AllText, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Reload_WhenAProviderThrows_KeepsTheActionUnavailableAndReportsTheProvider()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+M", "mic.off")));

            var diagnostics = new RecordingDiagnostics();
            using var harness = CreateHost(
                path,
                providers: new IActionHandlerProvider[] { new ThrowingProvider() },
                diagnostics: diagnostics);

            var start = harness.Host.Start();

            Assert.True(start.Success);
            Assert.Equal(1, start.DegradedHandlerCount);
            Assert.Contains(nameof(ThrowingProvider), diagnostics.AllText, StringComparison.Ordinal);
            Assert.False(harness.Host.Handlers.TryResolve("mic.off", out _));

            harness.Hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.off");
            await WaitUntilAsync(() => harness.Sink.Messages.Count > 0, "the unavailable-action notification");
            Assert.Contains("is not available.", harness.Sink.AllText, StringComparison.Ordinal);

            var reload = harness.Host.Reload();
            Assert.True(reload.Success);
            Assert.Equal(1, reload.DegradedHandlerCount);
            Assert.Contains(
                "1 handler provider(s) failed",
                harness.Sink.Messages[^1].Message,
                StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentReloads_NeverPublishAPartialRegistry()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+M", "mic.toggle"), ("Ctrl+Alt+C", "camera.toggle")));

            using var harness = CreateHost(path, providers: new IActionHandlerProvider[] { new CountingProvider() });
            Assert.True(harness.Host.Start().Success);
            Assert.Equal(7, harness.Host.Handlers.Count);
            Assert.True(harness.Host.Handlers.TryResolve(ConfigActionCatalog.PanicAll, out _));
            Assert.True(harness.Host.Handlers.TryResolve(ConfigActionCatalog.PanicRestore, out _));

            var observed = new List<int>();
            var stop = 0;
            using var samplerStarted = new ManualResetEventSlim(false);
            var sampler = Task.Run(() =>
            {
                samplerStarted.Set();
                do
                {
                    observed.Add(harness.Host.Handlers.Count);
                    Thread.SpinWait(200);
                }
                while (Volatile.Read(ref stop) == 0);
            });

            Assert.True(samplerStarted.Wait(TimeSpan.FromSeconds(5)));

            var reloads = Enumerable.Range(0, 8)
                .Select(_ => Task.Run(() => harness.Host.Reload()))
                .ToArray();

            var results = await Task.WhenAll(reloads);
            Volatile.Write(ref stop, 1);
            await sampler;

            Assert.All(results, result => Assert.True(result.Success));
            Assert.NotEmpty(observed);
            Assert.All(observed, count => Assert.Equal(7, count));
            Assert.Equal(7, harness.Host.Handlers.Count);
            Assert.True(harness.Host.Handlers.TryResolve(ConfigActionCatalog.PanicAll, out _));
            Assert.True(harness.Host.Handlers.TryResolve(ConfigActionCatalog.PanicRestore, out _));
            Assert.Equal(2, harness.Hotkeys.Bindings.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Reload_WithAHotkeyConflict_WarnsButStillAppliesTheBindings()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+K", "mic.toggle")));

            using var harness = CreateHost(path);
            Assert.True(harness.Host.Start().Success);

            harness.Hotkeys.Conflicts = new[]
            {
                new HotkeyConflict(
                    HotkeyParser.Parse("Ctrl+Alt+K"),
                    1409,
                    "Ctrl+Alt+K is already registered"),
            };

            var reload = harness.Host.Reload();

            Assert.True(reload.Success);
            Assert.Contains(
                reload.Warnings,
                warning => warning.Contains("Ctrl+Alt+K", StringComparison.Ordinal)
                    && warning.Contains("owned by another application", StringComparison.Ordinal));
            Assert.Single(harness.Hotkeys.Bindings);
            Assert.Equal("mic.toggle", harness.Hotkeys.Bindings[0].ActionId);
            Assert.Contains("Ctrl+Alt+K", harness.Sink.Messages[^1].Message, StringComparison.Ordinal);
            Assert.Equal(1, harness.Host.Snapshot().HotkeyWarningCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Start_WithAutostart_WritesTheEffectiveConfigPathIntoTheRunValue()
    {
        var directory = NewTempDirectory();
        var keyPath = @"Software\DeviceControl.Tests\" + Guid.NewGuid().ToString("N");
        var valueName = "DeviceControl.Tests." + Guid.NewGuid().ToString("N");
        const string executable = @"C:\Program Files\Device Control\DeviceControl.App.Windows.exe";

        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(autostart: true, ("Ctrl+Alt+M", "mic.toggle")));

            var registration = new AutostartRegistration(keyPath, valueName);
            using var harness = CreateHost(
                path,
                autostart: registration,
                executablePath: executable);

            Assert.True(harness.Host.Start().Success);

            var command = registration.ReadCommand();
            Assert.Equal(
                AutostartRegistration.BuildCommand(executable, path, isDefault: false),
                command);
            Assert.Contains("--config \"" + path + "\"", command, StringComparison.Ordinal);
        }
        finally
        {
            DeleteTestKey(keyPath);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Shutdown_ReleasesTheInstanceGuardAfterTheLogIsClosed()
    {
        var directory = NewTempDirectory();
        var guardName = "DeviceControl.Tests." + Guid.NewGuid().ToString("N");
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, ConfigJson(("Ctrl+Alt+M", "mic.toggle")));

            var guard = new SingleInstanceGuard(guardName);
            Assert.True(guard.TryAcquire());

            var harness = CreateHost(path, guard: guard);
            var steps = new List<string>();
            harness.Host.ShutdownTrace = steps.Add;

            Assert.True(harness.Host.Start().Success);
            harness.Host.Shutdown();

            Assert.Equal(
                new[]
                {
                    "hotkeys-stopped",
                    "dispatcher-unsubscribed",
                    "dispatcher-disposed",
                    "log-closed",
                    "guard-released",
                },
                steps);
            Assert.False(guard.IsAcquired);

            using var next = new SingleInstanceGuard(guardName);
            Assert.True(next.TryAcquire());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("mic.off", ActionLayer.L2Device, "mic")]
    [InlineData("camera.toggle", ActionLayer.L2Device, "camera")]
    [InlineData("bluetooth.on", ActionLayer.L2Device, "bluetooth")]
    [InlineData("screen.off", ActionLayer.UserSession, "screen")]
    [InlineData("screen.on", ActionLayer.UserSession, "screen")]
    [InlineData("screen.toggle", ActionLayer.UserSession, "screen")]
    [InlineData("obs.privacy.off", ActionLayer.UserSession, "obs")]
    [InlineData("obs.privacy.on", ActionLayer.UserSession, "obs")]
    [InlineData("obs.privacy.toggle", ActionLayer.UserSession, "obs")]
    [InlineData("profile.meeting", ActionLayer.UserSession, "panic")]
    [InlineData("panic.all", ActionLayer.L2Device, "panic")]
    [InlineData("panic.restore", ActionLayer.L2Device, "panic")]
    [InlineData("launch.browser", ActionLayer.UserSession, "launch.browser")]
    [InlineData("audio.ping", ActionLayer.UserSession, "audio.ping")]
    public void LayerAndDeviceKeyFollowTheActionFamily(string actionId, ActionLayer layer, string deviceKey)
    {
        Assert.Equal(layer, AppHost.LayerFor(actionId));
        Assert.Equal(deviceKey, AppHost.DeviceKeyFor(actionId));
    }

    [Fact]
    public async Task Profiles_ExecuteIncludedMemberActionsOnDirectRunAndHotkey()
    {
        var directory = NewTempDirectory();
        var configPath = Path.Combine(directory, "config.json");
        var recorded = new List<string>();
        var gate = new object();

        var doc = new ConfigDocument
        {
            Profiles = new[]
            {
                new ConfigProfile
                {
                    Id = "profile.meeting",
                    Name = "Meeting Privacy",
                    Includes = new[] { ConfigProfileTarget.Mic, ConfigProfileTarget.Screen },
                },
            },
            Triggers = new[]
            {
                new ConfigTrigger { Hotkey = "Ctrl+Alt+F9", Action = "profile.meeting" },
            },
        };
        Assert.True(ConfigWriter.Save(configPath, doc).IsSuccess);

        var micHandler = new CallbackHandler("mic-test", () =>
        {
            lock (gate) { recorded.Add("mic.off"); }
            return ActionHandlerResult.Ok("muted");
        });
        var screenHandler = new CallbackHandler("screen-test", () =>
        {
            lock (gate) { recorded.Add("screen.off"); }
            return ActionHandlerResult.Ok("curtain-on");
        });

        using var harness = CreateHost(configPath);
        harness.Host.RegisterHandlers(registry =>
        {
            registry.Register("mic.off", micHandler);
            registry.Register("screen.off", screenHandler);
        });

        try
        {
            var start = harness.Host.Start();
            Assert.True(start.Success);

            var run = await harness.Host.RunActionAsync("profile.meeting", AppHost.UiTrigger);
            Assert.Equal(ActionStatus.Ok, run.Status);
            Assert.Equal("2/2 off", run.VerifiedState);
            lock (gate)
            {
                Assert.Contains("mic.off", recorded);
                Assert.Contains("screen.off", recorded);
            }

            // Wait past the 300 ms ActionDispatcher repeat-guard window before re-triggering via hotkey.
            await Task.Delay(350);
            harness.Hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+F9"), "profile.meeting");

            await WaitUntilAsync(
                () =>
                {
                    lock (gate)
                    {
                        return recorded.Count == 4;
                    }
                },
                "hotkey-triggered profile execution");
        }
        finally
        {
            harness.Host.Shutdown();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static HostHarness CreateHost(
        string configPath,
        IReadOnlyList<IActionHandlerProvider>? providers = null,
        SingleInstanceGuard? guard = null,
        AutostartRegistration? autostart = null,
        string? executablePath = null,
        RecordingDiagnostics? diagnostics = null,
        string? logDirectory = null)
    {
        var hotkeys = new FakeHotkeyProvider();
        var sink = new RecordingNotificationSink();
        var effectiveLogDirectory = logDirectory
            ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath))!, "logs");
        var host = new AppHost(
            configPath,
            hotkeys,
            new ActionDispatcher(),
            sink,
            autostart: autostart,
            executablePath: executablePath,
            handlerProviders: providers,
            instanceGuard: guard,
            diagnostics: diagnostics is null ? null : diagnostics.Write,
            logDirectory: effectiveLogDirectory);

        return new HostHarness(host, hotkeys, sink);
    }

    private static string ConfigJson(bool autostart, params (string Hotkey, string Action)[] triggers) =>
        ConfigJson(triggers, autostart);

    private static string ConfigJson(params (string Hotkey, string Action)[] triggers) =>
        ConfigJson(triggers, autostart: false);

    private static string ConfigJson(
        (string Hotkey, string Action)[] triggers,
        bool autostart)
    {
        var body = string.Join(
            ",",
            triggers.Select(trigger => $"{{\"hotkey\":\"{trigger.Hotkey}\",\"action\":\"{trigger.Action}\"}}"));

        return "{\"schemaVersion\":1,"
            + "\"settings\":{\"logging\":{\"level\":\"info\"},\"autostart\":" + (autostart ? "true" : "false") + "},"
            + "\"actions\":[],"
            + "\"triggers\":[" + body + "]}";
    }

    private static void DeleteTestKey(string keyPath)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        }
        catch (Exception)
        {
            // Cleanup is best effort; the unique key is never the production Run key.
        }
    }

    private static string NewTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "DeviceControl.M1-5." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.Fail("Timed out waiting for " + description + ".");
    }

    private sealed record HostHarness(
        AppHost Host,
        FakeHotkeyProvider Hotkeys,
        RecordingNotificationSink Sink) : IDisposable
    {
        public void Dispose() => Host.Shutdown();
    }

    private sealed class TestHandlerProvider : IActionHandlerProvider
    {
        public int Calls { get; private set; }

        public ConfigDocument? Config { get; private set; }

        public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config)
        {
            Calls++;
            Config = config;
            registry.Register("mic.off", new RecordingActionHandler(ActionHandlerResult.Ok("muted")));
        }
    }

    private sealed class ThrowingProvider : IActionHandlerProvider
    {
        public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config) =>
            throw new InvalidOperationException("this provider is broken");
    }

    private sealed class CountingProvider : IActionHandlerProvider
    {
        public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config)
        {
            foreach (var trigger in config.Triggers)
            {
                registry.Register(trigger.Action, new RecordingActionHandler(ActionHandlerResult.Ok("ok")));
            }
        }
    }

    private sealed class CallbackHandler(string mechanism, Func<ActionHandlerResult> onRun) : IActionHandler
    {
        public string Mechanism => mechanism;

        public ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(onRun());
    }
}
