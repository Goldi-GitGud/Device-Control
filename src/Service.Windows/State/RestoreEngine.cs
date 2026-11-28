using DeviceControl.Core.Logging;

namespace DeviceControl.Service.Windows.State;

/// <summary>
/// Undoes everything the state file records, one restorer per mechanism, and rewrites the file
/// with whatever could not be undone.
/// </summary>
/// <remarks>
/// <para>
/// <b>Safety first.</b> An entry leaves the file only when its prior state is genuinely back,
/// or when its target no longer exists. A skipped mechanism — one this build cannot restore yet,
/// or whose prior state it does not understand — stays recorded, so the next pass, or a later
/// build, can still see it. Nothing here ever reports success for work it did not do.
/// </para>
/// <para>
/// <b>One pass, one transaction.</b> The whole pass runs inside a single
/// <see cref="StateStore.UpdateAsync"/> call, so an action completion that arrives while the
/// restore is running cannot be lost between the read and the write.
/// </para>
/// <para>
/// <b>A throwing restorer does not abort the pass.</b> It is recorded as a failure for that
/// entry and the remaining entries are still attempted; a single broken mechanism must not
/// leave the machine with every other change still applied.
/// </para>
/// </remarks>
public sealed class RestoreEngine
{
    private readonly StateStore _store;
    private readonly RestorerRegistry _restorers;
    private readonly ILogger _logger;

