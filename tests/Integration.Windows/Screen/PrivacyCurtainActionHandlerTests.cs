using DeviceControl.App.Windows.Actions.Screen;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Status;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;
using DeviceControl.Integration.Windows.Tray;
using Xunit;

namespace DeviceControl.Integration.Windows.Screen;

public sealed class PrivacyCurtainActionHandlerTests
{
    [Fact]
    public async Task Execute_OffOnToggle_UpdatesSurfaceStateAndReportsHonestResults()
    {
        var surface = new FakePrivacyCurtainSurface { MonitorCount = 2 };
        using var handler = new PrivacyCurtainActionHandler(surface);
        var events = new List<bool>();
        handler.ActiveChanged += events.Add;

        var off = await handler.ExecuteAsync(Context(ConfigActionCatalog.ScreenOff), CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, off.Status);
        Assert.Equal("off", off.VerifiedState);
        Assert.True(handler.IsActive);
        Assert.Contains("2 displays", off.Message, StringComparison.Ordinal);

        var toggleOffToOn = await handler.ExecuteAsync(Context(ConfigActionCatalog.ScreenToggle), CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, toggleOffToOn.Status);
        Assert.Equal("on", toggleOffToOn.VerifiedState);
        Assert.False(handler.IsActive);

        var toggleOnToOff = await handler.ExecuteAsync(Context(ConfigActionCatalog.ScreenToggle), CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, toggleOnToOff.Status);
        Assert.Equal("off", toggleOnToOff.VerifiedState);
        Assert.True(handler.IsActive);

        // Idempotent on / off calls succeed cleanly.
        var offAgain = await handler.ExecuteAsync(Context(ConfigActionCatalog.ScreenOff), CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, offAgain.Status);
        Assert.True(handler.IsActive);

        var on = await handler.ExecuteAsync(Context(ConfigActionCatalog.ScreenOn), CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, on.Status);
        Assert.Equal("on", on.VerifiedState);
        Assert.False(handler.IsActive);

        var onAgain = await handler.ExecuteAsync(Context(ConfigActionCatalog.ScreenOn), CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, onAgain.Status);
        Assert.False(handler.IsActive);

        Assert.Equal(new[] { true, false, true, false }, events);
    }

