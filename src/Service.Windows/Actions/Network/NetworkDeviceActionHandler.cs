using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;
using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Actions.Network;

public sealed class NetworkDeviceActionHandler
{
    public const string MechanismName = "device-disable";

    private const string SoleConnectionCutWarning =
        "Warning: disabled the machine's sole active network connection.";

    private const string SoleConnectionTargetWarning =
        "Warning: target holds the machine's sole active network connection.";

    private readonly INetworkAdapterController _controller;
    private readonly IDeviceChangeRecorder _recorder;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _wifiGate = new(1, 1);
    private readonly SemaphoreSlim _ethernetGate = new(1, 1);

    public NetworkDeviceActionHandler(
        INetworkAdapterController controller,
        IDeviceChangeRecorder recorder,
        ILogger logger)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public static bool Handles(string? actionId) =>
        ConfigActionCatalog.TryParseDeviceAction(actionId, out var device, out _)
        && device is ConfigDeviceKind.Wifi or ConfigDeviceKind.Ethernet;

    public async ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryResolveFamily(command.ActionId, out var targetFamily, out var deviceClass, out var familyLabel, out var verb))
        {
            return ActionHandlerResult.Failed(
                "NETWORK action '" + command.ActionId + "' is not handled by device-disable.",
                "Only wifi.off/on/toggle and ethernet.off/on/toggle reach this handler.");
        }

        // Separate per-family gates allow wifi.* and ethernet.* to proceed concurrently while
        // preventing overlapping mutations on the same adapter family.
        var gate = targetFamily == NetworkAdapterFamily.Wifi ? _wifiGate : _ethernetGate;
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ExecuteCoreAsync(
                    command,
                    targetFamily,
                    deviceClass,
                    familyLabel,
                    verb,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async ValueTask<ActionHandlerResult> ExecuteCoreAsync(
        ActionCommand command,
        NetworkAdapterFamily targetFamily,
        string deviceClass,
        string familyLabel,
        ConfigActionVerb verb,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<NetworkAdapter> allAdapters;
        try
        {
            allAdapters = _controller.Enumerate();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ActionHandlerResult.Failed(
                familyLabel + " " + VerbName(verb) + " (device-disable) could not enumerate adapters.",
                exception.GetType().Name + ": " + exception.Message);
        }

        var targetAdapters = allAdapters
            .Where(adapter => adapter.Family == targetFamily)
            .ToList();

        if (!TrySelectTargetAdapters(targetAdapters, command.TargetDevice, deviceClass, out targetAdapters, out var targetError))
        {
            return ActionHandlerResult.Failed(
                familyLabel + " " + VerbName(verb) + " (device-disable): " + targetError,
                "Verify the selected adapter is present in this family or reset the target to 'auto'.");
        }

        if (targetAdapters.Count == 0)
        {
            return ActionHandlerResult.Ok(
                "no " + deviceClass + " adapters",
                familyLabel + " " + VerbName(verb) + " (device-disable): no "
                    + deviceClass + " adapters are present.");
        }

        var observed = new List<(NetworkAdapter Adapter, NetworkAdapterState State)>(targetAdapters.Count);
        foreach (var adapter in targetAdapters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            observed.Add((adapter, _controller.ReadState(adapter.InstanceId)));
        }

        var targetEnabled = verb switch
        {
            ConfigActionVerb.Off => false,
            ConfigActionVerb.On => true,
            ConfigActionVerb.Toggle => ResolveToggle(observed),
            _ => null,
        };

        if (targetEnabled is null)
        {
            return ActionHandlerResult.Failed(
                familyLabel + " toggle (device-disable): the state of every "
                    + deviceClass + " adapter could not be read.",
                "No " + deviceClass + " adapter reported enabled or disabled, so the direction of the toggle is unknown.");
        }

        var wantEnabled = targetEnabled.Value;
        var wantedState = wantEnabled ? NetworkAdapterState.Enabled : NetworkAdapterState.Disabled;

        var targetedIds = new HashSet<string>(
            targetAdapters.Select(static adapter => adapter.InstanceId),
            StringComparer.OrdinalIgnoreCase);
        var targetHasActive = observed.Any(entry =>
            entry.Adapter.IsActive && entry.State != NetworkAdapterState.Disabled);
        var otherFamilyHasActive = allAdapters.Any(adapter =>
            !targetedIds.Contains(adapter.InstanceId) && adapter.IsActive);
        var isSoleActiveConnection = !wantEnabled && targetHasActive && !otherFamilyHasActive;
        var soleConnectionLogged = false;
        var soleConnectionCut = false;

        var items = new List<ActionItemResult>(observed.Count);
        string? recordFailure = null;
        var clearFailed = false;

        foreach (var (adapter, prior) in observed)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (prior == wantedState)
            {
                items.Add(Item(
                    adapter,
                    ActionStatus.Ok,
                    prior,
                    prior,
                    "already " + NetworkAdapterStates.Describe(prior)));

                continue;
            }

            if (prior == NetworkAdapterState.Unknown && !wantEnabled)
            {
                items.Add(Item(
                    adapter,
                    ActionStatus.Failed,
                    prior,
                    prior,
                    "the adapter state could not be read, so it was not disabled"));

                continue;
            }

            if (!wantEnabled)
            {
                // Write the recovery entry before touching the adapter so an interrupted cut
                // can never strand the machine offline without undo.
                var entry = new StateDeviceEntry
                {
                    InstanceId = adapter.InstanceId,
                    DeviceClass = deviceClass,
                    PriorEnabled = true,
                    ActionId = command.ActionId,
                    PersistOnCleanExit = command.PersistOnCleanExit,
                    PersistOnReboot = command.PersistOnReboot,
                };

                var recorded = await RecordAsync(
                        new DeviceChangeSet { Disabled = [entry] },
                        command,
                        deviceClass,
                        cancellationToken)
                    .ConfigureAwait(false);

                if (recorded is not null)
                {
                    recordFailure = recorded;
                    items.Add(Item(
                        adapter,
                        ActionStatus.Failed,
                        prior,
                        prior,
                        "the change could not be recorded, so the adapter was not disabled",
                        recorded));

                    continue;
                }

                if (isSoleActiveConnection && adapter.IsActive && !soleConnectionLogged)
                {
                    soleConnectionLogged = true;
                    _logger.Warning(
                        "Cutting the machine's sole active network connection (" + deviceClass
                            + ": " + adapter.InstanceId + "); proceeding and recorded for restore.",
                        "network.sole_connection_cut");
                }
            }

            var verified = prior;
            string? changeDetail = null;
            var itemStatus = ActionStatus.Failed;
            var itemMessage = "the device did not reach the requested state";

            try
            {
                var change = await _controller
                    .SetEnabledAsync(adapter.InstanceId, wantEnabled, cancellationToken)
                    .ConfigureAwait(false);
                changeDetail = change.Detail;

                if (!change.Started)
                {
                    itemMessage = "the adapter change could not be started";
                }
                else
                {
                    verified = await _controller
                        .WaitForStateAsync(adapter.InstanceId, wantedState, cancellationToken)
                        .ConfigureAwait(false);

                    if (verified == wantedState)
                    {
                        itemStatus = ActionStatus.Ok;
                        itemMessage = wantEnabled ? "enabled" : "disabled";
                    }
                    else
                    {
                        itemMessage = change.TimedOut
                            ? "the adapter change timed out"
                            : "the device did not reach the requested state";
                        changeDetail = JoinDetail(
                            change.Detail,
                            "readback " + NetworkAdapterStates.Describe(verified));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                verified = TryReadState(adapter.InstanceId);
                var exceptionDetail = exception.GetType().Name + ": " + exception.Message;

                if (verified == wantedState)
                {
                    itemStatus = ActionStatus.Ok;
                    itemMessage = wantEnabled ? "enabled" : "disabled";
                    changeDetail = exceptionDetail;
                }
                else
                {
                    itemMessage = "the adapter change failed";
                    changeDetail = JoinDetail(
                        exceptionDetail,
                        "readback " + NetworkAdapterStates.Describe(verified));
                }
            }

            if (verified == NetworkAdapterState.Enabled
                && !await ClearRecordAsync(adapter.InstanceId, command, deviceClass, cancellationToken)
                    .ConfigureAwait(false))
            {
                clearFailed = true;
            }

            if (wantEnabled && verified == NetworkAdapterState.Enabled)
            {
                (itemMessage, changeDetail) = await VerifyRecoveryAsync(
                        adapter,
                        itemMessage,
                        changeDetail,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            if (isSoleActiveConnection && adapter.IsActive && !wantEnabled)
            {
                if (verified == NetworkAdapterState.Disabled)
                {
                    soleConnectionCut = true;
                    changeDetail = JoinDetail(changeDetail, SoleConnectionCutWarning);
                }
                else
                {
                    changeDetail = JoinDetail(changeDetail, SoleConnectionTargetWarning);
                }
            }

            items.Add(Item(
                adapter,
                itemStatus,
                prior,
                verified,
                itemMessage,
                changeDetail));
        }

        var summary = Summarize(items, wantEnabled);
        var message = familyLabel + " " + VerbName(verb) + " (device-disable): " + summary + ".";

        var soleWarning = soleConnectionCut
            ? SoleConnectionCutWarning
            : (soleConnectionLogged ? SoleConnectionTargetWarning : null);

        if (soleWarning is not null)
        {
            message += " " + soleWarning;
        }

        if (recordFailure is not null)
        {
            message += " An adapter was left alone because its change could not be recorded.";
        }
        else if (clearFailed)
        {
            message += " A recovery record could not be cleared; restore will re-check it.";
        }

        var resultDetail = JoinDetail(recordFailure, soleWarning);

        return ActionHandlerResult.FromItems(
            summary,
            items,
            message,
            resultDetail);
    }

    private async ValueTask<(string Message, string? Detail)> VerifyRecoveryAsync(
        NetworkAdapter adapter,
        string baseMessage,
        string? baseDetail,
        CancellationToken cancellationToken)
    {
        try
        {
            var recovery = await _controller
                .WaitForRecoveryAsync(adapter, cancellationToken)
                .ConfigureAwait(false);

            var recoveryDetail = recovery.Describe();
            var combinedDetail = JoinDetail(baseDetail, recoveryDetail);

            if (recovery.IsRecovered)
            {
                return (baseMessage, combinedDetail);
            }

            return recovery.IsLinkUp
                ? (baseMessage + " (link up without full route/DNS)", combinedDetail)
                : (baseMessage + " (link not up)", combinedDetail);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return (
                baseMessage + " (recovery check failed)",
                JoinDetail(baseDetail, "recovery check failed: " + exception.Message));
        }
    }

    private static bool TryResolveFamily(
        string? actionId,
        out NetworkAdapterFamily family,
        out string deviceClass,
        out string familyLabel,
        out ConfigActionVerb verb)
    {
        if (ConfigActionCatalog.TryParseDeviceAction(actionId, out var device, out verb))
        {
            switch (device)
            {
                case ConfigDeviceKind.Wifi:
                    family = NetworkAdapterFamily.Wifi;
                    deviceClass = StateVocabulary.Wifi;
                    familyLabel = "WIFI";
                    return true;
                case ConfigDeviceKind.Ethernet:
                    family = NetworkAdapterFamily.Ethernet;
                    deviceClass = StateVocabulary.Ethernet;
                    familyLabel = "ETHERNET";
                    return true;
            }
        }

        family = default;
        deviceClass = string.Empty;
        familyLabel = string.Empty;
        verb = default;
        return false;
    }

    private static bool? ResolveToggle(
        IReadOnlyList<(NetworkAdapter Adapter, NetworkAdapterState State)> observed)
    {
        if (observed.Any(entry => entry.State == NetworkAdapterState.Enabled))
        {
            return false;
        }

        if (observed.Any(entry => entry.State == NetworkAdapterState.Disabled))
        {
            return true;
        }

        return null;
    }

    private async ValueTask<string?> RecordAsync(
        DeviceChangeSet changes,
        ActionCommand command,
        string deviceClass,
        CancellationToken cancellationToken)
    {
        try
        {
            var outcome = await _recorder
                .RecordAsync(changes, command.Caller, cancellationToken)
                .ConfigureAwait(false);

            if (outcome.Recorded)
            {
                return null;
            }

            _logger.Error(
                "Network (" + deviceClass + ") change from " + command.Caller
                    + " was not recorded: " + outcome.Failure,
                "network.record_failed");

            return outcome.Failure ?? "the state file could not be written";
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.Error(
                "Network (" + deviceClass + ") record failed: "
                    + exception.GetType().Name + ": " + exception.Message,
                "network.record_failed");

            return "the state file could not be written: " + exception.Message;
        }
    }

    private async ValueTask<bool> ClearRecordAsync(
        string instanceId,
        ActionCommand command,
        string deviceClass,
        CancellationToken cancellationToken)
    {
        try
        {
            var outcome = await _recorder
                .RecordAsync(
                    new DeviceChangeSet { Reenabled = [instanceId] },
                    command.Caller,
                    cancellationToken)
                .ConfigureAwait(false);

            if (outcome.Recorded)
            {
                return true;
            }

            _logger.Warning(
                "Network (" + deviceClass + ") record for " + instanceId
                    + " could not be cleared: " + outcome.Failure,
                "network.record_failed");

            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.Warning(
                "Network (" + deviceClass + ") record for " + instanceId
                    + " could not be cleared: " + exception.GetType().Name + ": " + exception.Message,
                "network.record_failed");

            return false;
        }
    }

    private NetworkAdapterState TryReadState(string instanceId)
    {
        try
        {
            return _controller.ReadState(instanceId);
        }
        catch (Exception)
        {
            return NetworkAdapterState.Unknown;
        }
    }

    private static ActionItemResult Item(
        NetworkAdapter adapter,
        ActionStatus status,
        NetworkAdapterState prior,
        NetworkAdapterState verified,
        string message,
        string? detail = null) =>
        new()
        {
            ItemId = adapter.InstanceId,
            Status = status,
            PriorState = NetworkAdapterStates.Describe(prior),
            VerifiedState = NetworkAdapterStates.Describe(verified),
            Message = message,
            Detail = JoinDetail(adapter.Description, detail),
        };

    private static string Summarize(IReadOnlyList<ActionItemResult> items, bool wantEnabled)
    {
        var succeeded = items.Count(item => item.Status == ActionStatus.Ok);
        var failed = items.Count - succeeded;
        var state = wantEnabled ? NetworkAdapterStates.Enabled : NetworkAdapterStates.Disabled;

        return failed == 0
            ? succeeded + " " + state
            : succeeded + " " + state + ", " + failed + " failed";
    }

    private static string? JoinDetail(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first))
        {
            return string.IsNullOrWhiteSpace(second) ? null : second;
        }

        return string.IsNullOrWhiteSpace(second) ? first : first + "; " + second;
    }

    private static bool TrySelectTargetAdapters(
        List<NetworkAdapter> candidates,
        string? rawTarget,
        string deviceClass,
        out List<NetworkAdapter> selected,
        out string error)
    {
        if (ConfigActionCatalog.IsAutoDeviceTarget(rawTarget))
        {
            selected = candidates;
            error = string.Empty;
            return true;
        }

        var target = rawTarget!.Trim();

        // Match strictly within this family's enumerated adapters; cross-family targets fail closed.
        var byInstanceId = candidates.FirstOrDefault(adapter =>
            string.Equals(adapter.InstanceId, target, StringComparison.OrdinalIgnoreCase));
        if (byInstanceId is not null)
        {
            selected = [byInstanceId];
            error = string.Empty;
            return true;
        }

        if (Guid.TryParse(target, out var netCfgGuid))
        {
            var byCfgGuid = candidates.FirstOrDefault(adapter => adapter.NetCfgInstanceId == netCfgGuid);
            if (byCfgGuid is not null)
            {
                selected = [byCfgGuid];
                error = string.Empty;
                return true;
            }
        }

        var byDescription = candidates
            .Where(adapter => !string.IsNullOrWhiteSpace(adapter.Description)
                && string.Equals(adapter.Description, target, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (byDescription.Count == 1)
        {
            selected = byDescription;
            error = string.Empty;
            return true;
        }

        selected = [];
        error = byDescription.Count > 1
            ? $"multiple {deviceClass} adapters match '{target}'; select by exact device ID."
            : $"target {deviceClass} adapter '{target}' was not found.";
        return false;
    }

    private static string VerbName(ConfigActionVerb verb) =>
        verb switch
        {
            ConfigActionVerb.Off => "off",
            ConfigActionVerb.On => "on",
            ConfigActionVerb.Toggle => "toggle",
            _ => "action",
        };
}
