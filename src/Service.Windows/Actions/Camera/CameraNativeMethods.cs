using System.Runtime.InteropServices;
using System.Text;

namespace DeviceControl.Service.Windows.Actions.Camera;

/// <summary>
/// Raw SetupAPI and CfgMgr32 bindings for camera device enumeration and readback.
/// </summary>
/// <remarks>
/// <para>
/// <b>SetupAPI for enumeration, CfgMgr32 for state.</b> Device instance ids and class membership
/// are language-neutral here, unlike <c>pnputil</c> output, whose labels are localised. The
/// state read is two cheap calls with numeric results, so a readback after a change does not
/// spawn a second process.
/// </para>
/// <para>
/// <b>pnputil still performs the change.</b> M0-10 proved <c>pnputil /disable-device</c> works
/// as SYSTEM (31 ms disable / 37 ms enable on the spike device). SetupAPI's
/// <c>SetupDiSetClassInstallParams</c> path was not proven on this host, so the shipping
/// mechanism stays the proven one.
/// </para>
/// </remarks>
internal static class CameraNativeMethods
{
    /// <summary><c>DIGCF_PRESENT</c>: only nodes that are currently attached.</summary>
    internal const uint DigcfPresent = 0x00000002;

    /// <summary><c>SPDRP_DEVICEDESC</c>.</summary>
    internal const uint SpdrpDeviceDesc = 0x00000000;

    /// <summary><c>SPDRP_SERVICE</c>.</summary>
    internal const uint SpdrpService = 0x00000004;

    /// <summary><c>CR_SUCCESS</c>.</summary>
    internal const int CrSuccess = 0;

    /// <summary><c>CM_LOCATE_DEVNODE_NORMAL</c>.</summary>
    internal const uint CmLocateDevnodeNormal = 0;

    /// <summary><c>DN_STARTED</c>.</summary>
    internal const uint DnStarted = 0x00000008;

    /// <summary><c>DN_HAS_PROBLEM</c>.</summary>
    internal const uint DnHasProblem = 0x00000400;

    /// <summary><c>CM_PROB_DISABLED</c>; the problem code a disabled node reports.</summary>
    internal const uint CmProbDisabled = 22;

    /// <summary><c>ERROR_NO_MORE_ITEMS</c>, returned by SetupAPI when enumeration ends.</summary>
    internal const int ErrorNoMoreItems = 259;

    /// <summary>The value <c>SetupDiGetClassDevs</c> returns on failure.</summary>
    internal static readonly IntPtr InvalidHandleValue = new(-1);

    /// <summary><c>SP_DEVINFO_DATA</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SpDevinfoData
    {
        public uint Size;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport(
        "setupapi.dll",
        EntryPoint = "SetupDiGetClassDevsW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    internal static extern IntPtr SetupDiGetClassDevs(
        ref Guid classGuid,
        IntPtr enumerator,
        IntPtr parent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetupDiEnumDeviceInfo(
        IntPtr deviceInfoSet,
        uint memberIndex,
        ref SpDevinfoData deviceInfoData);

    [DllImport(
        "setupapi.dll",
        EntryPoint = "SetupDiGetDeviceInstanceIdW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetupDiGetDeviceInstanceId(
        IntPtr deviceInfoSet,
        ref SpDevinfoData deviceInfoData,
        StringBuilder deviceInstanceId,
        int deviceInstanceIdSize,
        out int requiredSize);

    [DllImport(
        "setupapi.dll",
        EntryPoint = "SetupDiGetDeviceRegistryPropertyW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetupDiGetDeviceRegistryProperty(
        IntPtr deviceInfoSet,
        ref SpDevinfoData deviceInfoData,
        uint property,
        out uint propertyRegDataType,
        byte[]? propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode)]
    internal static extern int CmLocateDevNode(
        out uint deviceInstance,
        string deviceId,
        uint flags);

    /// <remarks>
    /// CfgMgr32 exports keep the underscore spelling (<c>CM_Get_DevNode_Status</c>); the managed
    /// name is free to differ. A wrong entry point only fails at the first call, so
    /// <c>CameraNativeBindingTests</c> resolves every declaration against the DLLs at test time.
    /// </remarks>
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_Status")]
    internal static extern int CmGetDevNodeStatus(
        out uint status,
        out uint problemNumber,
        uint deviceInstance,
        uint flags);
}
