namespace DeviceControl.Service.Windows.Actions.Camera;

/// <summary>
/// One present camera device, as the OS reports it.
/// </summary>
/// <remarks>
/// <see cref="InstanceId"/> is used only inside the service: it is the handle the controller
/// disables and reads back, and the value the state file records. It never comes from a caller.
/// </remarks>
public sealed record CameraDevice
{
    /// <summary>OS device instance id.</summary>
    public required string InstanceId { get; init; }

    /// <summary>Device description, when the OS supplied one.</summary>
    public string? Description { get; init; }
}

/// <summary>
/// Enablement of one camera device node, read through CfgMgr32.
/// </summary>
/// <remarks>
/// <see cref="Unknown"/> is not a synonym for "off": it means the node could not be located or
/// its status could not be read. A change is never recorded as successful from that value.
/// </remarks>
public enum CameraDeviceState
{
    /// <summary>The node state could not be read.</summary>
    Unknown = 0,

    /// <summary>The node is started.</summary>
    Enabled = 1,

    /// <summary>The node carries <c>CM_PROB_DISABLED</c>.</summary>
    Disabled = 2,
}

/// <summary>The state labels written to results and to the state file.</summary>
public static class CameraDeviceStates
{
    /// <summary>Readback value for a started camera node.</summary>
    public const string Enabled = "enabled";

    /// <summary>Readback value for a disabled camera node.</summary>
    public const string Disabled = "disabled";

    /// <summary>Readback value when the state could not be read.</summary>
    public const string Unknown = "unknown";

    /// <summary>Maps a state to the stable label used in results.</summary>
    public static string Describe(CameraDeviceState state) =>
        state switch
        {
            CameraDeviceState.Enabled => Enabled,
            CameraDeviceState.Disabled => Disabled,
            _ => Unknown,
        };
}

/// <summary>
/// What one <c>pnputil</c> invocation reported.
/// </summary>
/// <remarks>
/// This is not the result of the action: an exit code of zero means the command was accepted,
/// not that the device node changed. The caller must read the node back through
/// <see cref="ICameraDeviceController.WaitForStateAsync"/> before claiming anything.
/// </remarks>
public sealed record CameraDeviceChange
{
    /// <summary>True when the process started and was not killed for exceeding its budget.</summary>
    public required bool Started { get; init; }

    /// <summary>Process exit code, or -1 when the process did not run to completion.</summary>
    public required int ExitCode { get; init; }

    /// <summary>Trimmed command output and exit code, for a failure detail.</summary>
    public string? Detail { get; init; }
}

/// <summary>
/// The OS operations the camera action and its restorer need.
/// </summary>
/// <remarks>
/// <para>
/// The seam exists so the mechanics (enumerate, change, poll) can be tested without touching
/// hardware, and so M3-3 can reuse the same shape for network adapters.
/// </para>
/// <para>
/// <b>Readback is mandatory.</b> <see cref="SetEnabledAsync"/> only reports that a command ran;
/// callers must use <see cref="WaitForStateAsync"/> and report what the node says.
/// </para>
/// </remarks>
public interface ICameraDeviceController
{
    /// <summary>Every present camera device, with no duplicates.</summary>
    IReadOnlyList<CameraDevice> Enumerate();

    /// <summary>Reads the node state, or <see cref="CameraDeviceState.Unknown"/>.</summary>
    CameraDeviceState ReadState(string instanceId);

    /// <summary>Runs <c>pnputil</c> to disable or enable one node.</summary>
    ValueTask<CameraDeviceChange> SetEnabledAsync(
        string instanceId,
        bool enabled,
        CancellationToken cancellationToken);

    /// <summary>
    /// Polls until the node reports <paramref name="expected"/> or the verification window ends.
    /// </summary>
    /// <returns>The last state read, which may still differ from <paramref name="expected"/>.</returns>
    ValueTask<CameraDeviceState> WaitForStateAsync(
        string instanceId,
        CameraDeviceState expected,
        CancellationToken cancellationToken);
}
