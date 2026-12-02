using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using DeviceControl.App.Windows.Hotkeys;
using DeviceControl.Core.Hotkeys;

namespace DeviceControl.Integration.Windows.Hotkeys;

internal static class TestRawInput
{
    internal const int VkShift = 0x10;
    internal const int VkControl = 0x11;
    internal const int VkAlt = 0x12;
    internal const int VkC = 0x43;
    internal const int VkDigit1 = 0x31;
    internal const int VkNumpad1 = 0x61;
    internal const int VkNumAdd = 0x6B;
    internal const int VkM = 0x4D;
    internal const int VkF13 = 0x7C;

    internal static byte[] Keyboard(
        int virtualKey,
        int makeCode,
        bool keyDown,
        bool extended = false,
        uint type = 1)
    {
        var headerSize = RawInputDecoder.HeaderSize;
        var buffer = new byte[headerSize + RawInputDecoder.KeyboardDataSize];

        BinaryPrimitives.WriteUInt32LittleEndian(buffer, type);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), (uint)buffer.Length);

        var keyboard = buffer.AsSpan(headerSize);
        BinaryPrimitives.WriteUInt16LittleEndian(keyboard, (ushort)makeCode);

        var flags = (ushort)(keyDown ? 0 : 0x01);
        if (extended)
        {
            flags |= 0x02;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(keyboard.Slice(2), flags);
        BinaryPrimitives.WriteUInt16LittleEndian(keyboard.Slice(4), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(keyboard.Slice(6), (ushort)virtualKey);
        BinaryPrimitives.WriteUInt32LittleEndian(keyboard.Slice(8), keyDown ? 0x0100u : 0x0101u);
        BinaryPrimitives.WriteUInt32LittleEndian(keyboard.Slice(12), 0);

        return buffer;
    }
}

internal sealed class HotkeyRegistrationHolder : IDisposable
{
    private const int HotkeyId = 1;

    private readonly MessageOnlyWindow window = new(null);
    private bool disposed;

    internal HotkeyRegistrationHolder(HotkeyCombo combo)
    {
        window.Create();

        var modifiers = VirtualKeys.ToWin32Modifiers(combo.Modifiers);
        var virtualKey = VirtualKeys.ToVirtualKey(combo.Key);
        if (!Win32.RegisterHotKey(window.Handle, HotkeyId, modifiers, virtualKey))
        {
            var error = Marshal.GetLastWin32Error();
            window.Destroy();
            throw new Win32Exception(error, $"Could not hold '{combo.Display}' for the test.");
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Win32.UnregisterHotKey(window.Handle, HotkeyId);
        window.Destroy();
    }
}
