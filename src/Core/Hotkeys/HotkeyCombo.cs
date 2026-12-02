namespace DeviceControl.Core.Hotkeys;

public readonly record struct HotkeyCombo(HotkeyModifiers Modifiers, HotkeyKey Key)
{
    public bool HasModifier => Modifiers != HotkeyModifiers.None;

    public bool IsFunctionKeyF13ToF24 => Key is >= HotkeyKey.F13 and <= HotkeyKey.F24;

    public bool IsValid => HasModifier || IsFunctionKeyF13ToF24;

    public string Display => HotkeyTokens.ToDisplay(this);

    public string Canonical => HotkeyTokens.ToCanonical(this);

    public override string ToString() => Display;
}
