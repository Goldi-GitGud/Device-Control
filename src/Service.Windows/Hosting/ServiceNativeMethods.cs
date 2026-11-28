using System.Runtime.InteropServices;

namespace DeviceControl.Service.Windows.Hosting;

/// <summary>
/// Raw Win32 service-control bindings. No <c>System.ServiceProcess</c> types and no
/// packages are used; the service lifecycle is driven directly by
/// <c>StartServiceCtrlDispatcherW</c>, <c>RegisterServiceCtrlHandlerExW</c>, and
/// <c>SetServiceStatus</c>.
/// </summary>
internal static class ServiceNativeMethods
{
    internal const uint ServiceWin32OwnProcess = 0x00000010;

    internal const uint ServiceAcceptStop = 0x00000001;
    internal const uint ServiceAcceptShutdown = 0x00000004;
    internal const uint ServiceAcceptParamChange = 0x00000008;

    internal const uint ServiceControlStop = 0x00000001;
    internal const uint ServiceControlInterrogate = 0x00000004;
    internal const uint ServiceControlShutdown = 0x00000005;
    internal const uint ServiceControlParamChange = 0x00000006;

    internal const uint ServiceStopped = 0x00000001;
    internal const uint ServiceStartPending = 0x00000002;
    internal const uint ServiceStopPending = 0x00000003;
    internal const uint ServiceRunning = 0x00000004;

    internal const int ErrorFailedServiceControllerConnect = 1063;
    internal const uint ErrorServiceSpecificError = 1066;
    internal const uint ErrorCallNotImplemented = 120;
    internal const uint NoError = 0;

    /// <summary>Service status structure passed to <c>SetServiceStatus</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    /// <summary>One row of the table passed to <c>StartServiceCtrlDispatcherW</c>.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ServiceTableEntry
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? ServiceName;

        public IntPtr ServiceProc;
    }

    /// <summary>Managed form of the service main function registered in the dispatch table.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate void ServiceMainFunction(uint argumentCount, IntPtr arguments);

    /// <summary>Managed form of the extended control handler.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate uint ServiceControlHandlerEx(
        uint control,
        uint eventType,
        IntPtr eventData,
        IntPtr context);

    [DllImport("advapi32.dll", EntryPoint = "StartServiceCtrlDispatcherW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool StartServiceCtrlDispatcher([In] ServiceTableEntry[] serviceTable);

    [DllImport("advapi32.dll", EntryPoint = "RegisterServiceCtrlHandlerExW", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern IntPtr RegisterServiceCtrlHandlerEx(
        string serviceName,
        ServiceControlHandlerEx handler,
        IntPtr context);

    [DllImport("advapi32.dll", EntryPoint = "SetServiceStatus", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetServiceStatus(IntPtr statusHandle, ref ServiceStatus status);
}
