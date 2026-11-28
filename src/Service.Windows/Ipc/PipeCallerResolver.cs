using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeviceControl.Service.Windows.Ipc;

/// <summary>
/// Resolves the identity behind a connected pipe client: user SID, session, and whether the
/// token holds the <c>INTERACTIVE</c> logon SID.
/// </summary>
/// <remarks>
/// <para>
/// The path is PID → process token → SID. The token is opened with
/// <c>PROCESS_QUERY_LIMITED_INFORMATION</c>, which is enough to read the user and does not
/// need the caller to hold <c>SeDebugPrivilege</c>. The <c>INTERACTIVE</c> check runs against
/// an impersonation token derived from that primary token, because
/// <c>CheckTokenMembership</c> rejects a primary token outright.
/// </para>
/// <para>
/// <b>It fails closed.</b> A process that cannot be opened, or a token that cannot be read,
/// throws instead of returning a permissive default. A server that cannot identify its
/// caller must not serve it.
/// </para>
/// </remarks>
public static class PipeCallerResolver
{
    /// <summary>The <c>INTERACTIVE</c> logon SID. Present in tokens of locally logged-on users.</summary>
    public const string InteractiveSid = "S-1-5-4";

    /// <summary>Resolves the identity of the process on the other end of <paramref name="pipe"/>.</summary>
    /// <param name="pipe">A connected pipe handle.</param>
    /// <exception cref="Win32Exception">The client process could not be identified.</exception>
    public static PipeCallerIdentity Resolve(SafePipeHandle pipe)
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

    /// <summary>Resolves the identity of <paramref name="processId"/>.</summary>
    /// <param name="processId">A live process id.</param>
    /// <exception cref="ArgumentException"><paramref name="processId"/> is zero.</exception>
    /// <exception cref="Win32Exception">The process or its token could not be read.</exception>
    public static PipeCallerIdentity Resolve(uint processId)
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
                return new PipeCallerIdentity
                {
                    ProcessId = processId,
                    Sid = ReadUserSid(token),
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
