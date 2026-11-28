using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DeviceControl.Core.Audio;

/// <summary>
/// The minimum Core Audio surface needed to enumerate active capture endpoints and mute them.
/// </summary>
/// <remarks>
/// <para>
/// <b>Hand-written, no packages.</b> Only the vtable entries this build calls are declared, in
/// their real order. Every method preserves the HRESULT so a failure is reported with the
/// operation that failed instead of surfacing as an opaque <see cref="COMException"/>.
/// </para>
/// <para>
/// <b>Endpoint mute, not device disable.</b> <c>IAudioEndpointVolume</c> is the L1 mechanism
/// chosen for the mic (PLAN §6). Muting an endpoint is a property of the endpoint, so an
/// already-open stream and a stream opened afterwards are both silenced.
/// </para>
/// <para>
/// The enumerator is free-threaded, so creating and releasing it on the dispatcher thread is
/// valid even though the tray's UI thread is STA.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal static class CoreAudioInterop
{
    /// <summary><c>eCapture</c> from <c>EDataFlow</c>.</summary>
    internal const int DataFlowCapture = 1;

    /// <summary><c>DEVICE_STATE_ACTIVE</c>.</summary>
    internal const int DeviceStateActive = 0x00000001;

    /// <summary><c>CLSCTX_ALL</c>.</summary>
    internal const uint ClassContextAll = 0x17;

    /// <summary><c>STGM_READ</c> for opening read-only device property stores.</summary>
    internal const int StgmRead = 0;

    /// <summary><c>VT_LPWSTR</c> variant tag for Unicode string properties.</summary>
    internal const ushort VtLpwstr = 31;

    internal static readonly PropertyKey PkeyDeviceFriendlyName = new(
        new Guid(0xA45C254E, 0xDF1C, 0x4EFD, 0x80, 0x20, 0x67, 0xD1, 0x46, 0xA8, 0x50, 0xE0),
        14);

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;

        public PropertyKey(Guid formatId, uint propertyId)
        {
            FormatId = formatId;
            PropertyId = propertyId;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant
    {
        public ushort Vt;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public IntPtr Value;
        public IntPtr Extra;
    }

    [DllImport("ole32.dll", EntryPoint = "PropVariantClear")]
    internal static extern int PropVariantClear(ref PropVariant pvar);

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out uint deviceCount);

        [PreserveSig]
        int Item(uint deviceIndex, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig]
        int Activate(
            ref Guid interfaceId,
            uint classContext,
            IntPtr activationParameters,
            [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);

        [PreserveSig]
        int OpenPropertyStore(int access, out IPropertyStore properties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);

        [PreserveSig]
        int GetState(out int state);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int GetAt(uint index, out PropertyKey key);

        [PreserveSig]
        int GetValue(ref PropertyKey key, out PropVariant value);
    }

    // The vtable order is the contract. Methods this build does not call are still declared so
    // SetMute and GetMute land on the right slots.
    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(IntPtr notify);

        [PreserveSig]
        int UnregisterControlChangeNotify(IntPtr notify);

        [PreserveSig]
        int GetChannelCount(out uint channelCount);

        [PreserveSig]
        int SetMasterVolumeLevel(float level, IntPtr eventContext);

        [PreserveSig]
        int SetMasterVolumeLevelScalar(float level, IntPtr eventContext);

        [PreserveSig]
        int GetMasterVolumeLevel(out float level);

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float level);

        [PreserveSig]
        int SetChannelVolumeLevel(uint channel, float level, IntPtr eventContext);

        [PreserveSig]
        int SetChannelVolumeLevelScalar(uint channel, float level, IntPtr eventContext);

        [PreserveSig]
        int GetChannelVolumeLevel(uint channel, out float level);

        [PreserveSig]
        int GetChannelVolumeLevelScalar(uint channel, out float level);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, IntPtr eventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);

        [PreserveSig]
        int GetVolumeStepInfo(out uint step, out uint stepCount);

        [PreserveSig]
        int VolumeStepUp(IntPtr eventContext);

        [PreserveSig]
        int VolumeStepDown(IntPtr eventContext);

        [PreserveSig]
        int QueryHardwareSupport(out uint hardwareSupportMask);

        [PreserveSig]
        int GetVolumeRange(out float minimum, out float maximum, out float increment);
    }

    /// <summary>
    /// Reads <c>PKEY_Device_FriendlyName</c> from <paramref name="device"/>'s read-only property
    /// store, returning <see langword="null"/> when unavailable or on any COM/runtime failure.
    /// </summary>
    internal static string? TryReadFriendlyName(IMMDevice device)
    {
        if (device is null)
        {
            return null;
        }

        IPropertyStore? store = null;
        var variant = default(PropVariant);

        try
        {
            if (device.OpenPropertyStore(StgmRead, out store) < 0 || store is null)
            {
                return null;
            }

            var key = PkeyDeviceFriendlyName;
            if (store.GetValue(ref key, out variant) < 0)
            {
                return null;
            }

            if (variant.Vt == VtLpwstr && variant.Value != IntPtr.Zero)
            {
                var friendlyName = Marshal.PtrToStringUni(variant.Value);
                return string.IsNullOrWhiteSpace(friendlyName) ? null : friendlyName.Trim();
            }

            return null;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            try
            {
                _ = PropVariantClear(ref variant);
            }
            catch (Exception)
            {
                // Best-effort cleanup of PropVariant; never break enumeration or muting.
            }

            Release(store);
        }
    }

    /// <summary>Throws a named <see cref="COMException"/> for a failed HRESULT.</summary>
    internal static void ThrowIfFailed(int hresult, string operation)
    {
        if (hresult < 0)
        {
            throw new COMException(
                operation + " failed (HRESULT 0x" + hresult.ToString("X8") + ").",
                hresult);
        }
    }

    /// <summary>Releases a COM object, tolerating an already-released reference.</summary>
    internal static void Release(object? comObject)
    {
        if (comObject is null)
        {
            return;
        }

        try
        {
            if (Marshal.IsComObject(comObject))
            {
                Marshal.ReleaseComObject(comObject);
            }
        }
        catch (Exception exception) when (exception is InvalidComObjectException or ArgumentException)
        {
            // A release races a runtime shutdown or the object was already released. There is
            // nothing left to release; never turn cleanup into an action failure.
        }
    }
}
