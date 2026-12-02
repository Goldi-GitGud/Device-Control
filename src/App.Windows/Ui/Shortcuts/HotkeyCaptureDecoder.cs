using DeviceControl.App.Windows.Hotkeys;
using DeviceControl.Core.Hotkeys;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

public enum HotkeyCaptureOutcomeKind
{
    Ignored = 0,

    PendingModifiers = 1,

    Captured = 2,

    Cleared = 3,

    Cancelled = 4,

    Invalid = 5,
}

public readonly record struct HotkeyCaptureResult(
    HotkeyCaptureOutcomeKind Kind,
    HotkeyCombo? Combo,
    HotkeyModifiers PendingModifiers,
    string? DisplayText,
    string? ErrorMessage)
{
    public bool ShouldStopRecording => Kind is HotkeyCaptureOutcomeKind.Captured
        or HotkeyCaptureOutcomeKind.Cleared
        or HotkeyCaptureOutcomeKind.Cancelled;
}

public static class HotkeyCaptureDecoder
{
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

    public static HotkeyCaptureResult ProcessKeyDown(
        Keys keyData,
        bool isRecording,
        HotkeyModifiers extraModifiers = HotkeyModifiers.None)
    {
        var virtualKey = (int)(keyData & Keys.KeyCode);
        var modifiers = ModifiersFromWinForms(keyData & Keys.Modifiers) | extraModifiers;
        return ProcessKeyDown(virtualKey, modifiers, isRecording);
    }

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
