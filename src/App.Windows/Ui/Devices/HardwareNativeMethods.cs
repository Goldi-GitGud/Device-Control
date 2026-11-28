using System.Runtime.InteropServices;
using System.Text;

namespace DeviceControl.App.Windows.Ui.Devices;

/// <summary>
/// Read-only Win32 SetupAPI and CfgMgr32 bindings used by
/// <see cref="WindowsHardwareInventoryProbe"/>.
/// </summary>
internal static class HardwareNativeMethods
{
    internal static readonly Guid GuidDevClassCamera = new("ca3e7ab9-b4c3-4ae6-8251-579ef933890f");
    internal static readonly Guid GuidDevClassImage = new("6bdd1fc6-810f-11d0-bec7-08002be2092f");

    internal const uint DigcfPresent = 0x00000002;
    internal const uint SpdrpDeviceDesc = 0x00000000;
    internal const uint SpdrpService = 0x00000004;
    internal const uint SpdrpFriendlyName = 0x0000000C;

    internal const int CrSuccess = 0;
    internal const uint DnStarted = 0x00000008;
    internal const uint DnHasProblem = 0x00000400;
    internal const uint CmProbDisabled = 22;
    internal const uint CmProbHardwareDisabled = 29;

    internal const int ErrorInsufficientBuffer = 122;
    internal const int ErrorNoMoreItems = 259;

    [StructLayout(LayoutKind.Sequential)]
    internal struct SpDevinfoData
    {
        public uint Size;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    internal sealed class SafeDeviceInfoSetHandle : SafeHandle
    {
        private static readonly IntPtr InvalidSentinel = new(-1);

        public SafeDeviceInfoSetHandle()
            : base(InvalidSentinel, ownsHandle: true)
        {
        }

        public override bool IsInvalid => handle == IntPtr.Zero || handle == InvalidSentinel;

        protected override bool ReleaseHandle() => SetupDiDestroyDeviceInfoList(handle);
    }

    [DllImport(
        "setupapi.dll",
        EntryPoint = "SetupDiGetClassDevsW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    internal static extern SafeDeviceInfoSetHandle SetupDiGetClassDevs(
        ref Guid classGuid,
        IntPtr enumerator,
        IntPtr parent,
        uint flags);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiEnumDeviceInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetupDiEnumDeviceInfo(
        SafeDeviceInfoSetHandle deviceInfoSet,
        uint memberIndex,
        ref SpDevinfoData deviceInfoData);

    [DllImport(
        "setupapi.dll",
        EntryPoint = "SetupDiGetDeviceInstanceIdW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetupDiGetDeviceInstanceId(
        SafeDeviceInfoSetHandle deviceInfoSet,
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
        SafeDeviceInfoSetHandle deviceInfoSet,
        ref SpDevinfoData deviceInfoData,
        uint property,
        out uint propertyRegDataType,
        byte[]? propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiDestroyDeviceInfoList", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_Status")]
    internal static extern int CmGetDevNodeStatus(
        out uint status,
        out uint problemNumber,
        uint deviceInstance,
        uint flags);
}
