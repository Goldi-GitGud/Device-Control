using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DeviceControl.Core.Devices;
using DeviceControl.Core.Logging;

namespace DeviceControl.Service.Windows.Actions.Camera;

public sealed class CameraDeviceController : ICameraDeviceController
{
    internal static readonly TimeSpan VerificationWindow = TimeSpan.FromSeconds(4);

    internal static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    internal static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(8);

    internal static readonly string PnputilExecutablePath =
        Path.Combine(Environment.SystemDirectory, "pnputil.exe");

    private const int MaximumDetailLength = 500;

    private const int MaximumInstanceIdLength = 512;

    private const string UsbVideoService = "usbvideo";

    private static readonly Guid CameraClassGuid = new("ca3e7ab9-b4c3-4ae6-8251-579ef933890f");
    private static readonly Guid ImageClassGuid = new("6bdd1fc6-810f-11d0-bec7-08002be2092f");
    private static readonly Guid MediaClassGuid = new("4d36e96c-e325-11ce-bfc1-08002be10318");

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
        AddClass(devices, seen, CameraClassGuid, CameraScanMode.AllCameraClass);
        AddClass(devices, seen, ImageClassGuid, CameraScanMode.UsbVideoOrVirtual);
        AddClass(devices, seen, MediaClassGuid, CameraScanMode.VirtualOnly);

        devices.Sort(static (left, right) =>
            string.Compare(left.InstanceId, right.InstanceId, StringComparison.OrdinalIgnoreCase));

