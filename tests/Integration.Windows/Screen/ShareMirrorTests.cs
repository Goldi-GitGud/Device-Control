using System.Drawing;
using System.Runtime.InteropServices;
using DeviceControl.App.Windows.Actions;
using DeviceControl.App.Windows.Actions.Screen;
using DeviceControl.App.Windows.Actions.Screen.Graphics;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using DeviceControl.Integration.Windows.Tray;
using Xunit;

namespace DeviceControl.Integration.Windows.Screen;

public sealed class ShareMirrorTests
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowDisplayAffinity(nint hWnd, out uint dwAffinity);

    [Fact]
    public void MonitorEnumerator_ReturnsAtLeastOneMonitorWithPrimaryAndValidBounds()
    {
        var monitors = MonitorEnumerator.Enumerate();
        Assert.NotEmpty(monitors);
        Assert.Contains(monitors, m => m.IsPrimary);

        foreach (var monitor in monitors)
        {
            Assert.NotEqual(0, monitor.HMonitor);
            Assert.False(string.IsNullOrWhiteSpace(monitor.DeviceName));
            Assert.False(string.IsNullOrWhiteSpace(monitor.FriendlyName));
            Assert.True(monitor.Bounds.Width > 0);
            Assert.True(monitor.Bounds.Height > 0);
        }
    }

    [Fact]
    public void MonitorEnumerator_ResolveMonitor_MatchesPreferredDeviceOrFallsBackToPrimary()
    {
        var secondary = new MonitorDescriptor(new nint(2), @"\\.\DISPLAY2", "Display 2 (1920x1080)", new Rectangle(1920, 0, 1920, 1080), false);
        var primary = new MonitorDescriptor(new nint(1), @"\\.\DISPLAY1", "Display 1 (Primary, 2560x1440)", new Rectangle(0, 0, 2560, 1440), true);
        var list = new[] { secondary, primary };

        var matched = MonitorEnumerator.ResolveMonitor(list, @"\\.\display2");
        Assert.Same(secondary, matched);

        var missing = MonitorEnumerator.ResolveMonitor(list, @"\\.\DISPLAY99");
        Assert.Same(primary, missing);

        var defaultPick = MonitorEnumerator.ResolveMonitor(list, null);
        Assert.Same(primary, defaultPick);
    }

    [Fact]
    public void UiThemeStore_RoundTripsShareMirrorMonitorDeviceName_AndRejectsInvalidValues()
    {
        using var dir = new TempShareMirrorDirectory();
        var themePath = dir.PathFor("theme.json");

        var saved = UiTheme.Dark with
        {
            ShareMirrorMonitorDeviceName = @"  \\.\DISPLAY2  ",
        };
        UiThemeStore.Save(themePath, saved);

        var loaded = UiThemeStore.LoadOrDefault(themePath);
        Assert.True(loaded.LoadedFromFile, loaded.Warning);
        Assert.Equal(@"\\.\DISPLAY2", loaded.Theme.ShareMirrorMonitorDeviceName);

        var tooLong = UiTheme.SystemDefault with
        {
            ShareMirrorMonitorDeviceName = new string('A', 257),
        };
        var errors = UiThemeColors.ValidateErrors(tooLong);
        Assert.Contains(errors, e => e.Path == "$.theme.shareMirrorMonitorDeviceName");

        var withNull = UiTheme.SystemDefault with
        {
            ShareMirrorMonitorDeviceName = "BAD\0DEV",
        };
        Assert.NotEmpty(UiThemeColors.ValidateErrors(withNull));
    }

    [Fact]
    public void WindowsPrivacyCurtainSurface_ShareMirror_NeverExcludesFromCapture_AndAppliesViewerOnlyCurtain()
    {
        var diagnostics = new List<string>();
        using var surface = new WindowsPrivacyCurtainSurface(
            diagnostics.Add,
            () => PrivacyCurtainVisualOptions.DefaultBlack);

        var mirrorChanges = new List<bool>();
        var activeChanges = new List<bool>();
        surface.ShareMirrorChanged += mirrorChanges.Add;
        surface.ActiveChanged += activeChanges.Add;

        var opened = surface.OpenShareMirror();
        try
        {
            Assert.True(opened);
            Assert.True(surface.IsShareMirrorOpen);
            Assert.NotEqual(0, surface.ShareMirrorHandleForTest);

            Assert.True(GetWindowDisplayAffinity(surface.ShareMirrorHandleForTest, out var affinity));
            Assert.Equal(0u, affinity);

            var covered = surface.ShowCurtain();
            Assert.Equal(1, covered);
            Assert.True(surface.IsActive);
            Assert.Equal(0, surface.OverlayFormCountForTest);

            surface.HideCurtain();
            Assert.False(surface.IsActive);
            Assert.True(surface.IsShareMirrorOpen);
        }
        finally
        {
            surface.CloseShareMirror();
        }

        Assert.False(surface.IsShareMirrorOpen);
        Assert.Equal(0, surface.ShareMirrorHandleForTest);
        Assert.Contains(true, mirrorChanges);
        Assert.Contains(false, mirrorChanges);
        Assert.Contains(true, activeChanges);
        Assert.Contains(false, activeChanges);
    }

    [Fact]
    public void AppHost_ToggleShareMirror_AndShutdownClosesMirrorCleanly()
    {
        using var dir = new TempShareMirrorDirectory();
        var configPath = dir.PathFor("config.json");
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

        var surface = new FakeShareMirrorSurface();
        using var provider = new PrivacyCurtainActionHandlerProvider(surface);
        using var host = new AppHost(
            configPath,
            new FakeHotkeyProvider(),
            new ActionDispatcher(),
            new RecordingNotificationSink(),
            handlerProviders: new IActionHandlerProvider[] { provider },
            logDirectory: dir.PathFor("logs"));

        var changed = new List<bool>();
        host.ShareMirrorChanged += changed.Add;
        Assert.True(host.Start().Success);

        Assert.True(host.ToggleShareMirror(@"\\.\DISPLAY2"));
        Assert.True(host.IsShareMirrorOpen);
        Assert.Equal(@"\\.\DISPLAY2", surface.ShareMirrorMonitorDeviceName);
        Assert.Equal(new[] { true }, changed);

        host.SetShareMirrorMonitor(@"\\.\DISPLAY1");
        Assert.Equal(@"\\.\DISPLAY1", surface.ShareMirrorMonitorDeviceName);

        Assert.False(host.ToggleShareMirror());
        Assert.False(host.IsShareMirrorOpen);
        Assert.Equal(new[] { true, false }, changed);

        Assert.True(host.OpenShareMirror(@"\\.\DISPLAY1"));
        Assert.True(host.IsShareMirrorOpen);

        host.Shutdown();
        Assert.False(surface.IsShareMirrorOpen);
        Assert.True(surface.Disposed);
    }

    private sealed class FakeShareMirrorSurface : IPrivacyCurtainSurface
    {
        public bool IsActive { get; private set; }

        public bool IsShareMirrorOpen { get; private set; }

        public string? ShareMirrorMonitorDeviceName { get; private set; }

        public bool Disposed { get; private set; }

        public event Action<bool>? ActiveChanged;

        public event Action<bool>? ShareMirrorChanged;

        public int ShowCurtain()
        {
            IsActive = true;
            ActiveChanged?.Invoke(true);
            return 1;
        }

        public void HideCurtain()
        {
            IsActive = false;
            ActiveChanged?.Invoke(false);
        }

        public bool OpenShareMirror(string? monitorDeviceName = null)
        {
            ShareMirrorMonitorDeviceName = monitorDeviceName;
            IsShareMirrorOpen = true;
            ShareMirrorChanged?.Invoke(true);
            return true;
        }

        public void CloseShareMirror()
        {
            if (!IsShareMirrorOpen)
            {
                return;
            }

            IsShareMirrorOpen = false;
            ShareMirrorChanged?.Invoke(false);
        }

        public void SetShareMirrorMonitor(string? monitorDeviceName)
        {
            ShareMirrorMonitorDeviceName = monitorDeviceName;
        }

        public void Dispose()
        {
            Disposed = true;
            CloseShareMirror();
        }
    }

    private sealed class TempShareMirrorDirectory : IDisposable
    {
        public TempShareMirrorDirectory()
        {
            Root = Path.Combine(Path.GetTempPath(), "dc-share-mirror-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string PathFor(string fileName) => Path.Combine(Root, fileName);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
