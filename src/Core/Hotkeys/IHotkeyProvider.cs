namespace DeviceControl.Core.Hotkeys;

/// <summary>
/// Observes global hotkey presses without owning OS-specific types.
/// Start and Stop must be idempotent; <see cref="SetBindings"/> replaces the whole active
/// binding set at once so a stale binding can never fire after a configuration reload.
/// </summary>
public interface IHotkeyProvider
{
    /// <summary>Raised when a bound combo is pressed. Modifier-only presses never raise it.</summary>
    event EventHandler<HotkeyPressedEventArgs>? Pressed;

    /// <summary>True between a successful <see cref="Start"/> and <see cref="Stop"/>.</summary>
    bool IsRunning { get; }

    /// <summary>The active binding set, in the order it was supplied.</summary>
    IReadOnlyList<HotkeyBinding> Bindings { get; }

    /// <summary>Starts observing the keyboard. Calling it while running does nothing.</summary>
    void Start();

    /// <summary>Stops observing the keyboard and releases every OS resource. Safe to call twice.</summary>
    void Stop();

    /// <summary>
    /// Atomically replaces the active binding set. Combos that are not in the new set can no
    /// longer fire once this method returns.
    /// </summary>
    /// <exception cref="ArgumentException">A binding is invalid, duplicated, or has no action id.</exception>
    void SetBindings(IEnumerable<HotkeyBinding> bindings);
}
