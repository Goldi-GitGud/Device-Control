using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DeviceControl.App.Windows.Ui.FirstRun;

/// <summary>
/// Observed installation and runtime state of the Device Control Windows service.
/// </summary>
public enum ServiceInstallState
{
    /// <summary>Service state could not be determined.</summary>
    Unknown = 0,

    /// <summary>Service registration is not present in the Service Control Manager.</summary>
    NotInstalled = 1,

    /// <summary>Service is installed and stopped.</summary>
    Stopped = 2,

    /// <summary>Service is starting.</summary>
    StartPending = 3,

    /// <summary>Service is stopping.</summary>
    StopPending = 4,

    /// <summary>Service is running.</summary>
    Running = 5,

    /// <summary>Service is paused.</summary>
    Paused = 6,

    /// <summary>The current user does not have permission to query the Service Control Manager.</summary>
    AccessDenied = 7,

    /// <summary>Querying the Service Control Manager failed with an unexpected Win32 error.</summary>
    Error = 8,
}

/// <summary>
/// Snapshot describing the Windows service state and whether admin-owned installer scripts are staged.
/// </summary>
public sealed record ServiceStatusSnapshot
{
    /// <summary>Current Windows service state.</summary>
    public ServiceInstallState State { get; init; } = ServiceInstallState.Unknown;

    /// <summary>True when the service registration exists and was queried cleanly.</summary>
    public bool CanControl { get; init; }

    /// <summary>True when all required installer scripts exist in <see cref="TrustedScriptsDirectory"/>.</summary>
    public bool ScriptsStaged { get; init; }

    /// <summary>Trusted Program Files directory expected to hold admin-owned install/uninstall scripts.</summary>
    public string TrustedScriptsDirectory { get; init; } = string.Empty;

    /// <summary>Human-readable summary of the probed service and staging state.</summary>
    public string Detail { get; init; } = string.Empty;
}

/// <summary>
/// Probes the Device Control Windows service status and staged installer script availability.
/// </summary>
public interface IServiceStatusProbe
{
    /// <summary>Returns the current service and staged-script status snapshot.</summary>
    ServiceStatusSnapshot Probe();
}

/// <summary>
/// Read-only Win32 Service Control Manager probe using <c>advapi32.dll</c>.
/// </summary>
public sealed class WindowsServiceStatusProbe : IServiceStatusProbe
{
    /// <summary>Default Windows service name registered by the installer.</summary>
    public const string DefaultServiceName = "DeviceControlService";

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const int ScStatusProcessInfo = 0;

    private const int ErrorAccessDenied = 5;
    private const int ErrorServiceDoesNotExist = 1060;

    private const uint ServiceStopped = 1;
    private const uint ServiceStartPending = 2;
    private const uint ServiceStopPending = 3;
    private const uint ServiceRunning = 4;
    private const uint ServiceContinuePending = 5;
    private const uint ServicePausePending = 6;
    private const uint ServicePaused = 7;

    private static readonly string[] RequiredStagedScripts =
    [
        "install-service.ps1",
        "uninstall-service.ps1",
        "service-install-common.ps1",
    ];

    private readonly string serviceName;
    private readonly string trustedScriptsDirectory;

    /// <summary>
    /// Initializes a probe for <paramref name="serviceName"/> and <paramref name="trustedScriptsDirectory"/>.
    /// </summary>
    public WindowsServiceStatusProbe(
        string? serviceName = null,
        string? trustedScriptsDirectory = null)
    {
        this.serviceName = string.IsNullOrWhiteSpace(serviceName)
            ? DefaultServiceName
            : serviceName.Trim();
        this.trustedScriptsDirectory = string.IsNullOrWhiteSpace(trustedScriptsDirectory)
            ? ServiceScriptValidator.DefaultTrustedScriptsDirectory
            : Path.GetFullPath(trustedScriptsDirectory);
    }