        return devices;
    }

    public CameraDeviceState ReadState(string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        var locate = CameraNativeMethods.CmLocateDevNode(
            out var deviceInstance,
            instanceId,
            CameraNativeMethods.CmLocateDevnodeNormal);

        if (locate != CameraNativeMethods.CrSuccess)
        {
            // Debug, not Warning: this runs once per poll inside a change's verification
            // window, so a node that disappears would otherwise repeat the same line.
            _logger.Debug(
                "Camera state could not be located for " + instanceId + " (CM_Locate_DevNode "
                    + locate + ").",
                "camera.state_unavailable");
            return CameraDeviceState.Unknown;
        }

        var status = CameraNativeMethods.CmGetDevNodeStatus(
            out var nodeStatus,
            out var problemNumber,
            deviceInstance,
            0);

        if (status != CameraNativeMethods.CrSuccess)
        {
            _logger.Debug(
                "Camera state could not be read for " + instanceId + " (CM_Get_DevNode_Status "
                    + status + ").",
                "camera.state_unavailable");
            return CameraDeviceState.Unknown;
        }

        if ((nodeStatus & CameraNativeMethods.DnHasProblem) != 0)
        {
            return problemNumber == CameraNativeMethods.CmProbDisabled
                ? CameraDeviceState.Disabled
                : CameraDeviceState.Unknown;
        }

        return (nodeStatus & CameraNativeMethods.DnStarted) != 0
            ? CameraDeviceState.Enabled
            : CameraDeviceState.Unknown;
    }

    public async ValueTask<CameraDeviceChange> SetEnabledAsync(
        string instanceId,
        bool enabled,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        // ArgumentList passes the instance id as one argument, so a node id containing spaces or
        // quote characters can never change the command line.
        var startInfo = new ProcessStartInfo(PnputilExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in BuildArguments(instanceId, enabled))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CommandTimeout);

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                return new CameraDeviceChange
                {
                    Started = false,
                    ExitCode = -1,
                    Detail = "pnputil could not be started",
                };
            }
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new CameraDeviceChange
            {
                Started = false,
                ExitCode = -1,
                Detail = "pnputil could not be started: " + exception.Message,
            };
        }

        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);

        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            return new CameraDeviceChange
            {
                Started = true,
                TimedOut = true,
                ExitCode = -1,
                Detail = "pnputil did not finish within "
                    + CommandTimeout.TotalSeconds + " seconds",
            };
        }

        var output = await ReadQuietlyAsync(stdout).ConfigureAwait(false);
        var error = await ReadQuietlyAsync(stderr).ConfigureAwait(false);

        return new CameraDeviceChange
        {
            Started = true,
            ExitCode = process.ExitCode,
            Detail = DescribeOutput(process.ExitCode, output, error),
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

    internal static IReadOnlyList<string> BuildArguments(string instanceId, bool enabled) =>
    [
        enabled ? "/enable-device" : "/disable-device",
        instanceId,
    ];

    private void AddClass(
        List<CameraDevice> devices,
        HashSet<string> seen,
        Guid classGuid,
        CameraScanMode mode)
    {
        var set = CameraNativeMethods.SetupDiGetClassDevs(
            ref classGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            CameraNativeMethods.DigcfPresent);

        if (set == CameraNativeMethods.InvalidHandleValue)
        {
            _logger.Warning(
                "Camera enumeration failed for class " + classGuid + " (SetupDiGetClassDevs "
                    + Marshal.GetLastWin32Error() + ").",
                "camera.enumerate_failed");
            return;
        }

        try
        {
            for (uint index = 0; ; index++)
            {
                var info = new CameraNativeMethods.SpDevinfoData
                {
                    Size = (uint)Marshal.SizeOf<CameraNativeMethods.SpDevinfoData>(),
                };

                if (!CameraNativeMethods.SetupDiEnumDeviceInfo(set, index, ref info))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error != CameraNativeMethods.ErrorNoMoreItems)
                    {
                        _logger.Warning(
                            "Camera enumeration stopped after " + index + " device(s) for class "
                                + classGuid + " (SetupDiEnumDeviceInfo " + error + ").",
                            "camera.enumerate_failed");
                    }

                    return;
                }

                var instanceId = ReadInstanceId(set, ref info);
                if (instanceId is null || !seen.Add(instanceId))
                {
                    continue;
                }

                var serviceName = ReadStringProperty(set, ref info, CameraNativeMethods.SpdrpService);
                var description = ReadStringProperty(set, ref info, CameraNativeMethods.SpdrpDeviceDesc);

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
        finally
        {
            _ = CameraNativeMethods.SetupDiDestroyDeviceInfoList(set);
        }
    }

    private static string? ReadInstanceId(
        IntPtr set,
        ref CameraNativeMethods.SpDevinfoData info)
    {
        var buffer = new StringBuilder(MaximumInstanceIdLength);

        if (!CameraNativeMethods.SetupDiGetDeviceInstanceId(
                set,
                ref info,
                buffer,
                buffer.Capacity,
                out _))
        {
            return null;
        }

        var value = buffer.ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string? ReadStringProperty(
        IntPtr set,
        ref CameraNativeMethods.SpDevinfoData info,
        uint property)
    {
        if (!CameraNativeMethods.SetupDiGetDeviceRegistryProperty(
                set,
                ref info,
                property,
                out _,
                null,
                0,
                out var requiredSize)
            || requiredSize == 0)
        {
            return null;
        }

        var buffer = new byte[requiredSize];
        if (!CameraNativeMethods.SetupDiGetDeviceRegistryProperty(
                set,
                ref info,
                property,
                out _,
                buffer,
                requiredSize,
                out var written)
            || written == 0)
        {
            return null;
        }

        var value = Encoding.Unicode.GetString(buffer, 0, (int)written).TrimEnd('\0');
        return value.Length == 0 ? null : value;
    }

    private static async ValueTask<string> ReadQuietlyAsync(Task<string> read)
    {
        try
        {
            return await read.ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            return string.Empty;
        }
    }

    private static string? DescribeOutput(int exitCode, string stdout, string stderr)
    {
        var text = (stdout + "\n" + stderr).Trim();
        if (text.Length == 0)
        {
            return "exit " + exitCode;
        }

        if (text.Length > MaximumDetailLength)
        {
            text = text[..MaximumDetailLength] + "...";
        }

        return "exit " + exitCode + ": " + text;
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // The process may have exited between the timeout and the kill.
        }
    }
}
