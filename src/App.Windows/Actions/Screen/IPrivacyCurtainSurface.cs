namespace DeviceControl.App.Windows.Actions.Screen;

public interface IPrivacyCurtainSurface : IDisposable
{
    bool IsActive { get; }

    event Action<bool>? ActiveChanged;

    int ShowCurtain();

    void HideCurtain();

    string? LastImageWarning => null;
}
