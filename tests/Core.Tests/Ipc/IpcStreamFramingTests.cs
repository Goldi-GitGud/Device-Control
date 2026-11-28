using DeviceControl.Core.Ipc;
using Xunit;

namespace DeviceControl.Core.Tests.Ipc;

public sealed class IpcStreamFramingTests
{
    private static IpcEnvelope StatusRequest(string correlationId) => new()
    {
        ProtocolVersion = IpcProtocol.Version,
        CorrelationId = correlationId,
        MessageType = IpcMessageType.Request,
        Operation = IpcOperations.Status,
    };

    private static MemoryStream StreamOf(params byte[][] chunks)
    {
        var stream = new MemoryStream();
        foreach (var chunk in chunks)
        {
            stream.Write(chunk);
        }

        stream.Position = 0;
        return stream;
    }

    [Fact]
    public async Task ReadAsync_ReadsConsecutiveFramesThenReportsEndOfStream()
    {
        var first = Guid.NewGuid().ToString("D");
        var second = Guid.NewGuid().ToString("D");
        using var stream = StreamOf(
            IpcCodec.Encode(StatusRequest(first)),
            IpcCodec.Encode(StatusRequest(second)));

        var one = await IpcStreamFraming.ReadAsync(stream, CancellationToken.None);
        var two = await IpcStreamFraming.ReadAsync(stream, CancellationToken.None);
        var three = await IpcStreamFraming.ReadAsync(stream, CancellationToken.None);

        Assert.True(one.IsFrame);
        Assert.Equal(first, one.Decoded!.Envelope!.CorrelationId);
        Assert.True(two.IsFrame);
        Assert.Equal(second, two.Decoded!.Envelope!.CorrelationId);
        Assert.True(three.IsEndOfStream);
        Assert.Null(three.Decoded);
        Assert.Null(three.Error);
    }

    [Fact]
    public async Task ReadAsync_ReportsEndOfStreamOnAnEmptyStream()
    {
        using var stream = new MemoryStream();

        var result = await IpcStreamFraming.ReadAsync(stream, CancellationToken.None);

        Assert.True(result.IsEndOfStream);
        Assert.Null(result.Decoded);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task ReadAsync_ReportsATruncatedPrefixAsFatal()
    {
        using var stream = StreamOf(new byte[] { 0x05, 0x00 });

        var result = await IpcStreamFraming.ReadAsync(stream, CancellationToken.None);

        Assert.True(result.IsFatal);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
        Assert.Null(result.Decoded);
    }

    [Fact]
    public async Task ReadAsync_ReportsATruncatedBodyAsFatal()
    {
        using var stream = StreamOf(IpcTestFrames.PrefixOnly(64), new byte[] { 0x7B, 0x7D, 0x20 });

        var result = await IpcStreamFraming.ReadAsync(stream, CancellationToken.None);

        Assert.True(result.IsFatal);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public async Task ReadAsync_RefusesAnOversizedLengthWithoutReadingTheBody()
    {
        // Only the prefix is present. A decoder that tried to read the body would hit the end
        // of the stream and report Malformed; reporting Oversized proves the early refusal.
        using var stream = StreamOf(IpcTestFrames.PrefixOnly(IpcProtocol.MaxFrameBytes + 4096));

        var result = await IpcStreamFraming.ReadAsync(stream, CancellationToken.None);

        Assert.True(result.IsFatal);
        Assert.Equal(IpcErrorCode.Oversized, result.Error!.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ReadAsync_ReportsANonPositiveLengthAsFatal(int declared)
    {
        using var stream = StreamOf(IpcTestFrames.PrefixOnly(declared));

        var result = await IpcStreamFraming.ReadAsync(stream, CancellationToken.None);

        Assert.True(result.IsFatal);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public async Task ReadAsync_KeepsTheStreamUsableAfterAContractFailure()
    {
        var bad = IpcTestFrames.Frame(IpcTestFrames.Request(extraMembers: "\"unexpected\":1"));
        var good = IpcCodec.Encode(StatusRequest(IpcTestFrames.CorrelationId));
        using var stream = StreamOf(bad, good);

        var first = await IpcStreamFraming.ReadAsync(stream, CancellationToken.None);
        var second = await IpcStreamFraming.ReadAsync(stream, CancellationToken.None);
        var third = await IpcStreamFraming.ReadAsync(stream, CancellationToken.None);

        Assert.True(first.IsFrame);
        Assert.False(first.Decoded!.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, first.Decoded.Error!.Code);

        // The frame was consumed in full, so the id is still recoverable for the error reply.
        Assert.Equal(IpcTestFrames.CorrelationId, first.CorrelationId);

        Assert.True(second.IsFrame);
        Assert.True(second.Decoded!.IsSuccess);
        Assert.True(third.IsEndOfStream);
    }

    [Fact]
    public async Task WriteAsync_ProducesAFrameThatReadsBack()
    {
        var correlationId = Guid.NewGuid().ToString("D");
        using var stream = new MemoryStream();

        await IpcStreamFraming.WriteAsync(stream, StatusRequest(correlationId), CancellationToken.None);

        stream.Position = 0;
        var result = await IpcStreamFraming.ReadAsync(stream, CancellationToken.None);

        Assert.True(result.IsFrame);
        Assert.Equal(correlationId, result.Decoded!.Envelope!.CorrelationId);
    }

    [Fact]
    public async Task WriteAsync_ThrowsForAnEnvelopeTheContractRejects()
    {
        var invalid = new IpcEnvelope
        {
            ProtocolVersion = IpcProtocol.Version,
            CorrelationId = IpcTestFrames.CorrelationId,
            MessageType = IpcMessageType.Request,
            Operation = "delete-everything",
        };
        using var stream = new MemoryStream();

        await Assert.ThrowsAsync<ArgumentException>(
            async () => await IpcStreamFraming.WriteAsync(stream, invalid, CancellationToken.None));
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public async Task ReadAsync_RejectsANullStream()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await IpcStreamFraming.ReadAsync(null!, CancellationToken.None));
    }

    [Fact]
    public async Task WriteAsync_RejectsANullStream()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await IpcStreamFraming.WriteAsync(null!, StatusRequest(IpcTestFrames.CorrelationId), CancellationToken.None));
    }
}
