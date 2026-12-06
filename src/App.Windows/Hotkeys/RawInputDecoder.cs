using System.Buffers.Binary;
using DeviceControl.Core.Hotkeys;

namespace DeviceControl.App.Windows.Hotkeys;

public readonly struct RawKeyboardInput
{
    public RawKeyboardInput(int virtualKey, int makeCode, bool isKeyDown, bool isExtended)
    {
        VirtualKey = virtualKey;
        MakeCode = makeCode;
        IsKeyDown = isKeyDown;
        IsExtended = isExtended;
    }

    public int VirtualKey { get; }

    public int MakeCode { get; }

    public bool IsKeyDown { get; }

    public bool IsExtended { get; }

    public bool IsKeyUp => !IsKeyDown;
}

public static class RawInputDecoder
{
    private const uint RimTypeMouse = 0;
    private const uint RimTypeKeyboard = 1;
    private const ushort RiKeyBreak = 0x01;
    private const ushort RiKeyE0 = 0x02;
    private const ushort RiMouseMiddleButtonDown = 0x0010;
    private const ushort RiMouseButton4Down = 0x0040;
    private const ushort RiMouseButton5Down = 0x0100;
    private const int RawKeyboardSize = 16;
    private const int RawMouseSize = 24;

    public static int HeaderSize => 8 + (IntPtr.Size * 2);

    public static int KeyboardDataSize => RawKeyboardSize;

    public static int MouseDataSize => RawMouseSize;

    public static bool TryDecode(ReadOnlySpan<byte> buffer, out RawKeyboardInput input)
    {
        input = default;

        if (buffer.Length < HeaderSize + RawKeyboardSize)
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(buffer) != RimTypeKeyboard)
        {
            return false;
        }

        var keyboard = buffer.Slice(HeaderSize, RawKeyboardSize);
        var makeCode = BinaryPrimitives.ReadUInt16LittleEndian(keyboard);
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(keyboard.Slice(2));
        var virtualKey = BinaryPrimitives.ReadUInt16LittleEndian(keyboard.Slice(6));

        if (virtualKey == 0)
        {
            return false;
        }

        var isKeyDown = (flags & RiKeyBreak) == 0;
        var isExtended = (flags & RiKeyE0) != 0;
        input = new RawKeyboardInput(virtualKey, makeCode, isKeyDown, isExtended);
        return true;
    }

    public static bool TryDecodeKeyDown(ReadOnlySpan<byte> buffer, out RawKeyboardInput input) =>
        TryDecode(buffer, out input) && input.IsKeyDown;

    public static bool TryDecodeMouseButtonFlags(ReadOnlySpan<byte> buffer, out ushort buttonFlags)
    {
        buttonFlags = 0;

        if (buffer.Length < HeaderSize + RawMouseSize)
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(buffer) != RimTypeMouse)
        {
            return false;
        }

        // RAWMOUSE: usFlags (2 bytes @ 0), padding/alignment (2 bytes), ulButtons / usButtonFlags (2 bytes @ 4).
        buttonFlags = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(HeaderSize + 4, 2));
        return true;
    }

    public static IReadOnlyList<HotkeyKey> EnumeratePressedMouseButtons(ushort buttonFlags)
    {
        if (buttonFlags == 0)
        {
            return Array.Empty<HotkeyKey>();
        }

        var buttons = new List<HotkeyKey>(3);
        if ((buttonFlags & RiMouseButton4Down) != 0)
        {
            buttons.Add(HotkeyKey.MouseX1);
        }

        if ((buttonFlags & RiMouseButton5Down) != 0)
        {
            buttons.Add(HotkeyKey.MouseX2);
        }

        if ((buttonFlags & RiMouseMiddleButtonDown) != 0)
        {
            buttons.Add(HotkeyKey.MouseMiddle);
        }

        return buttons;
    }
}
