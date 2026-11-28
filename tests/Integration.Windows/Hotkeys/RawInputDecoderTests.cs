using System.Buffers.Binary;
using DeviceControl.App.Windows.Hotkeys;
using Xunit;

namespace DeviceControl.Integration.Windows.Hotkeys;

public sealed class RawInputDecoderTests
{
    [Fact]
    public void HeaderSize_IsPinnedToTheX64RawInputLayout()
    {
        // The synthetic buffers below and in TestRawInput must not be able to hide a wrong
        // production constant: RAWINPUTHEADER is 24 bytes on x64.
        Assert.Equal(24, RawInputDecoder.HeaderSize);
        Assert.Equal(16, RawInputDecoder.KeyboardDataSize);
    }

    [Fact]
    public void TryDecode_ReadsTheX64LayoutAtLiteralOffsets()
    {
        // Literal x64 RAWINPUT layout, deliberately independent of RawInputDecoder constants:
        // dwType @0, dwSize @4, wMakeCode @24, wFlags @26, wVKey @30.
        var buffer = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), (uint)buffer.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(24), 0x32);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(26), 0x00);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(30), (ushort)TestRawInput.VkM);

        Assert.True(RawInputDecoder.TryDecode(buffer, out var input));
        Assert.Equal(TestRawInput.VkM, input.VirtualKey);
        Assert.Equal(0x32, input.MakeCode);
        Assert.True(input.IsKeyDown);
        Assert.False(input.IsExtended);
    }

    [Fact]
    public void TryDecodeKeyDown_DecodesSynthesizedMakeEvent()
    {
        var buffer = TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true);

        Assert.True(RawInputDecoder.TryDecodeKeyDown(buffer, out var input));
        Assert.Equal(TestRawInput.VkM, input.VirtualKey);
        Assert.Equal(0x32, input.MakeCode);
        Assert.True(input.IsKeyDown);
        Assert.False(input.IsKeyUp);
        Assert.False(input.IsExtended);
    }

    [Fact]
    public void TryDecodeKeyDown_IgnoresBreakEvents()
    {
        var buffer = TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: false);

        Assert.False(RawInputDecoder.TryDecodeKeyDown(buffer, out _));
        Assert.True(RawInputDecoder.TryDecode(buffer, out var decoded));
        Assert.False(decoded.IsKeyDown);
        Assert.True(decoded.IsKeyUp);
    }

    [Fact]
    public void TryDecode_ReportsTheExtendedPrefix()
    {
        var buffer = TestRawInput.Keyboard(0x25, 0x4B, keyDown: true, extended: true);

        Assert.True(RawInputDecoder.TryDecode(buffer, out var input));
        Assert.True(input.IsExtended);
        Assert.Equal(0x25, input.VirtualKey);
    }

    [Fact]
    public void TryDecode_RejectsNonKeyboardInput()
    {
        var mouse = TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true, type: 0);

        Assert.False(RawInputDecoder.TryDecode(mouse, out _));
    }

    [Fact]
    public void TryDecode_RejectsTruncatedBuffers()
    {
        var full = TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true);
        var truncated = full.AsSpan(0, full.Length - 1).ToArray();

        Assert.False(RawInputDecoder.TryDecode(truncated, out _));
        Assert.False(RawInputDecoder.TryDecode(ReadOnlySpan<byte>.Empty, out _));
    }

    [Fact]
    public void TryDecode_RejectsEventsWithoutAVirtualKey()
    {
        var buffer = TestRawInput.Keyboard(0, 0x32, keyDown: true);

        Assert.False(RawInputDecoder.TryDecode(buffer, out _));
    }
}