    [Fact]
    public async Task Execute_WhenSurfaceRefusesOrThrows_ReportsFailedInsteadOfFakingOff()
    {
        var noDisplaySurface = new FakePrivacyCurtainSurface { MonitorCount = 0 };
        using var noDisplayHandler = new PrivacyCurtainActionHandler(noDisplaySurface);

        var noDisplay = await noDisplayHandler.ExecuteAsync(Context(ConfigActionCatalog.ScreenOff), CancellationToken.None);
        Assert.Equal(ActionStatus.Failed, noDisplay.Status);
        Assert.Equal("unknown", noDisplay.VerifiedState);
        Assert.False(noDisplayHandler.IsActive);

        var throwingSurface = new FakePrivacyCurtainSurface { ThrowOnShow = new InvalidOperationException("no station") };
        using var throwingHandler = new PrivacyCurtainActionHandler(throwingSurface);

        var error = await throwingHandler.ExecuteAsync(Context(ConfigActionCatalog.ScreenOff), CancellationToken.None);
        Assert.Equal(ActionStatus.Failed, error.Status);
        Assert.Contains("no station", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultProviders_IncludePrivacyCurtainProviderAndRegisterThreeActions()
    {
        var providers = DefaultHandlerProviders.Create();
        try
        {
            Assert.Contains(providers, provider => provider is PrivacyCurtainActionHandlerProvider);
        }
        finally
        {
            foreach (var item in providers)
            {
                (item as IDisposable)?.Dispose();
            }
        }

        var fake = new FakePrivacyCurtainSurface();
        using var provider = new PrivacyCurtainActionHandlerProvider(fake);
        var registry = new ActionHandlerRegistry();
        provider.RegisterHandlers(registry, new ConfigDocument());

        Assert.True(registry.TryResolve(ConfigActionCatalog.ScreenOff, out var hOff));
        Assert.True(registry.TryResolve(ConfigActionCatalog.ScreenOn, out var hOn));
        Assert.True(registry.TryResolve(ConfigActionCatalog.ScreenToggle, out var hToggle));
        Assert.Same(hOff, hOn);
        Assert.Same(hOff, hToggle);
        Assert.Equal(PrivacyCurtainActionHandler.MechanismName, hOff!.Mechanism);
    }

    [Fact]
    public async Task AppHost_TracksPrivacyCurtainInSnapshotAndDismissesOnRestoreAndShutdown()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dc-screen-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var configPath = Path.Combine(tempDir, "config.json");
        var write = ConfigWriter.Save(configPath, new ConfigDocument
        {
            Actions = new[]
            {
                new ConfigAction { Id = ConfigActionCatalog.ScreenOff, Type = ConfigActionType.Device, Device = "auto" },
                new ConfigAction { Id = ConfigActionCatalog.ScreenOn, Type = ConfigActionType.Device, Device = "auto" },
                new ConfigAction { Id = ConfigActionCatalog.ScreenToggle, Type = ConfigActionType.Device, Device = "auto" },
            },
            Triggers = new[]
            {
                new ConfigTrigger { Hotkey = "Ctrl+Alt+B", Action = ConfigActionCatalog.ScreenToggle },
            },
        });
        Assert.True(write.IsSuccess);

        var surface = new FakePrivacyCurtainSurface { MonitorCount = 1 };
        using var provider = new PrivacyCurtainActionHandlerProvider(surface);
        var host = new AppHost(
            configPath,
            new FakeHotkeyProvider(),
            new ActionDispatcher(),
            new RecordingNotificationSink(),
            handlerProviders: new IActionHandlerProvider[] { provider },
            logDirectory: Path.Combine(tempDir, "logs"));

        try
        {
            var changed = new List<bool>();
            host.PrivacyCurtainChanged += changed.Add;
            var start = host.Start();
            Assert.True(start.Success);

            var toggleResult = await host.RunActionAsync(ConfigActionCatalog.ScreenToggle, AppHost.HotkeyTrigger);
            Assert.Equal(ActionStatus.Ok, toggleResult.Status);
            Assert.True(host.IsPrivacyCurtainActive);
            Assert.Equal("Off: Screen", host.Snapshot().DeviceStatusSummary);
            Assert.Equal(new[] { true }, changed);

            _ = await host.RestoreAllAsync(CancellationToken.None);
            Assert.False(host.IsPrivacyCurtainActive);
            Assert.Equal("Devices: none off", host.Snapshot().DeviceStatusSummary);
            Assert.Equal(new[] { true, false }, changed);

            var offAgain = await host.RunActionAsync(ConfigActionCatalog.ScreenOff, AppHost.UiTrigger);
            Assert.Equal(ActionStatus.Ok, offAgain.Status);
            Assert.True(host.IsPrivacyCurtainActive);

            host.Shutdown();
            Assert.False(surface.IsActive);
            Assert.True(surface.Disposed);
        }
        finally
        {
            host.Dispose();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ActionStatusFormatter_IncludesScreenWhenPrivacyCurtainActive()
    {
        var offScreen = ActionStatusFormatter.FormatTraySummary(ActionStatusSnapshot.Empty, privacyCurtainActive: true);
        Assert.Equal("Off: Screen", offScreen);

        var allOn = new Dictionary<ConfigDeviceKind, DeviceFamilyStatus>();
        foreach (var family in ActionStatusSnapshot.V1Families)
        {
            allOn[family] = new DeviceFamilyStatus(family, VerifiedActionState.On);
        }

        var summary = ActionStatusFormatter.FormatTraySummary(new ActionStatusSnapshot(allOn), privacyCurtainActive: true);
        Assert.Equal("Off: Screen", summary);
    }

    [Fact]
    public async Task Execute_WhenSurfaceReportsImageFallbackWarning_IncludesWarningInMessageAndDetail()
    {
        const string warning = "Privacy Curtain image file was not found: 'C:\\missing.png'.";
        var surface = new FakePrivacyCurtainSurface
        {
            MonitorCount = 1,
            LastImageWarning = warning,
        };
        using var handler = new PrivacyCurtainActionHandler(surface);

        var result = await handler.ExecuteAsync(Context(ConfigActionCatalog.ScreenOff), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("off", result.VerifiedState);
        Assert.Contains("black fallback", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(warning, result.Message, StringComparison.Ordinal);
        Assert.Equal(warning, result.Detail);
    }

    private static ActionContext Context(string actionId) => new()
    {
        ActionId = actionId,
        DeviceKey = "screen",
        Layer = ActionLayer.UserSession,
        Trigger = "hotkey",
    };

    private sealed class FakePrivacyCurtainSurface : IPrivacyCurtainSurface
    {
        public int MonitorCount { get; set; } = 1;

        public Exception? ThrowOnShow { get; set; }

        public bool Disposed { get; private set; }

        public bool IsActive { get; private set; }

        public string? LastImageWarning { get; set; }

        public event Action<bool>? ActiveChanged;

        public int ShowCurtain()
        {
            if (ThrowOnShow is not null)
            {
                throw ThrowOnShow;
            }

            if (MonitorCount <= 0)
            {
                SetActive(false);
                return 0;
            }

            SetActive(true);
            return MonitorCount;
        }

        public void HideCurtain() => SetActive(false);

        public void Dispose()
        {
            HideCurtain();
            Disposed = true;
        }

        private void SetActive(bool value)
        {
            if (IsActive == value)
            {
                return;
            }

            IsActive = value;
            ActiveChanged?.Invoke(value);
        }
    }
}
