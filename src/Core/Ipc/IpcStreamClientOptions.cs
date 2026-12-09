namespace DeviceControl.Core.Ipc;

public sealed class IpcStreamClientOptions
{
    public static IpcStreamClientOptions Default { get; } = new();

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan RestoreRequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan InitialReconnectDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    public TimeSpan MaxReconnectDelay { get; init; } = TimeSpan.FromSeconds(30);

    public double BackoffMultiplier { get; init; } = 2.0;

    public bool PersistConnection { get; init; } = true;

    public Func<string, string>? FormatProtocolMismatchMessage { get; init; }
}
