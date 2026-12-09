using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using DeviceControl.Core.Ipc;
using Microsoft.Win32.SafeHandles;

namespace DeviceControl.Service.Windows.Ipc;

public static class PipeCallerResolver
{
    public const string InteractiveSid = "S-1-5-4";

    public static IpcCallerIdentity Resolve(SafePipeHandle pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);

        if (!IpcNativeMethods.GetNamedPipeClientProcessId(pipe, out var processId))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not read the pipe client process id.");
        }

        return Resolve(processId);
    }

    public static IpcCallerIdentity Resolve(uint processId)
    {
        if (processId == 0)
        {
            throw new ArgumentException("A pipe client process id cannot be zero.", nameof(processId));
        }

        var process = IpcNativeMethods.OpenProcess(
            IpcNativeMethods.ProcessQueryLimitedInformation,
            inheritHandle: false,
            processId);
        if (process == IntPtr.Zero)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not open pipe client process " + processId + ".");
        }

        try
        {
            if (!IpcNativeMethods.OpenProcessToken(
                    process,
                    IpcNativeMethods.TokenQuery | IpcNativeMethods.TokenDuplicate,
                    out var token))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "Could not open the token of pipe client process " + processId + ".");
            }

            try
            {
                return new IpcCallerIdentity
                {
                    ProcessId = processId,
                    Principal = ReadUserSid(token),
                    PrincipalLabel = "sid",
                    IsInteractive = IsMemberOf(token, InteractiveSid),
                    SessionId = IpcNativeMethods.ProcessIdToSessionId(processId, out var sessionId)
                        ? sessionId
                        : null,
                };
            }
            finally
            {
                _ = IpcNativeMethods.CloseHandle(token);
            }
        }
        finally
        {
            _ = IpcNativeMethods.CloseHandle(process);
        }
    }

    private static string ReadUserSid(IntPtr token)
    {
        // The first call is expected to fail with ERROR_INSUFFICIENT_BUFFER; only its size
        // output is used.
        _ = IpcNativeMethods.GetTokenInformation(
            token,
            IpcNativeMethods.TokenUserInformation,
            IntPtr.Zero,
            0,
            out var size);

        if (size == 0)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not size the token user information.");
        }

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (!IpcNativeMethods.GetTokenInformation(
                    token,
                    IpcNativeMethods.TokenUserInformation,
                    buffer,
                    size,
                    out _))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "Could not read the token user information.");
            }

            var user = Marshal.PtrToStructure<IpcNativeMethods.TokenUser>(buffer);
            if (!IpcNativeMethods.ConvertSidToStringSid(user.Sid, out var stringSid))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not format the caller SID.");
            }

            try
            {
                return Marshal.PtrToStringUni(stringSid)
                    ?? throw new InvalidOperationException("The caller SID formatted to null.");
            }
            finally
            {
                _ = IpcNativeMethods.LocalFree(stringSid);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool IsMemberOf(IntPtr token, string sid)
    {
        // CheckTokenMembership takes an impersonation token, not a process's primary token.
        if (!IpcNativeMethods.DuplicateTokenEx(
                token,
                IpcNativeMethods.TokenQuery,
                IntPtr.Zero,
                IpcNativeMethods.SecurityImpersonation,
                IpcNativeMethods.TokenImpersonation,
                out var impersonation))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not derive an impersonation token for the membership check.");
        }

        try
        {
            if (!IpcNativeMethods.ConvertStringSidToSid(sid, out var sidPointer))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not parse SID " + sid + ".");
            }

            try
            {
                if (!IpcNativeMethods.CheckTokenMembership(impersonation, sidPointer, out var isMember))
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "Could not check token membership for " + sid + ".");
                }

                return isMember;
            }
            finally
            {
                _ = IpcNativeMethods.LocalFree(sidPointer);
            }
        }
        finally
        {
            _ = IpcNativeMethods.CloseHandle(impersonation);
        }
    }
}
