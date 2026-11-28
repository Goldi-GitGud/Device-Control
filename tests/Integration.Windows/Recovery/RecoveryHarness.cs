using DeviceControl.Core.Ipc;
using DeviceControl.Integration.Windows.Ipc;
using DeviceControl.Integration.Windows.State;
using DeviceControl.Service.Windows.Recovery;
using DeviceControl.Service.Windows.State;
using RecordingLogger = DeviceControl.Integration.Windows.State.RecordingLogger;

namespace DeviceControl.Integration.Windows.Recovery;

/// <summary>
/// A coordinator over a real state file in a fresh directory, a scripted mechanism restorer and
/// a manually advanced clock, so every recovery path runs deterministically without waiting the
/// production 60 s or 120 s.
/// </summary>
internal sealed class RecoveryHarness : IDisposable
{
    private Func<StateMechanismEntry, RestoreAttempt> micAnswer;

    public RecoveryHarness(
        Func<StateMechanismEntry, RestoreAttempt>? micAnswer = null,
        Action<RecoveryOptions>? configure = null)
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

        Coordinator = new RecoveryCoordinator(Store, Engine, Logger, options);
    }

    public StateTestDirectory Directory { get; }

    public RecordingLogger Logger { get; }

    public TestClock Clock { get; }

    public ScriptedMechanismRestorer Mic { get; }

    public StateStore Store { get; }

    public RestoreEngine Engine { get; }

    public RecoveryCoordinator Coordinator { get; }

    public RecoveryOptions Options { get; }

    /// <summary>Changes what the microphone restorer reports on its next call.</summary>
    public void AnswerMic(Func<StateMechanismEntry, RestoreAttempt> answer) => micAnswer = answer;

    /// <summary>Sends one heartbeat with the supplied app instance id.</summary>
    public ValueTask<RecoverySnapshot> HeartbeatAsync(Guid appInstanceId) =>
        Coordinator.HeartbeatAsync(
            new IpcHeartbeatPayload { AppInstanceId = appInstanceId },
            "test",
            CancellationToken.None);

    /// <summary>Records or forgets the microphone for this session.</summary>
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

    public void Dispose() => Directory.Dispose();
}
