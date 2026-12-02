namespace DeviceControl.Service.Windows.State;

public sealed class UnsupportedMechanismRestorer : IMechanismRestorer
{
    public UnsupportedMechanismRestorer(string mechanism, string reason)
    {
        if (!StateVocabulary.IsWellFormedKey(mechanism))
        {
            throw new ArgumentException("A mechanism key must be well formed.", nameof(mechanism));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        Mechanism = mechanism;
        Reason = reason;
    }

    public string Mechanism { get; }

    public string Reason { get; }

    public ValueTask<RestoreAttempt> RestoreAsync(
        StateMechanismEntry entry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return ValueTask.FromResult(RestoreAttempt.Skipped(Reason, keepEntry: true));
    }
}
