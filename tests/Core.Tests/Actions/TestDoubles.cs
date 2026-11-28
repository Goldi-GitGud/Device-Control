namespace DeviceControl.Core.Tests.Actions;

using DeviceControl.Core.Actions;

internal sealed class FakeActionHandler : IActionHandler
{
    private readonly Func<ActionContext, CancellationToken, ValueTask<ActionHandlerResult>> _execute;
    private int _callCount;

    public FakeActionHandler(
        string mechanism,
        Func<ActionContext, CancellationToken, ValueTask<ActionHandlerResult>> execute)
    {
        Mechanism = mechanism;
        _execute = execute;
    }

    public string Mechanism { get; }

    public int CallCount => Volatile.Read(ref _callCount);

    public ActionContext? LastContext { get; private set; }

    public CancellationToken LastToken { get; private set; } = CancellationToken.None;

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionContext context,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _callCount);
        LastContext = context;
        LastToken = cancellationToken;
        Started.TrySetResult();
        return _execute(context, cancellationToken);
    }
}

internal sealed class RecordingObserver : IActionObserver
{
    private readonly object _gate = new();
    private readonly List<ActionCompleted> _items = new();

    public IReadOnlyList<ActionCompleted> Items
    {
        get
        {
            lock (_gate)
            {
                return _items.ToArray();
            }
        }
    }

    public void OnCompleted(ActionCompleted completed)
    {
        lock (_gate)
        {
            _items.Add(completed);
        }
    }
}

internal sealed class ThrowingObserver : IActionObserver
{
    public void OnCompleted(ActionCompleted completed)
        => throw new InvalidOperationException("observer failure");
}
