using DeviceControl.Core.Ipc;
using DeviceControl.Core.Recovery;
using DeviceControl.Core.State;
using DeviceControl.Integration.Windows.Ipc;
using DeviceControl.Integration.Windows.State;
using DeviceControl.Service.Windows.Recovery;
using RecordingLogger = DeviceControl.Integration.Windows.State.RecordingLogger;

namespace DeviceControl.Integration.Windows.Recovery;

internal sealed class RecoveryHarness : IDisposable
{
    private Func<StateMechanismEntry, RestoreAttempt> micAnswer;

    public RecoveryHarness(
        Func<StateMechanismEntry, RestoreAttempt>? micAnswer = null,
        Action<RecoveryOptions>? configure = null,
        IClientProcessWatcher? processWatcher = null)
    {
        this.micAnswer = micAnswer ?? (_ => RestoreAttempt.Restored("unmuted"));

        Directory = new StateTestDirectory();
        Logger = new RecordingLogger();
        Clock = new TestClock();
        Mic = new ScriptedMechanismRestorer(
            StateVocabulary.Mic,
            entry => this.micAnswer(entry));

        Store = new StateStore(Directory.StatePath, Logger);

        var registry = new RestorerRegistry();
        registry.Register(Mic);
        Engine = new RestoreEngine(Store, registry, Logger);

        var options = new RecoveryOptions { TimeProvider = Clock };
        configure?.Invoke(options);
        Options = options;

        Coordinator = new RecoveryCoordinator(Store, Engine, Logger, options, processWatcher ?? WindowsClientProcessWatcher.Instance);
    }

    public StateTestDirectory Directory { get; }

    public RecordingLogger Logger { get; }

    public TestClock Clock { get; }

    public ScriptedMechanismRestorer Mic { get; }

    public StateStore Store { get; }

    public RestoreEngine Engine { get; }

    public RecoveryCoordinator Coordinator { get; }

    public RecoveryOptions Options { get; }

    public void AnswerMic(Func<StateMechanismEntry, RestoreAttempt> answer) => micAnswer = answer;

    public ValueTask<RecoverySnapshot> HeartbeatAsync(Guid appInstanceId, uint? callerProcessId = null) =>
        Coordinator.HeartbeatAsync(
            new IpcHeartbeatPayload { AppInstanceId = appInstanceId },
            "test",
            CancellationToken.None,
            callerProcessId);

    public ValueTask<RecoveryChangeResult> RecordMicAsync(
        bool restoreRequired = true,
        string priorState = StateVocabulary.Unmuted,
        string mechanism = StateVocabulary.Mic,
        string actionId = "mic.off") =>
        Coordinator.RecordAsync(
            new IpcRecordPayload
            {
                ActionId = actionId,
                Mechanism = mechanism,
                PriorState = priorState,
                RestoreRequired = restoreRequired,
            },
            "test",
            CancellationToken.None);

    public ValueTask<StateLoadResult> LoadAsync() => Store.LoadAsync();

    public void Dispose()
    {
        Coordinator.Dispose();
        Directory.Dispose();
    }
}

internal sealed class FakeClientProcessWatcher : IClientProcessWatcher
{
    public bool ReturnNull { get; set; }

    public List<FakeClientProcessWatch> CreatedWatches { get; } = [];

    public List<Action> CapturedCallbacks { get; } = [];

    public IClientProcessWatch? TryWatch(uint processId, Action onExited)
    {
        CapturedCallbacks.Add(onExited);
        if (ReturnNull || processId == 0)
        {
            return null;
        }

        var watch = new FakeClientProcessWatch(processId, onExited);
        CreatedWatches.Add(watch);
        return watch;
    }
}

internal sealed class FakeClientProcessWatch(uint processId, Action onExited) : IClientProcessWatch
{
    public uint ProcessId { get; } = processId;

    public bool IsDisposed { get; private set; }

    public void TriggerExit()
    {
        if (!IsDisposed)
        {
            onExited();
        }
    }

    public void Dispose() => IsDisposed = true;
}
