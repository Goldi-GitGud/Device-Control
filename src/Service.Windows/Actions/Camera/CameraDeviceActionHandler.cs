using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;
using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Actions.Camera;

/// <summary>
/// The camera cut at L2: disable every present camera device, read it back, and record what was
/// changed so the service can enable it again.
/// </summary>
/// <remarks>
/// <para>
/// <b>Mechanism.</b> <c>device-disable</c>, the L2 mechanism selected for the camera (PLAN §5/§6,
/// decision 14). The camera privacy consent store (L1) was proven ineffective on build 26200, so
/// there is no fallback: a refused device change is reported as a failure.
/// </para>
/// <para>
/// <b>Readback decides, not the exit code.</b> <c>pnputil</c> accepting a command only means the
/// request was parsed. Every device is re-read through CfgMgr32, and a device that does not reach
/// the requested state is a failed item with the last readback in its detail.
/// </para>
/// <para>
/// <b>Only real changes are recorded, and the record comes first.</b> A camera already in the
/// requested state is left alone and not recorded: restoring it later would be a change the user
/// did not make. A camera that must be disabled is written to the state file <i>before</i> the
/// device change, so a stop or an expired budget between the two calls cannot leave a disabled
/// camera with no undo; the entry is cleared when the readback shows the camera is enabled again.
/// </para>
/// <para>
/// <b>An unrecordable disable is not attempted.</b> If the state file refuses the record, the
/// camera is left untouched and reported as failed. The one rule this action must never break is
/// that after the app or service stops, everything it changed is restored.
/// </para>
/// </remarks>
public sealed class CameraDeviceActionHandler
{
    /// <summary>The stable mechanism label reported to the service log and the tray.</summary>
    public const string MechanismName = "device-disable";

    private readonly ICameraDeviceController _controller;
    private readonly IDeviceChangeRecorder _recorder;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    /// <summary>Creates the handler over the OS controller and the state recorder.</summary>
    public CameraDeviceActionHandler(
        ICameraDeviceController controller,
        IDeviceChangeRecorder recorder,
        ILogger logger)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>True when <paramref name="actionId"/> belongs to the camera family.</summary>
    public static bool Handles(string? actionId) =>
        ConfigActionCatalog.TryParseDeviceAction(actionId, out var device, out _)
        && device == ConfigDeviceKind.Camera;

    /// <summary>Applies one camera action and returns what was read back.</summary>
    public async ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        if (!ConfigActionCatalog.TryParseDeviceAction(
                command.ActionId,
                out var device,
                out var verb)
            || device != ConfigDeviceKind.Camera)
        {
            return ActionHandlerResult.Failed(
                "CAMERA action '" + command.ActionId + "' is not handled by device-disable.",
                "Only camera.off, camera.on, and camera.toggle reach this handler.");
        }

        // Concurrent IPC clients must never interleave read/record/pnputil passes over the same cameras.
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ExecuteCoreAsync(command, verb, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async ValueTask<ActionHandlerResult> ExecuteCoreAsync(
        ActionCommand command,
        ConfigActionVerb verb,
        CancellationToken cancellationToken)
    {

        IReadOnlyList<CameraDevice> devices;
        try
        {
            devices = _controller.Enumerate();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ActionHandlerResult.Failed(
                "CAMERA " + VerbName(verb) + " (device-disable) could not enumerate cameras.",
                exception.GetType().Name + ": " + exception.Message);
        }

        if (devices.Count == 0)
        {
            return ActionHandlerResult.Ok(
                "no camera devices",
                "CAMERA " + VerbName(verb) + " (device-disable): no camera devices are present.");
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
                "CAMERA toggle (device-disable): the state of every camera could not be read.",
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
                            "the device did not reach the requested state",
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
        var message = "CAMERA " + VerbName(verb) + " (device-disable): " + summary + ".";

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

    /// <summary>
    /// Toggle turns every camera off when any camera is on, and on when none is on.
    /// </summary>
    /// <remarks>
    /// A camera whose state is unknown does not decide the direction: an unknown node is not
    /// evidence that a camera is in use. Once the direction is known, an unknown node is handled
    /// by the per-device rules (disable is refused, enable is attempted and read back).
    /// </remarks>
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

    /// <summary>
    /// Writes the record for a camera that is about to be disabled, and returns null on success
    /// or the reason it was refused.
    /// </summary>
    /// <remarks>
    /// Called before the device change: a record that cannot be written means the change must not
    /// be made, because nothing would put the camera back.
    /// </remarks>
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

    /// <summary>
    /// Removes the recovery record for a camera that is enabled again, so a later restore does
    /// not have to re-check it.
    /// </summary>
    /// <remarks>
    /// A failed clear is not a hardware failure: the record names a camera that is enabled, and
    /// the restorer reads the node, sees <c>Enabled</c>, and drops the entry without changing
    /// anything. It is still reported so the state file does not fail silently.
    /// </remarks>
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

    private static string VerbName(ConfigActionVerb verb) =>
        verb switch
        {
            ConfigActionVerb.Off => "off",
            ConfigActionVerb.On => "on",
            ConfigActionVerb.Toggle => "toggle",
            _ => "action",
        };
}
