using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace DeviceControl.App.Windows.Ipc;

/// <summary>
/// Win32 security queries used by <see cref="IpcClient"/> to verify the connected pipe server
/// is owned by a privileged system account before sending any request.
/// </summary>
internal static class IpcClientNativeMethods
{
    private const uint SeKernelObject = 6;
    private const uint OwnerSecurityInformation = 1;

    [DllImport("advapi32.dll", SetLastError = false)]
    internal static extern uint GetSecurityInfo(
        SafeHandle handle,
        uint objectType,
        uint securityInfo,
        out IntPtr sidOwner,
        out IntPtr sidGroup,
        out IntPtr dacl,
        out IntPtr sacl,
        out IntPtr securityDescriptor);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern IntPtr LocalFree(IntPtr handle);

    /// <summary>Reads the owner SID of a connected named-pipe handle.</summary>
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

    /// <summary>
    /// True only when <paramref name="sid"/> is <c>NT AUTHORITY\SYSTEM</c> or
    /// <c>BUILTIN\Administrators</c> (the default owner when LocalSystem creates a kernel object).
    /// </summary>
    internal static bool IsPrivilegedServerSid(SecurityIdentifier? sid) =>
        sid is not null
        && (sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
            || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
}
