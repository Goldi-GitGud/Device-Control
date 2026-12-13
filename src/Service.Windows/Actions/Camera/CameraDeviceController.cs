using DeviceControl.Core.Logging;
using DeviceControl.Windows.Devices;

namespace DeviceControl.Service.Windows.Actions.Camera;

public sealed class CameraDeviceController : ICameraDeviceController
{
    internal static readonly TimeSpan VerificationWindow = TimeSpan.FromSeconds(4);

    internal static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    internal static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(8);

    private readonly ILogger _logger;

    public CameraDeviceController(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public IReadOnlyList<CameraDevice> Enumerate()
    {
        var enumerated = SetupApiCameraEnumerator.Enumerate(
            onWarning: (message, eventName) => _logger.Warning(message, eventName));

        var devices = new List<CameraDevice>(enumerated.Count);
        foreach (var node in enumerated)
        {
            devices.Add(new CameraDevice
            {
                InstanceId = node.InstanceId,
                Description = node.Description,
            });
        }

        devices.Sort(static (left, right) =>
            string.Compare(left.InstanceId, right.InstanceId, StringComparison.OrdinalIgnoreCase));

        return devices;
    }

    public CameraDeviceState ReadState(string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        var locate = SetupApiNativeMethods.CmLocateDevNode(
            out var deviceInstance,
            instanceId,
            SetupApiNativeMethods.CmLocateDevnodeNormal);

        if (locate != SetupApiNativeMethods.CrSuccess)
        {
            // Debug, not Warning: this runs once per poll inside a change's verification
            // window, so a node that disappears would otherwise repeat the same line.
            _logger.Debug(
                "Camera state could not be located for " + instanceId + " (CM_Locate_DevNode "
                    + locate + ").",
                "camera.state_unavailable");
            return CameraDeviceState.Unknown;
        }

        var status = SetupApiNativeMethods.CmGetDevNodeStatus(
            out var nodeStatus,
            out var problemNumber,
            deviceInstance,
            0);

        if (status != SetupApiNativeMethods.CrSuccess)
        {
            _logger.Debug(
                "Camera state could not be read for " + instanceId + " (CM_Get_DevNode_Status "
                    + status + ").",
                "camera.state_unavailable");
            return CameraDeviceState.Unknown;
        }

        if ((nodeStatus & SetupApiNativeMethods.DnHasProblem) != 0)
        {
            return problemNumber == SetupApiNativeMethods.CmProbDisabled
                ? CameraDeviceState.Disabled
                : CameraDeviceState.Unknown;
        }

        return (nodeStatus & SetupApiNativeMethods.DnStarted) != 0
            ? CameraDeviceState.Enabled
            : CameraDeviceState.Unknown;
    }

    public async ValueTask<CameraDeviceChange> SetEnabledAsync(
        string instanceId,
        bool enabled,
        CancellationToken cancellationToken)
    {
        var result = await PnputilRunner.SetDeviceEnabledAsync(
            instanceId,
            enabled,
            CommandTimeout,
            cancellationToken).ConfigureAwait(false);

        return new CameraDeviceChange
        {
            Started = result.Started,
            TimedOut = result.TimedOut,
            ExitCode = result.ExitCode,
            Detail = result.Detail,
        };
    }

    public async ValueTask<CameraDeviceState> WaitForStateAsync(
        string instanceId,
        CameraDeviceState expected,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        var deadline = DateTime.UtcNow + VerificationWindow;
        var observed = CameraDeviceState.Unknown;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            observed = ReadState(instanceId);

            if (observed == expected || DateTime.UtcNow >= deadline)
            {
                return observed;
            }

            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }
}
