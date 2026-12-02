using DeviceControl.Core.Hotkeys;

namespace DeviceControl.App.Windows.Hotkeys;

internal static class VirtualKeys
{
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkLeftShift = 0xA0;
    private const int VkRightShift = 0xA1;
    private const int VkLeftControl = 0xA2;
    private const int VkRightControl = 0xA3;
    private const int VkLeftMenu = 0xA4;
    private const int VkRightMenu = 0xA5;
    private const int VkLeftWin = 0x5B;
    private const int VkRightWin = 0x5C;

    private const int VkDigit0 = 0x30;
    private const int VkNumpad0 = 0x60;
    private const int VkA = 0x41;
    private const int VkF1 = 0x70;

    private static readonly int[] ModifierProbeKeys =
        [VkControl, VkShift, VkMenu, VkLeftWin, VkRightWin];

    internal static ReadOnlySpan<int> PhysicalModifierKeys => ModifierProbeKeys;

    internal static bool TryMapModifier(int virtualKey, out HotkeyModifiers modifier)
    {
        switch (virtualKey)
        {
            case VkShift:
            case VkLeftShift:
            case VkRightShift:
                modifier = HotkeyModifiers.Shift;
                return true;
            case VkControl:
            case VkLeftControl:
            case VkRightControl:
                modifier = HotkeyModifiers.Control;
                return true;
            case VkMenu:
            case VkLeftMenu:
            case VkRightMenu:
                modifier = HotkeyModifiers.Alt;
                return true;
            case VkLeftWin:
            case VkRightWin:
                modifier = HotkeyModifiers.Win;
                return true;
            default:
                modifier = HotkeyModifiers.None;
                return false;
        }
    }

    internal static bool TryMapKey(int virtualKey, out HotkeyKey key)
    {
        if (virtualKey is >= VkA and <= VkA + 25)
        {
            key = (HotkeyKey)((int)HotkeyKey.A + (virtualKey - VkA));
            return true;
        }

        if (virtualKey is >= VkDigit0 and <= VkDigit0 + 9)
        {
            key = (HotkeyKey)((int)HotkeyKey.Digit0 + (virtualKey - VkDigit0));
            return true;
        }

        if (virtualKey is >= VkNumpad0 and <= VkNumpad0 + 9)
        {
            key = (HotkeyKey)((int)HotkeyKey.Num0 + (virtualKey - VkNumpad0));
            return true;
        }

        if (virtualKey is >= VkF1 and <= VkF1 + 23)
        {
            key = (HotkeyKey)((int)HotkeyKey.F1 + (virtualKey - VkF1));
            return true;
        }

        HotkeyKey? named = virtualKey switch
        {
            0x20 => HotkeyKey.Space,
            0x09 => HotkeyKey.Tab,
            0x0D => HotkeyKey.Enter,
            0x1B => HotkeyKey.Escape,
            0x08 => HotkeyKey.Backspace,
            0x2E => HotkeyKey.Delete,
            0x2D => HotkeyKey.Insert,
            0x24 => HotkeyKey.Home,
            0x23 => HotkeyKey.End,
            0x21 => HotkeyKey.PageUp,
            0x22 => HotkeyKey.PageDown,
            0x25 => HotkeyKey.Left,
            0x27 => HotkeyKey.Right,
            0x26 => HotkeyKey.Up,
            0x28 => HotkeyKey.Down,
            0x6A => HotkeyKey.NumMultiply,
            0x6B => HotkeyKey.NumAdd,
            0x6D => HotkeyKey.NumSubtract,
            0x6E => HotkeyKey.NumDecimal,
            0x6F => HotkeyKey.NumDivide,
            _ => null,
        };

        if (named is { } value)
        {
            key = value;
            return true;
        }

        key = default;
        return false;
    }

    internal static uint ToVirtualKey(HotkeyKey key)
    {
        if (key is >= HotkeyKey.A and <= HotkeyKey.Z)
        {
            return (uint)(VkA + (key - HotkeyKey.A));
        }

        if (key is >= HotkeyKey.Digit0 and <= HotkeyKey.Digit9)
        {
            return (uint)(VkDigit0 + (key - HotkeyKey.Digit0));
        }

        if (key is >= HotkeyKey.Num0 and <= HotkeyKey.Num9)
        {
            return (uint)(VkNumpad0 + (key - HotkeyKey.Num0));
        }

        if (key is >= HotkeyKey.F1 and <= HotkeyKey.F24)
        {
            return (uint)(VkF1 + (key - HotkeyKey.F1));
        }

        return key switch
        {
            HotkeyKey.Space => 0x20,
            HotkeyKey.Tab => 0x09,
            HotkeyKey.Enter => 0x0D,
            HotkeyKey.Escape => 0x1B,
            HotkeyKey.Backspace => 0x08,
            HotkeyKey.Delete => 0x2E,
            HotkeyKey.Insert => 0x2D,
            HotkeyKey.Home => 0x24,
            HotkeyKey.End => 0x23,
            HotkeyKey.PageUp => 0x21,
            HotkeyKey.PageDown => 0x22,
            HotkeyKey.Left => 0x25,
            HotkeyKey.Right => 0x27,
            HotkeyKey.Up => 0x26,
            HotkeyKey.Down => 0x28,
            HotkeyKey.NumMultiply => 0x6A,
            HotkeyKey.NumAdd => 0x6B,
            HotkeyKey.NumSubtract => 0x6D,
            HotkeyKey.NumDecimal => 0x6E,
            HotkeyKey.NumDivide => 0x6F,
            _ => 0,
        };
    }

    internal static uint ToWin32Modifiers(HotkeyModifiers modifiers)
    {
        uint result = 0;
        if ((modifiers & HotkeyModifiers.Control) != 0)
        {
            result |= Win32.ModControl;
        }

        if ((modifiers & HotkeyModifiers.Alt) != 0)
        {
            result |= Win32.ModAlt;
        }

        if ((modifiers & HotkeyModifiers.Shift) != 0)
        {
            result |= Win32.ModShift;
        }

        if ((modifiers & HotkeyModifiers.Win) != 0)
        {
            result |= Win32.ModWin;
        }

        return result;
    }
}
