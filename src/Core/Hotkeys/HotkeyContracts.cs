namespace DeviceControl.Core.Hotkeys;

public sealed record HotkeyBinding(HotkeyCombo Combo, string ActionId);

public readonly record struct HotkeyCombo(HotkeyModifiers Modifiers, HotkeyKey Key)
{
    public bool HasModifier => Modifiers != HotkeyModifiers.None;

    public bool IsFunctionKeyF13ToF24 => Key is >= HotkeyKey.F13 and <= HotkeyKey.F24;

    public HotkeyTriggerKind Kind => Key switch
    {
        >= HotkeyKey.MouseMiddle and <= HotkeyKey.MouseX2 => HotkeyTriggerKind.Mouse,
        >= HotkeyKey.GamepadA and <= HotkeyKey.GamepadL3R3 => HotkeyTriggerKind.Gamepad,
        >= HotkeyKey.MidiNote0 and <= HotkeyKey.MidiCC127 => HotkeyTriggerKind.Midi,
        _ => HotkeyTriggerKind.Keyboard,
    };

    public bool IsMouseButton => Kind == HotkeyTriggerKind.Mouse;

    public bool IsGamepadButton => Kind == HotkeyTriggerKind.Gamepad;

    public bool IsMidiTrigger => Kind == HotkeyTriggerKind.Midi;

    public bool IsValid => Kind switch
    {
        HotkeyTriggerKind.Mouse => true,
        HotkeyTriggerKind.Gamepad => !HasModifier,
        HotkeyTriggerKind.Midi => !HasModifier,
        _ => HasModifier || IsFunctionKeyF13ToF24,
    };

    public string Display => HotkeyTokens.ToDisplay(this);

    public string Canonical => HotkeyTokens.ToCanonical(this);

    public override string ToString() => Display;
}

public sealed record HotkeyConflict(HotkeyCombo Combo, int ErrorCode, string Message);

public sealed class HotkeyConflictReport
{
    public HotkeyConflictReport(IReadOnlyList<HotkeyConflict> conflicts)
    {
        ArgumentNullException.ThrowIfNull(conflicts);
        Conflicts = conflicts;
    }

    public static HotkeyConflictReport Clean { get; } = new(Array.Empty<HotkeyConflict>());

    public IReadOnlyList<HotkeyConflict> Conflicts { get; }

    public bool IsClean => Conflicts.Count == 0;
}

[Flags]
public enum HotkeyModifiers
{
    None = 0,

    Control = 1 << 0,

    Alt = 1 << 1,

    Shift = 1 << 2,

    Win = 1 << 3,
}

public readonly struct HotkeyParseResult
{
    private HotkeyParseResult(bool isSuccess, HotkeyCombo combo, string? error)
    {
        IsSuccess = isSuccess;
        Combo = combo;
        Error = error;
    }

    public bool IsSuccess { get; }

    public HotkeyCombo Combo { get; }

    public string? Error { get; }

    public static HotkeyParseResult Success(HotkeyCombo combo) => new(true, combo, null);

    public static HotkeyParseResult Failure(string error) => new(false, default, error);
}

public sealed class HotkeyPressedEventArgs : EventArgs
{
    public HotkeyPressedEventArgs(HotkeyCombo combo, string? actionId)
    {
        Combo = combo;
        ActionId = actionId;
    }

    public HotkeyCombo Combo { get; }

    public string? ActionId { get; }
}

public interface IHotkeyConflictChecker
{
    HotkeyConflictReport Check(IEnumerable<HotkeyCombo> combos);
}

public interface IHotkeyProvider
{
    event EventHandler<HotkeyPressedEventArgs>? Pressed;

    bool IsRunning { get; }

    IReadOnlyList<HotkeyBinding> Bindings { get; }

    void Start();

    void Stop();

    void SetBindings(IEnumerable<HotkeyBinding> bindings);
}
