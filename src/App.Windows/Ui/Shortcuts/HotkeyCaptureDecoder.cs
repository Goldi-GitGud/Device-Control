using DeviceControl.App.Windows.Hotkeys;
using DeviceControl.Core.Hotkeys;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

/// <summary>
/// Outcome of decoding one key press inside a shortcut capture control.
/// </summary>
public enum HotkeyCaptureOutcomeKind
{
    /// <summary>Recording is not armed; normal control input should proceed untouched.</summary>
    Ignored = 0,

    /// <summary>One or more modifier keys are held without a final non-modifier key.</summary>
    PendingModifiers = 1,

    /// <summary>A valid hotkey combination was captured.</summary>
    Captured = 2,

    /// <summary>Backspace or Delete cleared the current shortcut while armed.</summary>
    Cleared = 3,

    /// <summary>Escape cancelled recording without modifying the prior shortcut.</summary>
    Cancelled = 4,

    /// <summary>The pressed key is unsupported or invalid without a modifier.</summary>
    Invalid = 5,
}

/// <summary>
/// Result produced by <see cref="HotkeyCaptureDecoder"/> for a key-down event.
/// </summary>
public readonly record struct HotkeyCaptureResult(
    HotkeyCaptureOutcomeKind Kind,
    HotkeyCombo? Combo,
    HotkeyModifiers PendingModifiers,
    string? DisplayText,
    string? ErrorMessage)
{
    /// <summary>True when recording mode should disarm after handling this key.</summary>
    public bool ShouldStopRecording => Kind is HotkeyCaptureOutcomeKind.Captured
        or HotkeyCaptureOutcomeKind.Cleared
        or HotkeyCaptureOutcomeKind.Cancelled;
}

/// <summary>
/// Pure key-capture decoder that translates Win32 virtual keys and WinForms <see cref="Keys"/>
/// into <see cref="HotkeyCombo"/> captures using <see cref="VirtualKeys"/> and <see cref="HotkeyParser"/>.
/// </summary>
public static class HotkeyCaptureDecoder
{
    /// <summary>
    /// Decodes a key-down event represented by <paramref name="virtualKey"/> and
    /// <paramref name="activeModifiers"/> when recording is armed or disarmed.
    /// </summary>
    public static HotkeyCaptureResult ProcessKeyDown(
        int virtualKey,
        HotkeyModifiers activeModifiers,
        bool isRecording)
    {
        if (!isRecording)
        {
            return new HotkeyCaptureResult(
                HotkeyCaptureOutcomeKind.Ignored,
                Combo: null,
                PendingModifiers: HotkeyModifiers.None,
                DisplayText: null,
                ErrorMessage: null);
        }

        if (VirtualKeys.TryMapModifier(virtualKey, out var pressedModifier))
        {
            var combined = activeModifiers | pressedModifier;
            return new HotkeyCaptureResult(
                HotkeyCaptureOutcomeKind.PendingModifiers,
                Combo: null,
                PendingModifiers: combined,
                DisplayText: FormatPendingModifiers(combined),
                ErrorMessage: null);
        }

        if (VirtualKeys.TryMapKey(virtualKey, out var key))
        {
            if (activeModifiers == HotkeyModifiers.None)
            {
                if (key == HotkeyKey.Escape)
                {
                    return new HotkeyCaptureResult(
                        HotkeyCaptureOutcomeKind.Cancelled,
                        Combo: null,
                        PendingModifiers: HotkeyModifiers.None,
                        DisplayText: null,
                        ErrorMessage: null);
                }

                if (key is HotkeyKey.Backspace or HotkeyKey.Delete)
                {
                    return new HotkeyCaptureResult(
                        HotkeyCaptureOutcomeKind.Cleared,
                        Combo: null,
                        PendingModifiers: HotkeyModifiers.None,
                        DisplayText: string.Empty,
                        ErrorMessage: null);
                }
            }

            var combo = new HotkeyCombo(activeModifiers, key);
            if (!HotkeyParser.IsValid(combo, out var validationError))
            {
                return new HotkeyCaptureResult(
                    HotkeyCaptureOutcomeKind.Invalid,
                    Combo: null,
                    PendingModifiers: activeModifiers,
                    DisplayText: null,
                    ErrorMessage: validationError);
            }

            return new HotkeyCaptureResult(
                HotkeyCaptureOutcomeKind.Captured,
                Combo: combo,
                PendingModifiers: HotkeyModifiers.None,
                DisplayText: combo.Display,
                ErrorMessage: null);
        }

        return new HotkeyCaptureResult(
            HotkeyCaptureOutcomeKind.Invalid,
            Combo: null,
            PendingModifiers: activeModifiers,
            DisplayText: null,
            ErrorMessage: $"Key 0x{virtualKey:X2} is not a supported hotkey key.");
    }

    /// <summary>
    /// Decodes a WinForms <see cref="Keys"/> value plus optional extra modifiers (such as Win).
    /// </summary>
    public static HotkeyCaptureResult ProcessKeyDown(
        Keys keyData,
        bool isRecording,
        HotkeyModifiers extraModifiers = HotkeyModifiers.None)
    {
        var virtualKey = (int)(keyData & Keys.KeyCode);
        var modifiers = ModifiersFromWinForms(keyData & Keys.Modifiers) | extraModifiers;
        return ProcessKeyDown(virtualKey, modifiers, isRecording);
    }

    /// <summary>
    /// Extracts <see cref="HotkeyModifiers"/> from WinForms <see cref="Keys"/> modifier flags.
    /// </summary>
    public static HotkeyModifiers ModifiersFromWinForms(Keys modifiers)
    {
        var result = HotkeyModifiers.None;
        if ((modifiers & Keys.Control) != 0)
        {
            result |= HotkeyModifiers.Control;
        }

        if ((modifiers & Keys.Alt) != 0)
        {
            result |= HotkeyModifiers.Alt;
        }

        if ((modifiers & Keys.Shift) != 0)
        {
            result |= HotkeyModifiers.Shift;
        }

        return result;
    }

    /// <summary>
    /// Formats pending held modifiers for live preview without finalizing a combo.
    /// </summary>
    public static string FormatPendingModifiers(HotkeyModifiers modifiers)
    {
        if (modifiers == HotkeyModifiers.None)
        {
            return string.Empty;
        }

        var parts = new List<string>(4);
        if ((modifiers & HotkeyModifiers.Win) != 0)
        {
            parts.Add("Win");
        }

        if ((modifiers & HotkeyModifiers.Control) != 0)
        {
            parts.Add("Ctrl");
        }

        if ((modifiers & HotkeyModifiers.Alt) != 0)
        {
            parts.Add("Alt");
        }

        if ((modifiers & HotkeyModifiers.Shift) != 0)
        {
            parts.Add("Shift");
        }

        return string.Join('+', parts) + "+...";
    }
}
