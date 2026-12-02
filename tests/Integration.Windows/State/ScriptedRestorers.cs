using DeviceControl.Service.Windows.State;

namespace DeviceControl.Integration.Windows.State;

internal sealed class ScriptedDeviceRestorer : IDeviceRestorer
{
    private readonly Func<StateDeviceEntry, RestoreAttempt> _answer;

    public ScriptedDeviceRestorer(string deviceClass, Func<StateDeviceEntry, RestoreAttempt> answer)
    {
        DeviceClass = deviceClass;
        _answer = answer;
    }

    public string DeviceClass { get; }

    public List<StateDeviceEntry> Calls { get; } = [];

    public ValueTask<RestoreAttempt> RestoreAsync(
        StateDeviceEntry entry,
        CancellationToken cancellationToken)
    {
        Calls.Add(entry);
        return ValueTask.FromResult(_answer(entry));
    }
}

internal sealed class ScriptedMechanismRestorer : IMechanismRestorer
{
    private readonly Func<StateMechanismEntry, RestoreAttempt> _answer;

    public ScriptedMechanismRestorer(string mechanism, Func<StateMechanismEntry, RestoreAttempt> answer)
    {
        Mechanism = mechanism;
        _answer = answer;
    }

    public string Mechanism { get; }

    public List<StateMechanismEntry> Calls { get; } = [];

    public ValueTask<RestoreAttempt> RestoreAsync(
        StateMechanismEntry entry,
        CancellationToken cancellationToken)
    {
        Calls.Add(entry);
        return ValueTask.FromResult(_answer(entry));
    }
}
