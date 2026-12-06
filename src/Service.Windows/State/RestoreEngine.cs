using DeviceControl.Core.Logging;

namespace DeviceControl.Service.Windows.State;

public sealed class RestoreEngine
{
    private static readonly string[] CanonicalFamilyOrder =
    [
        StateVocabulary.Mic,
        StateVocabulary.Camera,
        StateVocabulary.Bluetooth,
        StateVocabulary.Wifi,
        StateVocabulary.Ethernet,
    ];

    private readonly StateStore _store;
    private readonly RestorerRegistry _restorers;
    private readonly ILogger _logger;

    public RestoreEngine(StateStore store, RestorerRegistry restorers, ILogger logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _restorers = restorers ?? throw new ArgumentNullException(nameof(restorers));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public ValueTask<RestoreReport> RestoreAllAsync(CancellationToken cancellationToken = default) =>
        RestoreAllAsync(RestoreTriggerKind.ManualForceAll, cancellationToken);

    public async ValueTask<RestoreReport> RestoreAllAsync(
        RestoreTriggerKind trigger,
        CancellationToken cancellationToken = default)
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
                    var (outcome, attempt) = await RestoreDeviceAsync(device, trigger, token).ConfigureAwait(false);
                    outcomes.Add(outcome);
                    LogOutcome(outcome);
                    if (ShouldKeep(attempt))
                    {
                        remainingDevices.Add(device);
                    }
                }

                foreach (var mechanism in document.Mechanisms)
                {
                    var (outcome, attempt) = await RestoreMechanismAsync(mechanism, trigger, token).ConfigureAwait(false);
                    outcomes.Add(outcome);
                    LogOutcome(outcome);
                    if (ShouldKeep(attempt))
                    {
                        remainingMechanisms.Add(mechanism);
                    }
                }

                foreach (var rule in document.FirewallRules)
                {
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

        var finalDevices = persisted ? remainingDevices : update.Loaded.Document.Devices;
        var finalMechanisms = persisted ? remainingMechanisms : update.Loaded.Document.Mechanisms;
        var finalRules = persisted ? remainingRules : update.Loaded.Document.FirewallRules;

        var (persistedCount, persistedFamilies) = SummarizePersisted(
            finalDevices,
            finalMechanisms,
            trigger);

        var report = new RestoreReport
        {
            Outcomes = outcomes,
            RemainingDeviceCount = finalDevices.Count,
            RemainingMechanismCount = finalMechanisms.Count,
            RemainingFirewallRuleCount = finalRules.Count,
            PersistedCount = persistedCount,
            PersistedFamilies = persistedFamilies,
            StateWritten = persisted,
        };

        LogSummary(report);
        return report;
    }

    internal static bool ShouldPersist(bool persistOnCleanExit, bool persistOnReboot, RestoreTriggerKind trigger) =>
        trigger switch
        {
            RestoreTriggerKind.CleanExit => persistOnCleanExit,
            RestoreTriggerKind.CrashOrReboot => persistOnReboot,
            _ => false,
        };

    internal static (int PersistedCount, string[] PersistedFamilies) SummarizePersisted(
        IReadOnlyList<StateDeviceEntry> devices,
        IReadOnlyList<StateMechanismEntry> mechanisms,
        RestoreTriggerKind trigger)
    {
        var count = 0;
        var families = new HashSet<string>(StringComparer.Ordinal);

        foreach (var device in devices)
        {
            if (ShouldPersist(device.PersistOnCleanExit, device.PersistOnReboot, trigger))
            {
                count++;
                families.Add(NormalizeFamilyKey(device.DeviceClass));
            }
        }

        foreach (var mechanism in mechanisms)
        {
            if (ShouldPersist(mechanism.PersistOnCleanExit, mechanism.PersistOnReboot, trigger))
            {
                count++;
                families.Add(NormalizeFamilyKey(mechanism.Mechanism));
            }
        }

        return (count, OrderFamilies(families));
    }

    internal static (int PersistedCount, string[] PersistedFamilies) SummarizeAnyPersistent(
        IReadOnlyList<StateDeviceEntry> devices,
        IReadOnlyList<StateMechanismEntry> mechanisms)
    {
        var count = 0;
        var families = new HashSet<string>(StringComparer.Ordinal);

        foreach (var device in devices)
        {
            if (device.PersistOnCleanExit || device.PersistOnReboot)
            {
                count++;
                families.Add(NormalizeFamilyKey(device.DeviceClass));
            }
        }

        foreach (var mechanism in mechanisms)
        {
            if (mechanism.PersistOnCleanExit || mechanism.PersistOnReboot)
            {
                count++;
                families.Add(NormalizeFamilyKey(mechanism.Mechanism));
            }
        }

        return (count, OrderFamilies(families));
    }

    internal static string NormalizeFamilyKey(string key) =>
        key switch
        {
            StateVocabulary.Microphone => StateVocabulary.Mic,
            _ => key.ToLowerInvariant(),
        };

    private static string[] OrderFamilies(HashSet<string> families)
    {
        if (families.Count == 0)
        {
            return [];
        }

        var ordered = new List<string>(families.Count);
        foreach (var known in CanonicalFamilyOrder)
        {
            if (families.Remove(known))
            {
                ordered.Add(known);
            }
        }

        if (families.Count > 0)
        {
            ordered.AddRange(families.OrderBy(static name => name, StringComparer.Ordinal));
        }

        return ordered.ToArray();
    }

    private async ValueTask<(RestoreOutcome Outcome, RestoreAttempt Attempt)> RestoreDeviceAsync(
        StateDeviceEntry device,
        RestoreTriggerKind trigger,
        CancellationToken cancellationToken)
    {
        if (ShouldPersist(device.PersistOnCleanExit, device.PersistOnReboot, trigger))
        {
            var reason = trigger == RestoreTriggerKind.CleanExit
                ? "persisted-on-clean-exit"
                : "persisted-after-reboot";
            var persistedAttempt = RestoreAttempt.Persisted(reason);
            return (DeviceOutcome(device, persistedAttempt), persistedAttempt);
        }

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
        RestoreTriggerKind trigger,
        CancellationToken cancellationToken)
    {
        if (ShouldPersist(mechanism.PersistOnCleanExit, mechanism.PersistOnReboot, trigger))
        {
            var reason = trigger == RestoreTriggerKind.CleanExit
                ? "persisted-on-clean-exit"
                : "persisted-after-reboot";
            var persistedAttempt = RestoreAttempt.Persisted(reason);
            return (MechanismOutcome(mechanism, persistedAttempt), persistedAttempt);
        }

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
            IsPersisted = attempt.IsPersisted,
        };

    private static RestoreOutcome MechanismOutcome(StateMechanismEntry mechanism, RestoreAttempt attempt) =>
        new()
        {
            Target = RestoreTarget.Mechanism,
            Key = mechanism.Mechanism,
            Kind = attempt.Kind,
            Detail = attempt.Detail,
            IsPersisted = attempt.IsPersisted,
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
                _logger.Info(
                    description + " was already in its prior state" + Detail(outcome),
                    "restore.entry.already-restored");
                break;

            case RestoreAttemptKind.Skipped when outcome.IsPersisted:
                _logger.Info(
                    description + " kept off (" + (outcome.Detail ?? "persisted") + ").",
                    "restore.entry.persisted");
                break;

            case RestoreAttemptKind.Skipped:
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
        else if (!report.HasFailures && report.ActionableRemainingCount == 0 && report.PersistedCount > 0)
        {
            _logger.Info(
                "Restore complete (persistent entries kept off): " + summary,
                "restore.persisted");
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
