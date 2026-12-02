using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Hotkeys;

namespace DeviceControl.Integration.Windows.Tray;

internal sealed class FakeHotkeyProvider : IHotkeyProvider, IHotkeyConflictChecker
{
    public event EventHandler<HotkeyPressedEventArgs>? Pressed;

    public bool IsRunning { get; private set; }

    public IReadOnlyList<HotkeyBinding> Bindings { get; private set; } = Array.Empty<HotkeyBinding>();

    public int StartCount { get; private set; }

    public int StopCount { get; private set; }

    public bool ThrowOnStart { get; set; }

    public IReadOnlyList<HotkeyConflict> Conflicts { get; set; } = Array.Empty<HotkeyConflict>();

    public IReadOnlyList<HotkeyCombo> CheckedCombos { get; private set; } = Array.Empty<HotkeyCombo>();

    private int checkCount;

    public int CheckCount => Volatile.Read(ref checkCount);

    public void Start()
    {
        StartCount++;
        if (ThrowOnStart)
        {
            throw new InvalidOperationException("raw input is unavailable");
        }

        IsRunning = true;
    }

    public void Stop()
    {
        StopCount++;
        IsRunning = false;
    }

    public void SetBindings(IEnumerable<HotkeyBinding> bindings) => Bindings = bindings.ToArray();

    public HotkeyConflictReport Check(IEnumerable<HotkeyCombo> combos)
    {
        CheckedCombos = combos.ToArray();
        Interlocked.Increment(ref checkCount);
        return new HotkeyConflictReport(Conflicts);
    }

    public void Raise(HotkeyCombo combo, string? actionId) =>
        Pressed?.Invoke(this, new HotkeyPressedEventArgs(combo, actionId));
}

internal sealed class RecordingNotificationSink : INotificationSink
{
    private readonly object gate = new();
    private readonly List<(string Title, string Message)> messages = new();

    public IReadOnlyList<(string Title, string Message)> Messages
    {
        get
        {
            lock (gate)
            {
                return messages.ToArray();
            }
        }
    }

    public void Show(string title, string message)
    {
        lock (gate)
        {
            messages.Add((title, message));
        }
    }

    public string AllText => string.Join(
        "\n",
        Messages.Select(message => message.Title + ": " + message.Message));
}

internal sealed class RecordingDiagnostics
{
    private readonly object gate = new();
    private readonly List<string> lines = new();

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (gate)
            {
                return lines.ToArray();
            }
        }
    }

    public string AllText => string.Join("\n", Lines);

    public void Write(string message)
    {
        lock (gate)
        {
            lines.Add(message);
        }
    }
}

internal sealed class RecordingActionHandler : IActionHandler
{
    private readonly ActionHandlerResult result;

    public RecordingActionHandler(ActionHandlerResult result)
    {
        this.result = result;
    }

    public ActionHandlerResult Result => result;

    public string Mechanism => "test";

    public ActionContext? LastContext { get; private set; }

    public int CallCount { get; private set; }

    public ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        CallCount++;
        LastContext = context;
        return ValueTask.FromResult(result);
    }
}
