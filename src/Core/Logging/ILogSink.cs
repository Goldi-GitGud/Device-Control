namespace DeviceControl.Core.Logging;

/// <summary>
/// Destination for structured entries. Implementations must be safe for concurrent
/// callers, must flush with the entry, and must never throw into the caller.
/// </summary>
public interface ILogSink : IDisposable
{
    /// <summary>Writes one entry. Never throws.</summary>
    void Write(LogEntry entry);

    /// <summary>Flushes buffered output. Never throws.</summary>
    void Flush();
}
