using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;
using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Actions.Camera;

public sealed class CameraDeviceActionHandler
{
    public const string MechanismName = "device-disable";

    private readonly ICameraDeviceController _controller;
    private readonly IDeviceChangeRecorder _recorder;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    public CameraDeviceActionHandler(
        ICameraDeviceController controller,
        IDeviceChangeRecorder recorder,
        ILogger logger)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public static bool Handles(string? actionId) =>
        (ConfigActionCatalog.TryParseDeviceAction(actionId, out var device, out _)
            && device == ConfigDeviceKind.Camera)
        || ConfigActionCatalog.IsVirtualCameraAction(actionId);

    public async ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        ConfigActionVerb verb;
        bool virtualOnly;

        if (ConfigActionCatalog.TryParseDeviceAction(command.ActionId, out var device, out verb)
            && device == ConfigDeviceKind.Camera)
        {
            virtualOnly = false;
        }
        else if (ConfigActionCatalog.TryParseVirtualCameraVerb(command.ActionId, out verb))
        {
            virtualOnly = true;
        }
        else
        {
            return ActionHandlerResult.Failed(
                "CAMERA action '" + command.ActionId + "' is not handled by device-disable.",
                "Only camera.* and vcam.* reach this handler.");
        }

        // Concurrent IPC clients must never interleave read/record/pnputil passes over the same cameras.
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ExecuteCoreAsync(command, verb, virtualOnly, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async ValueTask<ActionHandlerResult> ExecuteCoreAsync(
        ActionCommand command,
        ConfigActionVerb verb,
        bool virtualOnly,
        CancellationToken cancellationToken)
    {
        var label = virtualOnly ? "VIRTUAL CAMERA" : "CAMERA";

        IReadOnlyList<CameraDevice> devices;
        try
        {
            devices = _controller.Enumerate();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ActionHandlerResult.Failed(
                label + " " + VerbName(verb) + " (device-disable) could not enumerate cameras.",
                exception.GetType().Name + ": " + exception.Message);
        }

        if (virtualOnly)
        {
            devices = devices.Where(static d => d.IsVirtual).ToArray();
        }

        if (!TrySelectTargetDevices(devices, command.TargetDevice, virtualOnly, out devices, out var targetError))
        {
            return ActionHandlerResult.Failed(
                label + " " + VerbName(verb) + " (device-disable): " + targetError,
                "Verify the selected camera is connected or reset the target to 'auto'.");
        }

        if (devices.Count == 0)
        {
            return virtualOnly
                ? ActionHandlerResult.Ok(
                    "none",
                    label + " " + VerbName(verb) + " (device-disable): no PnP virtual camera drivers found.")
                : ActionHandlerResult.Ok(
                    "no camera devices",
                    label + " " + VerbName(verb) + " (device-disable): no camera devices are present.");
        }

        var observed = new List<(CameraDevice Device, CameraDeviceState State)>(devices.Count);
        foreach (var camera in devices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            observed.Add((camera, _controller.ReadState(camera.InstanceId)));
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
                label + " toggle (device-disable): the state of every camera could not be read.",
                "No camera reported enabled or disabled, so the direction of the toggle is unknown.");
        }

        var items = new List<ActionItemResult>(observed.Count);
        var wantEnabled = targetEnabled.Value;
        var wantedState = wantEnabled ? CameraDeviceState.Enabled : CameraDeviceState.Disabled;
        var recordFailure = (string?)null;
        var clearFailed = false;

        foreach (var (camera, prior) in observed)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (prior == wantedState)
            {
                items.Add(Item(
                    camera,
                    ActionStatus.Ok,
                    prior,
                    prior,
                    "already " + CameraDeviceStates.Describe(prior)));

                continue;
            }

            if (prior == CameraDeviceState.Unknown && !wantEnabled)
            {
                // A disable that cannot be read back cannot be recorded, and an unrecorded
                // disable would survive the app. Refuse it instead of guessing.
                items.Add(Item(
                    camera,
                    ActionStatus.Failed,
                    prior,
                    prior,
                    "the camera state could not be read, so it was not disabled"));

                continue;
            }

            if (!wantEnabled)
            {
                // Write the record before touching the device. If the service stops, or the
                // action's budget expires between the two calls, the entry is already in the
                // file and restore enables the camera; with the write last, a timeout would
                // leave a disabled camera with no undo.
                var entry = new StateDeviceEntry
                {
                    InstanceId = camera.InstanceId,
                    DeviceClass = StateVocabulary.Camera,
                    PriorEnabled = true,
                    ActionId = command.ActionId,
                    PersistOnCleanExit = command.PersistOnCleanExit,
                    PersistOnReboot = command.PersistOnReboot,
                };

                var recorded = await RecordAsync(
                        new DeviceChangeSet { Disabled = [entry] },
                        command,
                        cancellationToken)
                    .ConfigureAwait(false);

                if (recorded is not null)
                {
                    recordFailure = recorded;
                    items.Add(Item(
                        camera,
                        ActionStatus.Failed,
                        prior,
                        prior,
                        "the change could not be recorded, so the camera was not disabled",
                        recorded));

                    continue;
                }
            }

            var verified = prior;

            try
            {
                var change = await _controller
                    .SetEnabledAsync(camera.InstanceId, wantEnabled, cancellationToken)
                    .ConfigureAwait(false);

                if (!change.Started)
                {
                    items.Add(Item(
                        camera,
                        ActionStatus.Failed,
                        prior,
                        prior,
                        "the device change could not be started",
                        change.Detail));
                }
                else
                {
                    verified = await _controller
                        .WaitForStateAsync(camera.InstanceId, wantedState, cancellationToken)
                        .ConfigureAwait(false);

                    items.Add(verified == wantedState
                        ? Item(
                            camera,
                            ActionStatus.Ok,
                            prior,
                            verified,
                            wantEnabled ? "enabled" : "disabled",
                            change.Detail)
                        : Item(
                            camera,
                            ActionStatus.Failed,
                            prior,
                            verified,
                            change.TimedOut
                                ? "the device change timed out"
                                : "the device did not reach the requested state",
                            JoinDetail(
                                change.Detail,
                                "readback " + CameraDeviceStates.Describe(verified))));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                // The command failed, but it may still have changed the node. Re-read so the
                // readback decides the status rather than the exception.
                verified = TryReadState(camera.InstanceId);
                var detail = exception.GetType().Name + ": " + exception.Message;

                items.Add(verified == wantedState
                    ? Item(
                        camera,
                        ActionStatus.Ok,
                        prior,
                        verified,
                        wantEnabled ? "enabled" : "disabled",
                        detail)
                    : Item(
                        camera,
                        ActionStatus.Failed,
                        prior,
                        verified,
                        "the device change failed",
                        JoinDetail(
                            detail,
                            "readback " + CameraDeviceStates.Describe(verified))));
            }

            if (verified == CameraDeviceState.Enabled
                && !await ClearRecordAsync(camera.InstanceId, command, cancellationToken)
                    .ConfigureAwait(false))
            {
                clearFailed = true;
            }
        }

        var summary = Summarize(items, wantEnabled);
        var message = label + " " + VerbName(verb) + " (device-disable): " + summary + ".";

        if (recordFailure is not null)
        {
            message += " A camera was left alone because its change could not be recorded.";
        }
        else if (clearFailed)
        {
            message += " A recovery record could not be cleared; restore will re-check it.";
        }

        return ActionHandlerResult.FromItems(
            summary,
            items,
            message,
            recordFailure);
    }

