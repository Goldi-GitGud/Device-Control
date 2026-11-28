namespace DeviceControl.Service.Windows.State;

/// <summary>
/// A restorer that is registered on purpose but does not implement the mechanism yet.
/// </summary>
/// <remarks>
/// A mechanism that a later milestone will implement is registered through this stub so a file
/// written by a newer build is skipped and kept, never dropped. It logs nothing itself — the
/// restore engine logs every outcome — and it must never claim success, because a silent success
/// would clear a record the machine has not actually recovered from.
/// </remarks>
public sealed class UnsupportedMechanismRestorer : IMechanismRestorer
{
    /// <summary>Creates a stub restorer for one mechanism.</summary>
    /// <param name="mechanism">Mechanism key, for example <c>wifi</c>.</param>
    /// <param name="reason">Stable reason code reported with every skip.</param>
    /// <exception cref="ArgumentException">
    /// The mechanism key is blank or malformed, or the reason is blank.
    /// </exception>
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

    /// <inheritdoc />
    public string Mechanism { get; }

    /// <summary>Reason code reported with every skip.</summary>
    public string Reason { get; }

    /// <inheritdoc />
    /// <remarks>
    /// The entry is kept: a record this build cannot act on is exactly what a later build needs.
    /// </remarks>
    public ValueTask<RestoreAttempt> RestoreAsync(
        StateMechanismEntry entry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return ValueTask.FromResult(RestoreAttempt.Skipped(Reason, keepEntry: true));
    }
}
