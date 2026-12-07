using System.Runtime.InteropServices;
using DeviceControl.Core.Devices;
using DeviceControl.Core.Logging;
using DeviceControl.Windows.Devices;

namespace DeviceControl.Service.Windows.Actions.Camera;

public sealed class CameraDeviceController : ICameraDeviceController
{
    internal static readonly TimeSpan VerificationWindow = TimeSpan.FromSeconds(4);

    internal static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    internal static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(8);

    private const string UsbVideoService = "usbvideo";

    private enum CameraScanMode
    {
        AllCameraClass = 0,
        UsbVideoOrVirtual = 1,
        VirtualOnly = 2,
    }

    private readonly ILogger _logger;

    public CameraDeviceController(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public IReadOnlyList<CameraDevice> Enumerate()
    {
        var devices = new List<CameraDevice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Camera is scanned unfiltered; Image contributes usbvideo and virtual camera nodes;
        // MEDIA is filtered strictly to known virtual camera drivers so audio devices are ignored.
        AddClass(devices, seen, SetupApiNativeMethods.GuidDevClassCamera, CameraScanMode.AllCameraClass);
        AddClass(devices, seen, SetupApiNativeMethods.GuidDevClassImage, CameraScanMode.UsbVideoOrVirtual);
        AddClass(devices, seen, SetupApiNativeMethods.GuidDevClassMedia, CameraScanMode.VirtualOnly);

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

    private void AddClass(
        List<CameraDevice> devices,
        HashSet<string> seen,
        Guid classGuid,
        CameraScanMode mode)
    {
        using var set = SetupApiNativeMethods.SetupDiGetClassDevs(
            ref classGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            SetupApiNativeMethods.DigcfPresent);

        if (set.IsInvalid)
        {
            _logger.Warning(
                "Camera enumeration failed for class " + classGuid + " (SetupDiGetClassDevs "
                    + Marshal.GetLastWin32Error() + ").",
                "camera.enumerate_failed");
            return;
        }

        for (uint index = 0; ; index++)
        {
            var info = new SetupApiNativeMethods.SpDevinfoData
            {
                Size = (uint)Marshal.SizeOf<SetupApiNativeMethods.SpDevinfoData>(),
            };

            if (!SetupApiNativeMethods.SetupDiEnumDeviceInfo(set, index, ref info))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != SetupApiNativeMethods.ErrorNoMoreItems)
                {
                    _logger.Warning(
                        "Camera enumeration stopped after " + index + " device(s) for class "
                            + classGuid + " (SetupDiEnumDeviceInfo " + error + ").",
                        "camera.enumerate_failed");
                }

                return;
            }

            var instanceId = SetupApiNativeMethods.ReadInstanceId(set, ref info);
            if (instanceId is null || !seen.Add(instanceId))
            {
                continue;
            }

            var serviceName = SetupApiNativeMethods.ReadStringProperty(set, ref info, SetupApiNativeMethods.SpdrpService);
            var description = SetupApiNativeMethods.ReadStringProperty(set, ref info, SetupApiNativeMethods.SpdrpDeviceDesc);

            bool isVirtual;
            switch (mode)
            {
                case CameraScanMode.AllCameraClass:
                    isVirtual = VirtualCameraMatcher.IsVirtualCamera(
                        instanceId,
                        serviceName,
                        description,
                        isCameraClass: true);
                    break;

                case CameraScanMode.UsbVideoOrVirtual:
                    if (string.Equals(serviceName, UsbVideoService, StringComparison.OrdinalIgnoreCase))
                    {
                        isVirtual = VirtualCameraMatcher.IsVirtualCameraInAuxiliaryClass(
                            instanceId,
                            serviceName,
                            description);
                    }
                    else if (VirtualCameraMatcher.IsVirtualCameraInAuxiliaryClass(
                        instanceId,
                        serviceName,
                        description))
                    {
                        isVirtual = true;
                    }
                    else
                    {
                        seen.Remove(instanceId);
                        continue;
                    }

                    break;

                case CameraScanMode.VirtualOnly:
                    if (!VirtualCameraMatcher.IsVirtualCameraInAuxiliaryClass(
                        instanceId,
                        serviceName,
                        description))
                    {
                        seen.Remove(instanceId);
                        continue;
                    }

                    isVirtual = true;
                    break;

                default:
                    isVirtual = false;
                    break;
            }

            devices.Add(new CameraDevice
            {
                InstanceId = instanceId,
                Description = description,
                IsVirtual = isVirtual,
            });
        }
    }
}
