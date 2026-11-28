using System.Runtime.InteropServices;
using System.Text;

namespace DeviceControl.Service.Windows.Actions.Network;

/// <summary>
/// Raw SetupAPI and CfgMgr32 bindings for physical network adapter enumeration and readback.
/// </summary>
/// <remarks>
/// <para>
/// Physical adapters are identified via <c>GUID_DEVCLASS_NET</c> plus the driver registry key
/// (<c>Characteristics &amp; 0x4</c> for <c>NCF_PHYSICAL</c>, <c>*IfType</c> 71/6 for WiFi/Ethernet,
/// and <c>NetCfgInstanceId</c>). Node enable/disable status is read back directly from CfgMgr32
/// without spawning <c>pnputil</c> or PowerShell.
/// </para>
/// </remarks>
internal static class NetworkNativeMethods
{
    /// <summary><c>GUID_DEVCLASS_NET</c> (<c>{4d36e972-e325-11ce-bfc1-08002be10318}</c>).</summary>
    internal static readonly Guid GuidDevClassNet = new("4d36e972-e325-11ce-bfc1-08002be10318");

    /// <summary><c>DIGCF_PRESENT</c>: only nodes that are currently attached.</summary>
    internal const uint DigcfPresent = 0x00000002;

    /// <summary><c>SPDRP_DEVICEDESC</c>.</summary>
    internal const uint SpdrpDeviceDesc = 0x00000000;

    /// <summary><c>SPDRP_FRIENDLYNAME</c>.</summary>
    internal const uint SpdrpFriendlyName = 0x0000000C;

    /// <summary><c>DICS_FLAG_GLOBAL</c> scope for <c>SetupDiOpenDevRegKey</c>.</summary>
    internal const uint DicsFlagGlobal = 0x00000001;

    /// <summary><c>DIREG_DRV</c> software/driver registry key for <c>SetupDiOpenDevRegKey</c>.</summary>
    internal const uint DiregDrv = 0x00000002;

    /// <summary><c>KEY_READ</c> registry access mask.</summary>
    internal const uint KeyRead = 0x00020019;

    /// <summary><c>NCF_PHYSICAL</c> bit in the driver <c>Characteristics</c> value.</summary>
    internal const int NcfPhysical = 0x00000004;

    /// <summary><c>IF_TYPE_ETHERNET_CSMACD</c> (<c>*IfType</c> = 6).</summary>
    internal const int IfTypeEthernet = 6;

    /// <summary><c>IF_TYPE_IEEE80211</c> (<c>*IfType</c> = 71).</summary>
    internal const int IfTypeWifi = 71;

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

    /// <summary><c>ERROR_INSUFFICIENT_BUFFER</c>, returned on SetupAPI size probes.</summary>
    internal const int ErrorInsufficientBuffer = 122;

    /// <summary><c>ERROR_NO_MORE_ITEMS</c>, returned by SetupAPI when enumeration ends.</summary>
    internal const int ErrorNoMoreItems = 259;

    /// <summary>The value returned by <c>SetupDiGetClassDevs</c> and <c>SetupDiOpenDevRegKey</c> on failure.</summary>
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

    [DllImport("setupapi.dll", EntryPoint = "SetupDiEnumDeviceInfo", SetLastError = true)]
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

    [DllImport("setupapi.dll", EntryPoint = "SetupDiOpenDevRegKey", SetLastError = true)]
    internal static extern IntPtr SetupDiOpenDevRegKey(
        IntPtr deviceInfoSet,
        ref SpDevinfoData deviceInfoData,
        uint scope,
        uint hwProfile,
        uint keyType,
        uint samDesired);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiDestroyDeviceInfoList", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode)]
    internal static extern int CmLocateDevNode(
        out uint deviceInstance,
        string deviceId,
        uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_Status")]
    internal static extern int CmGetDevNodeStatus(
        out uint status,
        out uint problemNumber,
        uint deviceInstance,
        uint flags);
}
