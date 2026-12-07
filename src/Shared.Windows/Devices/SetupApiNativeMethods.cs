using System.Runtime.InteropServices;
using System.Text;

namespace DeviceControl.Windows.Devices;

internal static class SetupApiNativeMethods
{
    internal static readonly Guid GuidDevClassCamera = new("ca3e7ab9-b4c3-4ae6-8251-579ef933890f");
    internal static readonly Guid GuidDevClassImage = new("6bdd1fc6-810f-11d0-bec7-08002be2092f");
    internal static readonly Guid GuidDevClassMedia = new("4d36e96c-e325-11ce-bfc1-08002be10318");
    internal static readonly Guid GuidDevClassNet = new("4d36e972-e325-11ce-bfc1-08002be10318");

    internal const uint DigcfPresent = 0x00000002;
    internal const uint SpdrpDeviceDesc = 0x00000000;
    internal const uint SpdrpService = 0x00000004;
    internal const uint SpdrpFriendlyName = 0x0000000C;

    internal const uint DicsFlagGlobal = 0x00000001;
    internal const uint DiregDrv = 0x00000002;
    internal const uint KeyRead = 0x00020019;
    internal const int NcfPhysical = 0x00000004;
    internal const int IfTypeEthernet = 6;
    internal const int IfTypeWifi = 71;

    internal const int CrSuccess = 0;
    internal const uint CmLocateDevnodeNormal = 0;
    internal const uint DnStarted = 0x00000008;
    internal const uint DnHasProblem = 0x00000400;
    internal const uint CmProbDisabled = 22;
    internal const uint CmProbHardwareDisabled = 29;

    internal const int ErrorInsufficientBuffer = 122;
    internal const int ErrorNoMoreItems = 259;

    internal const int DefaultMaximumInstanceIdLength = 512;

    internal static readonly IntPtr InvalidHandleValue = new(-1);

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

    [DllImport("setupapi.dll", EntryPoint = "SetupDiOpenDevRegKey", SetLastError = true)]
    internal static extern IntPtr SetupDiOpenDevRegKey(
        SafeDeviceInfoSetHandle deviceInfoSet,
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

    internal static string? ReadInstanceId(
        SafeDeviceInfoSetHandle set,
        ref SpDevinfoData info,
        int maxLength = DefaultMaximumInstanceIdLength)
    {
        var buffer = new StringBuilder(maxLength);
        if (!SetupDiGetDeviceInstanceId(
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

    internal static string? ReadStringProperty(
        SafeDeviceInfoSetHandle set,
        ref SpDevinfoData info,
        uint property)
    {
        var probed = SetupDiGetDeviceRegistryProperty(
            set,
            ref info,
            property,
            out _,
            null,
            0,
            out var requiredSize);

        if ((!probed && Marshal.GetLastWin32Error() != ErrorInsufficientBuffer)
            || requiredSize == 0)
        {
            return null;
        }

        var buffer = new byte[requiredSize];
        if (!SetupDiGetDeviceRegistryProperty(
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
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
