using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Hotkeys;
using Xunit;

namespace DeviceControl.Integration.Windows.Startup;

public sealed class TimedRestoreIntegrationTests
{
    [Fact]
    public async Task RunTimedCutAsync_SchedulesOnSuccess_AndManualRestoreCancels()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dc-timed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var configPath = Path.Combine(tempDir, "config.json");
            File.WriteAllText(configPath, "{\"schemaVersion\":1}");

            using var host = new AppHost(
                configPath,
                new NoOpHotkeyProvider(),
                new ActionDispatcher(),
                new NoOpNotificationSink(),
                logDirectory: Path.Combine(tempDir, "logs"));

            var micOffCount = 0;
            var micOnCount = 0;
            host.RegisterHandlers(registry =>
            {
                registry.Register("mic.off", new StubHandler(() =>
                {
                    Interlocked.Increment(ref micOffCount);
                    return ActionHandlerResult.Ok("Muted");
                }));
                registry.Register("mic.on", new StubHandler(() =>
                {
                    Interlocked.Increment(ref micOnCount);
                    return ActionHandlerResult.Ok("Unmuted");
                }));
                registry.Register("camera.off", new StubHandler(() => ActionHandlerResult.Failed("busy")));
            });

            Assert.True(host.Start().Success);

            var failedCut = await host.RunTimedCutAsync(
                "camera",
                "camera.off",
                "camera.on",
                "Camera",
                TimeSpan.FromMinutes(5));
            Assert.Equal(ActionStatus.Failed, failedCut.Status);
            Assert.Empty(host.GetActiveTimedRestores());

            var okCut = await host.RunTimedCutAsync(
                "mic",
                "mic.off",
                "mic.on",
                "Mic",
                TimeSpan.FromMinutes(5));
            Assert.Equal(ActionStatus.Ok, okCut.Status);
            Assert.Equal(1, micOffCount);
            var active = Assert.Single(host.GetActiveTimedRestores());
            Assert.Equal("mic", active.Key);
            Assert.Equal("mic.on", active.RestoreActionId);

            var manualRestore = await host.RunActionAsync("mic.on", "ui");
            Assert.Equal(ActionStatus.Ok, manualRestore.Status);
            Assert.Equal(1, micOnCount);
            Assert.Empty(host.GetActiveTimedRestores());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RunTimedCutAsync_FiresRestoreActionWhenDurationElapses()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dc-timed-fire-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var configPath = Path.Combine(tempDir, "config.json");
            File.WriteAllText(configPath, "{\"schemaVersion\":1}");

            using var host = new AppHost(
                configPath,
                new NoOpHotkeyProvider(),
                new ActionDispatcher(),
                new NoOpNotificationSink(),
                logDirectory: Path.Combine(tempDir, "logs"));

            var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.RegisterHandlers(registry =>
            {
                registry.Register("mic.off", new StubHandler(() => ActionHandlerResult.Ok("Muted")));
                registry.Register("mic.on", new StubHandler(() =>
                {
                    restored.TrySetResult();
                    return ActionHandlerResult.Ok("Unmuted");
                }));
            });

            Assert.True(host.Start().Success);

            var cut = await host.RunTimedCutAsync(
                "mic",
                "mic.off",
                "mic.on",
                "Mic",
                TimeSpan.FromMilliseconds(40));
            Assert.Equal(ActionStatus.Ok, cut.Status);

            await restored.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(host.GetActiveTimedRestores());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class NoOpHotkeyProvider : IHotkeyProvider
    {
        public event EventHandler<HotkeyPressedEventArgs>? Pressed
        {
            add { }
            remove { }
        }

        public bool IsRunning { get; private set; }

        public IReadOnlyList<HotkeyBinding> Bindings { get; private set; } = Array.Empty<HotkeyBinding>();

        public void Start() => IsRunning = true;

        public void Stop() => IsRunning = false;

        public void SetBindings(IEnumerable<HotkeyBinding> bindings) => Bindings = bindings.ToArray();
    }

    private sealed class NoOpNotificationSink : INotificationSink
    {
        public void Show(string title, string message)
        {
        }
    }

    private sealed class StubHandler(Func<ActionHandlerResult> invoke) : IActionHandler
    {
        public string Mechanism => "test";

        public ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(invoke());
    }
}
