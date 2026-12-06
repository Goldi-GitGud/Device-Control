using DeviceControl.Core.Ipc;

namespace DeviceControl.Service.Windows.Ipc;

public sealed class IpcServerOptions
{
    public static IpcServerOptions Default { get; } = new();

    public string PipeName { get; init; } = IpcProtocol.PipeName;

    internal string SecurityDescriptor { get; init; } = IpcPipeSecurity.InteractiveUserDescriptor;

    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan RestoreTimeout { get; init; } = TimeSpan.FromSeconds(35);

    public TimeSpan ActionTimeout { get; init; } = TimeSpan.FromSeconds(25);

    public int MaxConcurrentConnections { get; init; } = 6;
}
