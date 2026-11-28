using System.Buffers.Binary;

namespace DeviceControl.App.Windows.Hotkeys;

/// <summary>
/// One decoded raw keyboard event.
/// </summary>
public readonly struct RawKeyboardInput
{
    /// <summary>Creates a decoded event.</summary>
    public RawKeyboardInput(int virtualKey, int makeCode, bool isKeyDown, bool isExtended)
    {
        VirtualKey = virtualKey;
        MakeCode = makeCode;
        IsKeyDown = isKeyDown;
        IsExtended = isExtended;
    }

    /// <summary>Windows virtual-key code, for example 0x4D for the M key.</summary>
    public int VirtualKey { get; }

    /// <summary>Scan code reported by the device.</summary>
    public int MakeCode { get; }

    /// <summary>True for make (key down) events; false for break (key up) events.</summary>
    public bool IsKeyDown { get; }

    /// <summary>True when the E0 prefix was set (for example right-hand Ctrl or the arrow keys).</summary>
    public bool IsExtended { get; }

    /// <summary>True for break (key up) events.</summary>
    public bool IsKeyUp => !IsKeyDown;
}

/// <summary>
/// Decodes a <c>RAWINPUT</c> byte buffer. Pure and allocation-free so it can be exercised
/// with synthesized buffers; no real keystrokes or message loop are needed.
/// </summary>
public static class RawInputDecoder
{
    private const uint RimTypeKeyboard = 1;
    private const ushort RiKeyBreak = 0x01;
    private const ushort RiKeyE0 = 0x02;
    private const int RawKeyboardSize = 16;

    /// <summary>
    /// Size of <c>RAWINPUTHEADER</c> on this process: two 32-bit fields followed by two
    /// pointer-sized fields.
    /// </summary>
    public static int HeaderSize => 8 + (IntPtr.Size * 2);

    /// <summary>Size of <c>RAWKEYBOARD</c> in bytes.</summary>
    public static int KeyboardDataSize => RawKeyboardSize;

    /// <summary>
    /// Decodes any keyboard event from <paramref name="buffer"/>. Returns false for mouse or
    /// HID input, for truncated buffers, and for buffers whose type is not <c>RIM_TYPEKEYBOARD</c>.
    /// </summary>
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

    /// <summary>
    /// Decodes <paramref name="buffer"/> only when it is a keyboard make (key down) event.
    /// </summary>
    public static bool TryDecodeKeyDown(ReadOnlySpan<byte> buffer, out RawKeyboardInput input) =>
        TryDecode(buffer, out input) && input.IsKeyDown;
}
