namespace DeviceControl.Integration.Windows.Ipc;

/// <summary>
/// Deterministic clock for the client's reconnect gate. The client never sleeps — it only
/// compares the current time with the next permitted attempt — so advancing this clock is
/// enough to make a reconnect eligible.
/// </summary>
internal sealed class TestClock : TimeProvider
{
    private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delta));
        }

        _utcNow += delta;
    }
}
