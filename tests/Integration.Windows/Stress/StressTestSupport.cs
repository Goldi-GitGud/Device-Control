using DeviceControl.Core.Actions;
using Xunit;

namespace DeviceControl.Integration.Windows.Stress;

/// <summary>
/// Serializes M3-7 stress and soak tests within this collection so concurrent stress bursts and
/// process-wide handle/memory measurements do not contend with each other.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class StressCollection
{
    public const string Name = "M3-7 Stress";
}

/// <summary>
/// Shared helpers and test doubles for M3-7 concurrency and soak tests.
/// </summary>
internal static class StressTestSupport
{
    public static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);

    public static void UpdateMax(ref int target, int candidate)
    {
        while (true)
        {
            var current = Volatile.Read(ref target);
            if (candidate <= current)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref target, candidate, current) == current)
            {
                return;
            }
        }
    }

    public static async Task WaitUntilAsync(Func<bool> condition, string description, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? WaitTimeout);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10).ConfigureAwait(false);
        }

        Assert.Fail($"Timed out waiting for {description}.");
    }

    public static string BuildConfigJson(
        string[] includes,
        params (string Hotkey, string Action)[] triggers)
    {
        var includeJson = string.Join(",", includes.Select(item => $"\"{item}\""));
        var triggerJson = string.Join(
            ",",
            triggers.Select(trigger => $"{{\"hotkey\":\"{trigger.Hotkey}\",\"action\":\"{trigger.Action}\"}}"));

        return "{\"schemaVersion\":1,"
            + "\"settings\":{\"logging\":{\"level\":\"info\"},\"autostart\":false,"
            + "\"panic\":{\"includes\":[" + includeJson + "]}},"
            + "\"actions\":[],"
            + "\"triggers\":[" + triggerJson + "]}";
    }

    public static string VerifiedOffState(string actionId) =>
        actionId switch
        {
            "mic.off" => "muted",
            "bluetooth.off" => "off",
            _ => "1 disabled",
        };
}

/// <summary>
/// Disposable temporary directory with retry cleanup for file-backed stress tests.
/// </summary>
internal sealed class TempStressDirectory : IDisposable
{
    public TempStressDirectory(string purpose)
    {
        Root = Path.Combine(
            Path.GetTempPath(),
            $"DeviceControl.Stress.{purpose}.{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathFor(string fileName) => Path.Combine(Root, fileName);

    public void Dispose()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!Directory.Exists(Root))
                {
                    return;
                }

                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(30);
            }
        }
    }
}

/// <summary>
/// Delegate-backed <see cref="IActionHandler"/> for deterministic concurrency and soak simulations.
/// </summary>
internal sealed class StressDelegateActionHandler : IActionHandler
{
    private readonly Func<ActionContext, CancellationToken, ValueTask<ActionHandlerResult>> _execute;

    public StressDelegateActionHandler(
        string mechanism,
        Func<ActionContext, CancellationToken, ValueTask<ActionHandlerResult>> execute)
    {
        Mechanism = mechanism;
        _execute = execute;
    }

    public string Mechanism { get; }

    public ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionContext context,
        CancellationToken cancellationToken) =>
        _execute(context, cancellationToken);
}

/// <summary>
/// Deterministic <see cref="TimeProvider"/> for repeat-guard and dispatcher timing tests.
/// </summary>
internal sealed class StressManualTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private long _timestamp;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _utcNow;
        }
    }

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

        List<ManualTimer> due = [];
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
        private readonly StressManualTimeProvider _provider;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private bool _disposed;
        private bool _active;
        private long _due;
        private TimeSpan _period;

        public ManualTimer(StressManualTimeProvider provider, TimerCallback callback, object? state)
        {
            _provider = provider;
            _callback = callback;
            _state = state;
        }

        public bool IsDisposed => _disposed;

        public bool IsDue(long now) => !_disposed && _active && _due <= now;

        public void Schedule(TimeSpan dueTime, TimeSpan period, long now)
        {
            _period = period;
            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                _active = false;
                return;
            }

            _due = now + dueTime.Ticks;
            _active = true;
        }

        public void AdvanceSchedule(long now)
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

        public void Fire()
        {
            if (!_disposed)
            {
                _callback(_state);
            }
        }

        public void MarkDisposed()
        {
            _disposed = true;
            _active = false;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) =>
            _provider.Change(this, dueTime, period);

        public void Dispose() => _provider.Remove(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
