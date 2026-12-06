namespace DeviceControl.Core.Hotkeys;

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
