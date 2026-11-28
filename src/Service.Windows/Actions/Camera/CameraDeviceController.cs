using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DeviceControl.Core.Logging;

namespace DeviceControl.Service.Windows.Actions.Camera;

/// <summary>
/// The real camera device operations: SetupAPI enumeration, CfgMgr32 readback, and
/// <c>pnputil</c> for the change.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why two SetupAPI classes.</b> Modern webcams register under the Camera class; older ones
/// register under Image. Scanning only one of them would miss a working camera on some hosts.
/// Image is filtered to devices whose driver service is <c>usbvideo</c>, so a scanner that shares
/// the class is never disabled by a camera action.
/// </para>
/// <para>
/// <b>Bounded waits.</b> A device change is not instantaneous: the node may take a moment to
/// report its new problem code. <see cref="WaitForStateAsync"/> polls for a short window and
/// returns whatever it last read, so the caller can report an honest failure instead of claiming
/// success from an exit code.
/// </para>
/// </remarks>
public sealed class CameraDeviceController : ICameraDeviceController
{
    /// <summary>How long a change may take to become visible in the node status.</summary>
    internal static readonly TimeSpan VerificationWindow = TimeSpan.FromSeconds(4);

    /// <summary>How often the node status is re-read inside the verification window.</summary>
    internal static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>Budget for one <c>pnputil</c> invocation.</summary>
    internal static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(8);

    /// <summary>Pinned path to Windows' built-in <c>pnputil.exe</c> inside System32.</summary>
    internal static readonly string PnputilExecutablePath =
        Path.Combine(Environment.SystemDirectory, "pnputil.exe");

    /// <summary>How much command output is kept in a failure detail.</summary>
    private const int MaximumDetailLength = 500;

    private const int MaximumInstanceIdLength = 512;

    private const string UsbVideoService = "usbvideo";

    private static readonly Guid CameraClassGuid = new("ca3e7ab9-b4c3-4ae6-8251-579ef933890f");
    private static readonly Guid ImageClassGuid = new("6bdd1fc6-810f-11d0-bec7-08002be2092f");

    private readonly ILogger _logger;

    /// <summary>Creates the controller over the service log.</summary>
    public CameraDeviceController(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public IReadOnlyList<CameraDevice> Enumerate()
    {
        var devices = new List<CameraDevice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Camera is scanned unfiltered; Image only contributes usbvideo nodes.
        AddClass(devices, seen, CameraClassGuid, requireUsbVideo: false);
        AddClass(devices, seen, ImageClassGuid, requireUsbVideo: true);

        devices.Sort(static (left, right) =>
            string.Compare(left.InstanceId, right.InstanceId, StringComparison.OrdinalIgnoreCase));

        return devices;
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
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
                Started = false,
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

    /// <inheritdoc />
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

    /// <summary>
    /// Builds the <c>pnputil</c> argument list for one change. Internal so a test can pin the
    /// flags without disabling a real device.
    /// </summary>
    internal static IReadOnlyList<string> BuildArguments(string instanceId, bool enabled) =>
    [
        enabled ? "/enable-device" : "/disable-device",
        instanceId,
    ];

    private void AddClass(
        List<CameraDevice> devices,
        HashSet<string> seen,
        Guid classGuid,
        bool requireUsbVideo)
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

                if (requireUsbVideo
                    && !string.Equals(
                        ReadStringProperty(set, ref info, CameraNativeMethods.SpdrpService),
                        UsbVideoService,
                        StringComparison.OrdinalIgnoreCase))
                {
                    seen.Remove(instanceId);
                    continue;
                }

                devices.Add(new CameraDevice
                {
                    InstanceId = instanceId,
                    Description = ReadStringProperty(set, ref info, CameraNativeMethods.SpdrpDeviceDesc),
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
