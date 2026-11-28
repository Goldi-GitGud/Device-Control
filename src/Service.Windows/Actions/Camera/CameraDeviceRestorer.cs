using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Actions.Camera;

/// <summary>
/// Enables camera devices the service disabled, and reads the node back before reporting
/// success.
/// </summary>
/// <remarks>
/// <para>
/// Registered for the <c>camera</c> device class, so every camera entry the service writes is
/// undone by the same mechanism that changed it.
/// </para>
/// <para>
/// <b>A missing device is resolved, not failed.</b> A camera unplugged while it was disabled can
/// never be enabled again; its entry is dropped with a skip so restore does not retry it forever.
/// A device that is still present but unreadable is kept: that is a failure, not a resolution.
/// </para>
/// </remarks>
public sealed class CameraDeviceRestorer : IDeviceRestorer
{
    private readonly ICameraDeviceController _controller;

    /// <summary>Creates the restorer over the camera device controller.</summary>
    public CameraDeviceRestorer(ICameraDeviceController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
    }

    /// <inheritdoc />
    public string DeviceClass => StateVocabulary.Camera;

    /// <inheritdoc />
    public async ValueTask<RestoreAttempt> RestoreAsync(
        StateDeviceEntry entry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (!string.Equals(entry.DeviceClass, DeviceClass, StringComparison.Ordinal))
        {
            return RestoreAttempt.Skipped(
                "device class " + entry.DeviceClass + " is not handled by the camera restorer");
        }

        if (!entry.PriorEnabled)
        {
            // The device was disabled before the service touched it, so leaving it disabled is
            // the prior state.
            return RestoreAttempt.AlreadyRestored("prior state was disabled");
        }

        var state = _controller.ReadState(entry.InstanceId);

        if (state == CameraDeviceState.Unknown)
        {
            return IsPresent(entry.InstanceId)
                ? RestoreAttempt.Failed("the camera state could not be read")
                : RestoreAttempt.Skipped("the camera is no longer present", keepEntry: false);
        }

        if (state == CameraDeviceState.Enabled)
        {
            return RestoreAttempt.AlreadyRestored("already enabled");
        }

        var change = await _controller
            .SetEnabledAsync(entry.InstanceId, true, cancellationToken)
            .ConfigureAwait(false);

        if (!change.Started)
        {
            return RestoreAttempt.Failed(
                "the enable command could not be started: " + (change.Detail ?? "unknown"));
        }

        var verified = await _controller
            .WaitForStateAsync(entry.InstanceId, CameraDeviceState.Enabled, cancellationToken)
            .ConfigureAwait(false);

        return verified == CameraDeviceState.Enabled
            ? RestoreAttempt.Restored("enabled")
            : RestoreAttempt.Failed(
                "the camera did not report enabled; readback "
                    + CameraDeviceStates.Describe(verified)
                    + (change.Detail is null ? string.Empty : " (" + change.Detail + ")"));
    }

    private bool IsPresent(string instanceId)
    {
        var devices = _controller.Enumerate();
        foreach (var device in devices)
        {
            if (string.Equals(device.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
