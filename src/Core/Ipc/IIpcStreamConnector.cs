namespace DeviceControl.Core.Ipc;

public interface IIpcStreamConnector
{
    ValueTask<IpcStreamConnectResult> ConnectAsync(
        TimeSpan connectTimeout,
        CancellationToken cancellationToken);
}

public readonly struct IpcStreamConnectResult
{
    private IpcStreamConnectResult(
        Stream? stream,
        string? endpointDescription,
        Func<bool>? isConnected,
        string? failureMessage)
    {
        Stream = stream;
        EndpointDescription = endpointDescription;
        IsConnected = isConnected;
        FailureMessage = failureMessage;
    }

    public Stream? Stream { get; }

    public string? EndpointDescription { get; }

    public Func<bool>? IsConnected { get; }

    public string? FailureMessage { get; }

    public bool IsSuccess => Stream is not null;

    public static IpcStreamConnectResult Connected(
        Stream stream,
        string endpointDescription,
        Func<bool>? isConnected = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointDescription);
        return new IpcStreamConnectResult(stream, endpointDescription, isConnected, null);
    }

    public static IpcStreamConnectResult Unavailable(string failureMessage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureMessage);
        return new IpcStreamConnectResult(null, null, null, failureMessage);
    }
}
