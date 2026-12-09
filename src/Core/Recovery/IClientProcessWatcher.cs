namespace DeviceControl.Core.Recovery;

public interface IClientProcessWatcher
{
    IClientProcessWatch? TryWatch(uint processId, Action onExited);
}

public interface IClientProcessWatch : IDisposable
{
    uint ProcessId { get; }
}

public sealed class NullClientProcessWatcher : IClientProcessWatcher
{
    public static NullClientProcessWatcher Instance { get; } = new();

    private NullClientProcessWatcher()
    {
    }

    public IClientProcessWatch? TryWatch(uint processId, Action onExited)
    {
        ArgumentNullException.ThrowIfNull(onExited);
        _ = processId;
        return null;
    }
}
