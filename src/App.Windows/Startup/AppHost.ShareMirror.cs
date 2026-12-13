using DeviceControl.App.Windows.Actions;
using DeviceControl.App.Windows.Actions.Audio;
using DeviceControl.App.Windows.Actions.Bluetooth;
using DeviceControl.App.Windows.Actions.Camera;
using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.App.Windows.Actions.Network;
using DeviceControl.App.Windows.Actions.Screen;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.App.Windows.Logging;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.App.Windows.Status;
using DeviceControl.App.Windows.Tray;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;
using DeviceControl.Core.Panic;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Startup;

public sealed partial class AppHost
{
    public bool OpenShareMirror(string? monitorDeviceName = null)
    {
        ThrowIfDisposed();
        var handler = Volatile.Read(ref screenHandler);
        if (handler is null)
        {
            return false;
        }

        var chosenMonitor = string.IsNullOrWhiteSpace(monitorDeviceName)
            ? ResolveDefaultShareMirrorMonitor()
            : monitorDeviceName.Trim();
        return handler.OpenShareMirror(chosenMonitor);
    }

    public void CloseShareMirror()
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        Volatile.Read(ref screenHandler)?.CloseShareMirror();
    }

    public bool ToggleShareMirror(string? monitorDeviceName = null)
    {
        ThrowIfDisposed();
        var handler = Volatile.Read(ref screenHandler);
        if (handler is null)
        {
            return false;
        }

        if (handler.IsShareMirrorOpen)
        {
            handler.CloseShareMirror();
            return false;
        }

        var chosenMonitor = string.IsNullOrWhiteSpace(monitorDeviceName)
            ? ResolveDefaultShareMirrorMonitor()
            : monitorDeviceName.Trim();
        return handler.OpenShareMirror(chosenMonitor);
    }

    public void SetShareMirrorMonitor(string? monitorDeviceName)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        Volatile.Read(ref screenHandler)?.SetShareMirrorMonitor(monitorDeviceName);
    }

    private string? ResolveDefaultShareMirrorMonitor()
    {
        try
        {
            return UiThemeStore.LoadOrDefault(AppPaths.DefaultThemePath).Theme.ShareMirrorMonitorDeviceName;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
