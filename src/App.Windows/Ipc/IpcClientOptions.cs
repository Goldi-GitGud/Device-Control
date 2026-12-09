using System.Security.Principal;
using DeviceControl.Core.Ipc;
using Microsoft.Win32.SafeHandles;

namespace DeviceControl.App.Windows.Ipc;

public sealed class IpcClientOptions
{
    public static IpcClientOptions Default { get; } = new();

    public string PipeName { get; init; } = IpcProtocol.PipeName;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan RestoreRequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan InitialReconnectDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    public TimeSpan MaxReconnectDelay { get; init; } = TimeSpan.FromSeconds(30);

    public double BackoffMultiplier { get; init; } = 2.0;

    public bool PersistConnection { get; init; } = true;

    internal bool RequirePrivilegedServer { get; init; } = true;

    internal Func<SafePipeHandle, SecurityIdentifier?>? ServerOwnerResolver { get; init; }

    internal IpcClientOptions WithPersistConnection(bool persist) => new()
    {
        PipeName = PipeName,
        ConnectTimeout = ConnectTimeout,
        RequestTimeout = RequestTimeout,
        RestoreRequestTimeout = RestoreRequestTimeout,
        InitialReconnectDelay = InitialReconnectDelay,
        MaxReconnectDelay = MaxReconnectDelay,
        BackoffMultiplier = BackoffMultiplier,
        PersistConnection = persist,
        RequirePrivilegedServer = RequirePrivilegedServer,
        ServerOwnerResolver = ServerOwnerResolver,
    };

    internal IpcStreamClientOptions ToStreamClientOptions() => new()
    {
        ConnectTimeout = ConnectTimeout,
        RequestTimeout = RequestTimeout,
        RestoreRequestTimeout = RestoreRequestTimeout,
        InitialReconnectDelay = InitialReconnectDelay,
        MaxReconnectDelay = MaxReconnectDelay,
        BackoffMultiplier = BackoffMultiplier,
        PersistConnection = PersistConnection,
        FormatProtocolMismatchMessage = detail =>
            $"DeviceControlService is running an incompatible IPC protocol version ({detail}). Upgrade the installed service by running tools\\install\\install-service.ps1 (elevated, without -RepairInstalled) or reinstalling.",
    };
}
