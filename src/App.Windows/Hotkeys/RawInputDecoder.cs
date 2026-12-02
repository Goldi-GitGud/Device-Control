using System.Buffers.Binary;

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
    private const uint RimTypeKeyboard = 1;
    private const ushort RiKeyBreak = 0x01;
    private const ushort RiKeyE0 = 0x02;
    private const int RawKeyboardSize = 16;

    public static int HeaderSize => 8 + (IntPtr.Size * 2);

    public static int KeyboardDataSize => RawKeyboardSize;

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
}
