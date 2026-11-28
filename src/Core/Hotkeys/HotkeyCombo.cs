namespace DeviceControl.Core.Hotkeys;

/// <summary>
/// A parsed hotkey combination. Modifier order does not matter: <c>Ctrl+Alt+M</c> and
/// <c>Alt+Ctrl+M</c> produce the same value.
/// </summary>
public readonly record struct HotkeyCombo(HotkeyModifiers Modifiers, HotkeyKey Key)
{
    /// <summary>True when at least one modifier is present.</summary>
    public bool HasModifier => Modifiers != HotkeyModifiers.None;

    /// <summary>True for F13 through F24, the function keys allowed without a modifier.</summary>
    public bool IsFunctionKeyF13ToF24 => Key is >= HotkeyKey.F13 and <= HotkeyKey.F24;

    /// <summary>
    /// The PLAN validation rule: a combo needs a modifier or an F13-F24 key, so bare
    /// letters, digits, and F1-F12 never hijack normal typing.
    /// </summary>
    public bool IsValid => HasModifier || IsFunctionKeyF13ToF24;

    /// <summary>Human-readable form, for example <c>Ctrl+Alt+M</c> or <c>Win+Shift+F24</c>.</summary>
    public string Display => HotkeyTokens.ToDisplay(this);

    /// <summary>
    /// Lowercase, token-sorted form used for duplicate detection. It matches the canonical
    /// form the configuration validator uses for trigger strings.
    /// </summary>
    public string Canonical => HotkeyTokens.ToCanonical(this);

    /// <inheritdoc />
    public override string ToString() => Display;
}