    /// <inheritdoc />
    public ServiceStatusSnapshot Probe()
    {
        var scriptsStaged = AreScriptsStaged(trustedScriptsDirectory);
        var (state, detail) = QueryServiceState();

        var canControl = state is ServiceInstallState.Running
            or ServiceInstallState.Stopped
            or ServiceInstallState.StartPending
            or ServiceInstallState.StopPending
            or ServiceInstallState.Paused;

        if (!scriptsStaged && canControl)
        {
            detail = $"{detail} Staged management scripts were not found in '{trustedScriptsDirectory}'.";
        }

        return new ServiceStatusSnapshot
        {
            State = state,
            CanControl = canControl,
            ScriptsStaged = scriptsStaged,
            TrustedScriptsDirectory = trustedScriptsDirectory,
            Detail = detail,
        };
    }

    private (ServiceInstallState State, string Detail) QueryServiceState()
    {
        var scmHandle = NativeMethods.OpenSCManagerW(null, null, ScManagerConnect);
        if (scmHandle == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            return MapWin32Failure("Service Control Manager", error);
        }

        try
        {
            var serviceHandle = NativeMethods.OpenServiceW(scmHandle, serviceName, ServiceQueryStatus);
            if (serviceHandle == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                if (error == ErrorServiceDoesNotExist)
                {
                    return (
                        ServiceInstallState.NotInstalled,
                        $"Windows service '{serviceName}' is not installed.");
                }

                return MapWin32Failure($"service '{serviceName}'", error);
            }

            try
            {
                var status = default(ServiceStatusProcess);
                var size = (uint)Marshal.SizeOf<ServiceStatusProcess>();
                if (!NativeMethods.QueryServiceStatusEx(
                    serviceHandle,
                    ScStatusProcessInfo,
                    ref status,
                    size,
                    out _))
                {
                    var error = Marshal.GetLastWin32Error();
                    return MapWin32Failure($"status of '{serviceName}'", error);
                }

                return MapCurrentState(status);
            }
            finally
            {
                NativeMethods.CloseServiceHandle(serviceHandle);
            }
        }
        finally
        {
            NativeMethods.CloseServiceHandle(scmHandle);
        }
    }

    private (ServiceInstallState State, string Detail) MapCurrentState(ServiceStatusProcess status)
    {
        var pidSuffix = status.dwProcessId > 0 ? $" (PID {status.dwProcessId})" : string.Empty;
        return status.dwCurrentState switch
        {
            ServiceRunning => (ServiceInstallState.Running, $"Service '{serviceName}' is running{pidSuffix}."),
            ServiceStopped => (ServiceInstallState.Stopped, $"Service '{serviceName}' is installed and stopped."),
            ServiceStartPending or ServiceContinuePending => (
                ServiceInstallState.StartPending,
                $"Service '{serviceName}' is starting."),
            ServiceStopPending or ServicePausePending => (
                ServiceInstallState.StopPending,
                $"Service '{serviceName}' is stopping."),
            ServicePaused => (ServiceInstallState.Paused, $"Service '{serviceName}' is paused."),
            _ => (
                ServiceInstallState.Unknown,
                $"Service '{serviceName}' reported state code {status.dwCurrentState}."),
        };
    }

    private static (ServiceInstallState State, string Detail) MapWin32Failure(string target, int errorCode)
    {
        var message = new Win32Exception(errorCode).Message;
        if (errorCode == ErrorAccessDenied)
        {
            return (
                ServiceInstallState.AccessDenied,
                $"Access denied while querying {target}: {message}");
        }

        return (
            ServiceInstallState.Error,
            $"Failed to query {target} (Win32 error {errorCode}): {message}");
    }

    private static bool AreScriptsStaged(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        foreach (var fileName in RequiredStagedScripts)
        {
            if (!File.Exists(Path.Combine(directory, fileName)))
            {
                return false;
            }
        }

        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }

    private static class NativeMethods
    {
        [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr OpenSCManagerW(
            string? lpMachineName,
            string? lpDatabaseName,
            uint dwDesiredAccess);

        [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr OpenServiceW(
            IntPtr hSCManager,
            string lpServiceName,
            uint dwDesiredAccess);

        [DllImport("advapi32.dll", EntryPoint = "QueryServiceStatusEx", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool QueryServiceStatusEx(
            IntPtr hService,
            int infoLevel,
            ref ServiceStatusProcess lpBuffer,
            uint cbBufSize,
            out uint pcbBytesNeeded);

        [DllImport("advapi32.dll", EntryPoint = "CloseServiceHandle", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseServiceHandle(IntPtr hSCObject);
    }
}
