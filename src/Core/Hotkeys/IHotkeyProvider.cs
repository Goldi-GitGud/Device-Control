namespace DeviceControl.Core.Hotkeys;

public interface IHotkeyProvider
{
    event EventHandler<HotkeyPressedEventArgs>? Pressed;

    bool IsRunning { get; }

    IReadOnlyList<HotkeyBinding> Bindings { get; }

    void Start();

    void Stop();

    void SetBindings(IEnumerable<HotkeyBinding> bindings);
}
