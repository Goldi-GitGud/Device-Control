using DeviceControl.Service.Windows.State;

namespace DeviceControl.Integration.Windows.State;

/// <summary>
/// A device restorer whose answer each test scripts, so the engine can be driven through every
/// outcome without touching a real device node.
/// </summary>
internal sealed class ScriptedDeviceRestorer : IDeviceRestorer
{
    private readonly Func<StateDeviceEntry, RestoreAttempt> _answer;

    public ScriptedDeviceRestorer(string deviceClass, Func<StateDeviceEntry, RestoreAttempt> answer)
    {
        DeviceClass = deviceClass;
        _answer = answer;
    }

    public string DeviceClass { get; }

    /// <summary>Entries this restorer was asked about, in order.</summary>
    public List<StateDeviceEntry> Calls { get; } = [];

    public ValueTask<RestoreAttempt> RestoreAsync(
        StateDeviceEntry entry,
        CancellationToken cancellationToken)
    {
        Calls.Add(entry);
        return ValueTask.FromResult(_answer(entry));
    }
}

/// <summary>A mechanism restorer whose answer each test scripts.</summary>
internal sealed class ScriptedMechanismRestorer : IMechanismRestorer
{
    private readonly Func<StateMechanismEntry, RestoreAttempt> _answer;

    public ScriptedMechanismRestorer(string mechanism, Func<StateMechanismEntry, RestoreAttempt> answer)
    {
        Mechanism = mechanism;
        _answer = answer;
    }

    public string Mechanism { get; }

    /// <summary>Entries this restorer was asked about, in order.</summary>
    public List<StateMechanismEntry> Calls { get; } = [];

    public ValueTask<RestoreAttempt> RestoreAsync(
        StateMechanismEntry entry,
        CancellationToken cancellationToken)
    {
        Calls.Add(entry);
        return ValueTask.FromResult(_answer(entry));
    }
}
