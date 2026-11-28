namespace DeviceControl.Core.Tests.Actions;

/// <summary>
/// Deterministic clock for dispatcher tests. Timestamps advance only when <see cref="Advance"/>
/// is called; timers are driven by the same advance instead of real time.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = new();
    private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private long _timestamp;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _utcNow;
        }
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _timestamp;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var timer = new ManualTimer(this, callback, state);
        lock (_gate)
        {
            _timers.Add(timer);
            timer.Schedule(dueTime, period, _timestamp);
        }

        return timer;
    }

    public void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delta));
        }

        List<ManualTimer> due = new();
        lock (_gate)
        {
            _utcNow += delta;
            _timestamp += delta.Ticks;

            foreach (var timer in _timers)
            {
                if (timer.IsDue(_timestamp))
                {
                    timer.AdvanceSchedule(_timestamp);
                    due.Add(timer);
                }
            }
        }

        foreach (var timer in due)
        {
            timer.Fire();
        }
    }

    private bool Change(ManualTimer timer, TimeSpan dueTime, TimeSpan period)
    {
        lock (_gate)
        {
            if (timer.IsDisposed)
            {
                return false;
            }

            timer.Schedule(dueTime, period, _timestamp);
            return true;
        }
    }

    private void Remove(ManualTimer timer)
    {
        lock (_gate)
        {
            if (timer.IsDisposed)
            {
                return;
            }

            timer.MarkDisposed();
            _timers.Remove(timer);
        }
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly ManualTimeProvider _provider;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private bool _disposed;
        private bool _active;
        private long _due;
        private TimeSpan _period;

        internal ManualTimer(ManualTimeProvider provider, TimerCallback callback, object? state)
        {
            _provider = provider;
            _callback = callback;
            _state = state;
        }

        internal bool IsDisposed => _disposed;

        internal bool IsDue(long now) => !_disposed && _active && _due <= now;

        internal void Schedule(TimeSpan dueTime, TimeSpan period, long now)
        {
            Validate(dueTime, period);

            _period = period;
            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                _active = false;
                return;
            }

            _due = now + dueTime.Ticks;
            _active = true;
        }

        internal void AdvanceSchedule(long now)
        {
            if (_period == Timeout.InfiniteTimeSpan)
            {
                _active = false;
            }
            else
            {
                _due = now + _period.Ticks;
            }
        }

        internal void Fire()
        {
            if (!_disposed)
            {
                _callback(_state);
            }
        }

        internal void MarkDisposed()
        {
            _disposed = true;
            _active = false;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
            => _provider.Change(this, dueTime, period);

        public void Dispose()
            => _provider.Remove(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        private static void Validate(TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime < Timeout.InfiniteTimeSpan)
            {
                throw new ArgumentOutOfRangeException(nameof(dueTime));
            }

            if (dueTime != Timeout.InfiniteTimeSpan && dueTime < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(dueTime));
            }

            if (period != Timeout.InfiniteTimeSpan && period <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(period));
            }
        }
    }
}