    /// <summary>Creates an engine over one store and one restorer set.</summary>
    public RestoreEngine(StateStore store, RestorerRegistry restorers, ILogger logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _restorers = restorers ?? throw new ArgumentNullException(nameof(restorers));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Restores every recorded entry once.</summary>
    /// <param name="cancellationToken">Cancellation between entries.</param>
    /// <remarks>
    /// Cancellation leaves the state file as it was: an interrupted pass has not restored
    /// anything it did not write down, and the next pass starts from the same record.
    /// </remarks>
    public async ValueTask<RestoreReport> RestoreAllAsync(CancellationToken cancellationToken = default)
    {
        var outcomes = new List<RestoreOutcome>();
        var remainingDevices = new List<StateDeviceEntry>();
        var remainingMechanisms = new List<StateMechanismEntry>();
        var remainingRules = new List<StateFirewallRuleEntry>();

        var update = await _store.UpdateAsync(
            async (document, token) =>
            {
                foreach (var device in document.Devices)
                {
                    var (outcome, attempt) = await RestoreDeviceAsync(device, token).ConfigureAwait(false);
                    outcomes.Add(outcome);
                    LogOutcome(outcome);
                    if (ShouldKeep(attempt))
                    {
                        remainingDevices.Add(device);
                    }
                }

                foreach (var mechanism in document.Mechanisms)
                {
                    var (outcome, attempt) = await RestoreMechanismAsync(mechanism, token).ConfigureAwait(false);
                    outcomes.Add(outcome);
                    LogOutcome(outcome);
                    if (ShouldKeep(attempt))
                    {
                        remainingMechanisms.Add(mechanism);
                    }
                }

                foreach (var rule in document.FirewallRules)
                {
                    // Reserved for the post-v1 port action: this build can write a rule record
                    // only if a newer file already has one, and it has no restorer to call.
                    var outcome = new RestoreOutcome
                    {
                        Target = RestoreTarget.FirewallRule,
                        Key = rule.Name,
                        Kind = RestoreAttemptKind.Skipped,
                        Detail = "firewall-restore-not-implemented",
                    };
                    outcomes.Add(outcome);
                    LogOutcome(outcome);
                    remainingRules.Add(rule);
                }

                return document with
                {
                    Devices = remainingDevices,
                    Mechanisms = remainingMechanisms,
                    FirewallRules = remainingRules,
                };
            },
            cancellationToken).ConfigureAwait(false);

        if (update.IsRefused)
        {
            _logger.Error(
                "Restore refused: the state file must not be replaced (" + update.Loaded.Message + ").",
                "restore.refused");
            return RestoreReport.Refused(update.Loaded.Message ?? "the state file must not be replaced");
        }

        var persisted = update.Saved?.Succeeded == true;
        if (!persisted)
        {
            _logger.Error(
                "Restore ran but the state file was not updated ("
                    + (update.Saved?.Message ?? "no result") + "); every entry is still recorded.",
                "restore.state-not-written");
        }

        var report = new RestoreReport
        {
            Outcomes = outcomes,
            // When the write failed, the file on disk still holds every entry.
            RemainingDeviceCount = persisted
                ? remainingDevices.Count
                : update.Loaded.Document.Devices.Count,
            RemainingMechanismCount = persisted
                ? remainingMechanisms.Count
                : update.Loaded.Document.Mechanisms.Count,
            RemainingFirewallRuleCount = persisted
                ? remainingRules.Count
                : update.Loaded.Document.FirewallRules.Count,
            StateWritten = persisted,
        };

        LogSummary(report);
        return report;
    }

    private async ValueTask<(RestoreOutcome Outcome, RestoreAttempt Attempt)> RestoreDeviceAsync(
        StateDeviceEntry device,
        CancellationToken cancellationToken)
    {
        if (!_restorers.TryGetDeviceRestorer(device.DeviceClass, out var restorer))
        {
            var skip = RestoreAttempt.Skipped("no-restorer-registered");
            return (DeviceOutcome(device, skip), skip);
        }

        var attempt = await AttemptAsync(
                () => restorer.RestoreAsync(device, cancellationToken),
                cancellationToken)
            .ConfigureAwait(false);

        return (DeviceOutcome(device, attempt), attempt);
    }

    private async ValueTask<(RestoreOutcome Outcome, RestoreAttempt Attempt)> RestoreMechanismAsync(
        StateMechanismEntry mechanism,
        CancellationToken cancellationToken)
    {
        if (!_restorers.TryGetMechanismRestorer(mechanism.Mechanism, out var restorer))
        {
            var skip = RestoreAttempt.Skipped("no-restorer-registered");
            return (MechanismOutcome(mechanism, skip), skip);
        }

        var attempt = await AttemptAsync(
                () => restorer.RestoreAsync(mechanism, cancellationToken),
                cancellationToken)
            .ConfigureAwait(false);

        return (MechanismOutcome(mechanism, attempt), attempt);
    }

    /// <summary>
    /// Calls a restorer and converts an unexpected exception into a failure for that entry.
    /// </summary>
    /// <remarks>
    /// A restorer contract says "return a result, do not throw", but a restorer is OS-facing
    /// code that will eventually throw something unforeseen. Treating that as one failed entry
    /// keeps the rest of the pass alive; letting it escape would leave the machine half
    /// restored with the record still claiming everything is pending.
    /// </remarks>
    private static async ValueTask<RestoreAttempt> AttemptAsync(
        Func<ValueTask<RestoreAttempt>> call,
        CancellationToken cancellationToken)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return RestoreAttempt.Failed(
                "the restorer threw " + exception.GetType().Name + ": " + exception.Message);
        }
    }

    private static bool ShouldKeep(RestoreAttempt attempt) =>
        attempt.Kind switch
        {
            RestoreAttemptKind.Restored or RestoreAttemptKind.AlreadyRestored => false,
            RestoreAttemptKind.Failed => true,
            _ => attempt.KeepEntry,
        };

    private static RestoreOutcome DeviceOutcome(StateDeviceEntry device, RestoreAttempt attempt) =>
        new()
        {
            Target = RestoreTarget.Device,
            Key = device.DeviceClass,
            InstanceId = device.InstanceId,
            Kind = attempt.Kind,
            Detail = attempt.Detail,
        };

    private static RestoreOutcome MechanismOutcome(StateMechanismEntry mechanism, RestoreAttempt attempt) =>
        new()
        {
            Target = RestoreTarget.Mechanism,
            Key = mechanism.Mechanism,
            Kind = attempt.Kind,
            Detail = attempt.Detail,
        };

    private void LogOutcome(RestoreOutcome outcome)
    {
        var description = Describe(outcome);

        switch (outcome.Kind)
        {
            case RestoreAttemptKind.Restored:
                _logger.Info(
                    description + " restored" + Detail(outcome),
                    "restore.entry.restored");
                break;

            case RestoreAttemptKind.AlreadyRestored:
                // Info, not Debug: the service log runs at info, and a manual restore that found
                // the prior state already back must still say which entry it resolved and why.
                _logger.Info(
                    description + " was already in its prior state" + Detail(outcome),
                    "restore.entry.already-restored");
                break;

            case RestoreAttemptKind.Skipped:
                // Warning, not Info: a skip is a record that survived, never a success.
                _logger.Warning(
                    description + " skipped: " + (outcome.Detail ?? "no reason given"),
                    "restore.entry.skipped");
                break;

            default:
                _logger.Error(
                    description + " failed: " + (outcome.Detail ?? "no reason given"),
                    "restore.entry.failed");
                break;
        }
    }

    private void LogSummary(RestoreReport report)
    {
        if (report.Outcomes.Count == 0)
        {
            _logger.Info("Restore found nothing to undo.", "restore.nothing");
            return;
        }

        var summary = report.RestoredCount + " of " + report.Outcomes.Count + " entr"
            + (report.Outcomes.Count == 1 ? "y" : "ies") + " resolved, " + report.SkippedCount
            + " skipped, " + report.FailedCount + " failed, " + report.RemainingCount
            + " still recorded.";

        if (report.IsComplete)
        {
            _logger.Info("Restore complete: " + summary, "restore.completed");
        }
        else if (report.HasFailures)
        {
            _logger.Error("Restore incomplete: " + summary, "restore.incomplete");
        }
        else
        {
            _logger.Warning("Restore incomplete: " + summary, "restore.incomplete");
        }
    }

    private static string Describe(RestoreOutcome outcome) =>
        outcome.Target switch
        {
            RestoreTarget.Device => "Device " + outcome.Key + " '" + outcome.InstanceId + "'",
            RestoreTarget.Mechanism => "Mechanism " + outcome.Key,
            _ => "Firewall rule '" + outcome.Key + "'",
        };

    private static string Detail(RestoreOutcome outcome) =>
        string.IsNullOrEmpty(outcome.Detail) ? "." : ": " + outcome.Detail + ".";
}
