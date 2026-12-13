namespace DeviceControl.Core.Recovery;

public sealed record TimedRestoreEntry(
    string Key,
    string RestoreActionId,
    string Label,
    DateTimeOffset ExpiresAt);

public sealed class TimedRestoreScheduler : IDisposable
{
    private readonly TimeProvider timeProvider;
    private readonly object gate = new();
    private readonly Dictionary<string, Slot> entries = new(StringComparer.OrdinalIgnoreCase);
    private bool disposed;

    public TimedRestoreScheduler(TimeProvider? timeProvider = null)
    {
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public event Action<TimedRestoreEntry>? Expired;

    public event Action? Changed;

    public TimeProvider TimeProvider => timeProvider;

    public void Schedule(string key, string restoreActionId, string label, TimeSpan duration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(restoreActionId);

        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "Duration must be positive.");
        }

        var normalizedKey = key.Trim();
        var normalizedAction = restoreActionId.Trim();
        var normalizedLabel = string.IsNullOrWhiteSpace(label) ? normalizedKey : label.Trim();
        var expiresAt = timeProvider.GetUtcNow() + duration;
        var slot = new Slot(new TimedRestoreEntry(normalizedKey, normalizedAction, normalizedLabel, expiresAt));

        Slot? previous = null;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            entries.TryGetValue(normalizedKey, out previous);
            entries[normalizedKey] = slot;
            slot.Timer = timeProvider.CreateTimer(OnTimerFired, slot, duration, Timeout.InfiniteTimeSpan);
        }

        previous?.Timer?.Dispose();
        Changed?.Invoke();
    }

    public bool Cancel(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        Slot? removed;
        lock (gate)
        {
            if (disposed || !entries.Remove(key.Trim(), out removed))
            {
                return false;
            }
        }

        removed.Timer?.Dispose();
        Changed?.Invoke();
        return true;
    }

    public int CancelAll()
    {
        Slot[] removed;
        lock (gate)
        {
            if (disposed || entries.Count == 0)
            {
                return 0;
            }

            removed = [.. entries.Values];
            entries.Clear();
        }

        foreach (var slot in removed)
        {
            slot.Timer?.Dispose();
        }

        Changed?.Invoke();
        return removed.Length;
    }

    public IReadOnlyList<TimedRestoreEntry> GetActive()
    {
        lock (gate)
        {
            if (disposed || entries.Count == 0)
            {
                return Array.Empty<TimedRestoreEntry>();
            }

            return entries.Values
                .Select(s => s.Entry)
                .OrderBy(e => e.ExpiresAt)
                .ThenBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    public void Dispose()
    {
        Slot[] all;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            all = [.. entries.Values];
            entries.Clear();
        }

        foreach (var slot in all)
        {
            slot.Timer?.Dispose();
        }
    }

    private void OnTimerFired(object? state)
    {
        if (state is not Slot slot)
        {
            return;
        }

        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            if (!entries.TryGetValue(slot.Entry.Key, out var current) || !ReferenceEquals(current, slot))
            {
                return;
            }

            entries.Remove(slot.Entry.Key);
        }

        slot.Timer?.Dispose();
        Changed?.Invoke();
        Expired?.Invoke(slot.Entry);
    }

    private sealed class Slot
    {
        public Slot(TimedRestoreEntry entry)
        {
            Entry = entry;
        }

        public TimedRestoreEntry Entry { get; }

        public ITimer? Timer { get; set; }
    }
}