    private static bool? ResolveToggle(
        IReadOnlyList<(CameraDevice Device, CameraDeviceState State)> observed)
    {
        if (observed.Any(entry => entry.State == CameraDeviceState.Enabled))
        {
            return false;
        }

        if (observed.Any(entry => entry.State == CameraDeviceState.Disabled))
        {
            return true;
        }

        return null;
    }

    private async ValueTask<string?> RecordAsync(
        DeviceChangeSet changes,
        ActionCommand command,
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
                "Camera change from " + command.Caller + " was not recorded: " + outcome.Failure,
                "camera.record_failed");

            return outcome.Failure ?? "the state file could not be written";
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.Error(
                "Camera record failed: " + exception.GetType().Name + ": " + exception.Message,
                "camera.record_failed");

            return "the state file could not be written: " + exception.Message;
        }
    }

    private async ValueTask<bool> ClearRecordAsync(
        string instanceId,
        ActionCommand command,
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
                "Camera record for " + instanceId + " could not be cleared: " + outcome.Failure,
                "camera.record_failed");

            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.Warning(
                "Camera record for " + instanceId + " could not be cleared: "
                    + exception.GetType().Name + ": " + exception.Message,
                "camera.record_failed");

            return false;
        }
    }

    private CameraDeviceState TryReadState(string instanceId)
    {
        try
        {
            return _controller.ReadState(instanceId);
        }
        catch (Exception)
        {
            // A read that throws is not evidence that the node is enabled.
            return CameraDeviceState.Unknown;
        }
    }

    private static ActionItemResult Item(
        CameraDevice camera,
        ActionStatus status,
        CameraDeviceState prior,
        CameraDeviceState verified,
        string message,
        string? detail = null) =>
        new()
        {
            ItemId = camera.InstanceId,
            Status = status,
            PriorState = CameraDeviceStates.Describe(prior),
            VerifiedState = CameraDeviceStates.Describe(verified),
            Message = message,
            Detail = JoinDetail(camera.Description, detail),
        };

    private static string Summarize(IReadOnlyList<ActionItemResult> items, bool wantEnabled)
    {
        var succeeded = items.Count(item => item.Status == ActionStatus.Ok);
        var failed = items.Count - succeeded;
        var state = wantEnabled ? CameraDeviceStates.Enabled : CameraDeviceStates.Disabled;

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

    private static bool TrySelectTargetDevices(
        IReadOnlyList<CameraDevice> candidates,
        string? rawTarget,
        bool virtualOnly,
        out IReadOnlyList<CameraDevice> selected,
        out string error)
    {
        if (ConfigActionCatalog.IsAutoDeviceTarget(rawTarget))
        {
            selected = candidates;
            error = string.Empty;
            return true;
        }

        var target = rawTarget!.Trim();
        var kindLabel = virtualOnly ? "virtual camera" : "camera";

        // Match strictly against freshly enumerated hardware IDs so client input never reaches pnputil.exe directly.
        var byId = candidates.FirstOrDefault(device =>
            string.Equals(device.InstanceId, target, StringComparison.OrdinalIgnoreCase));
        if (byId is not null)
        {
            selected = [byId];
            error = string.Empty;
            return true;
        }

        var byDescription = candidates
            .Where(device => !string.IsNullOrWhiteSpace(device.Description)
                && string.Equals(device.Description, target, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (byDescription.Length == 1)
        {
            selected = byDescription;
            error = string.Empty;
            return true;
        }

        selected = Array.Empty<CameraDevice>();
        error = byDescription.Length > 1
            ? $"multiple {kindLabel}s match '{target}'; select by exact device instance ID."
            : $"target {kindLabel} '{target}' was not found.";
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
