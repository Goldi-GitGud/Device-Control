using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace DeviceControl.App.Windows.Ipc;

internal static partial class IpcClientNativeMethods
{
    private const uint SeKernelObject = 6;
    private const uint OwnerSecurityInformation = 1;

    [LibraryImport("advapi32.dll", SetLastError = false)]
    internal static partial uint GetSecurityInfo(
        SafeHandle handle,
        uint objectType,
        uint securityInfo,
        out IntPtr sidOwner,
        out IntPtr sidGroup,
        out IntPtr dacl,
        out IntPtr sacl,
        out IntPtr securityDescriptor);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial IntPtr LocalFree(IntPtr handle);

    internal static SecurityIdentifier? ReadPipeOwnerSid(SafePipeHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        var error = GetSecurityInfo(
            handle,
            SeKernelObject,
            OwnerSecurityInformation,
            out var sidOwner,
            out _,
            out _,
            out _,
            out var securityDescriptor);

        if (error != 0)
        {
            throw new Win32Exception((int)error, "Could not query the IPC pipe owner.");
        }

        try
        {
            return sidOwner == IntPtr.Zero ? null : new SecurityIdentifier(sidOwner);
        }
        finally
        {
            if (securityDescriptor != IntPtr.Zero)
            {
                _ = LocalFree(securityDescriptor);
            }
        }
    }

    internal static bool IsPrivilegedServerSid(SecurityIdentifier? sid) =>
        sid is not null
        && (sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
            || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
}
