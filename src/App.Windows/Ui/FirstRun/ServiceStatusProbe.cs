using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DeviceControl.App.Windows.Ui.FirstRun;

public enum ServiceInstallState
{
    Unknown = 0,

    NotInstalled = 1,

    Stopped = 2,

    StartPending = 3,

    StopPending = 4,

    Running = 5,

    Paused = 6,

    AccessDenied = 7,

    Error = 8,
}

public sealed record ServiceStatusSnapshot
{
    public ServiceInstallState State { get; init; } = ServiceInstallState.Unknown;

    public bool CanControl { get; init; }

    public bool ScriptsStaged { get; init; }

    public string TrustedScriptsDirectory { get; init; } = string.Empty;

    public string Detail { get; init; } = string.Empty;
}

public interface IServiceStatusProbe
{
    ServiceStatusSnapshot Probe();
}

public sealed partial class WindowsServiceStatusProbe : IServiceStatusProbe
{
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

    private static partial class NativeMethods
    {
        [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
        public static partial IntPtr OpenSCManagerW(
            string? lpMachineName,
            string? lpDatabaseName,
            uint dwDesiredAccess);

        [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
        public static partial IntPtr OpenServiceW(
            IntPtr hSCManager,
            string lpServiceName,
            uint dwDesiredAccess);

        [LibraryImport("advapi32.dll", EntryPoint = "QueryServiceStatusEx", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool QueryServiceStatusEx(
            IntPtr hService,
            int infoLevel,
            ref ServiceStatusProcess lpBuffer,
            uint cbBufSize,
            out uint pcbBytesNeeded);

        [LibraryImport("advapi32.dll", EntryPoint = "CloseServiceHandle", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool CloseServiceHandle(IntPtr hSCObject);
    }
}
