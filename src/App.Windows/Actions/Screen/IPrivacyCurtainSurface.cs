namespace DeviceControl.App.Windows.Actions.Screen;

public interface IPrivacyCurtainSurface : IDisposable
{
    bool IsActive { get; }

    event Action<bool>? ActiveChanged;

    int ShowCurtain();

    void HideCurtain();

    string? LastImageWarning => null;

    bool IsShareMirrorOpen => false;

    string? ShareMirrorMonitorDeviceName => null;

    event Action<bool>? ShareMirrorChanged
    {
        add { }
        remove { }
    }

    bool OpenShareMirror(string? monitorDeviceName = null) => false;

    void CloseShareMirror()
    {
    }

    void SetShareMirrorMonitor(string? monitorDeviceName)
    {
    }
}
