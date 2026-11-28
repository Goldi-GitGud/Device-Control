using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeviceControl.Service.Windows.Ipc;

/// <summary>
/// Raw Win32 bindings used by the named-pipe server. No packages: the pipe is created with
/// <c>CreateNamedPipeW</c> so the DACL is attached at creation, not applied afterwards.
/// </summary>
/// <remarks>
/// The security attribute is attached through <c>SECURITY_ATTRIBUTES</c> rather than by
/// re-writing the DACL on a live pipe, because a listening pipe can be connected before
/// <c>ConnectNamedPipe</c> runs. Attaching at creation leaves no window in which an
/// unwanted caller could connect.
/// </remarks>
internal static class IpcNativeMethods
{
    /// <summary><c>PIPE_ACCESS_DUPLEX</c>.</summary>
    internal const uint PipeAccessDuplex = 0x00000003;

    /// <summary><c>FILE_FLAG_OVERLAPPED</c>; required for the async pipe stream.</summary>
    internal const uint FileFlagOverlapped = 0x40000000;

    /// <summary><c>FILE_FLAG_FIRST_PIPE_INSTANCE</c>; fails when the name is already taken.</summary>
    internal const uint FileFlagFirstPipeInstance = 0x00080000;

    /// <summary><c>PIPE_TYPE_BYTE</c>; byte stream, not message mode.</summary>
    internal const uint PipeTypeByte = 0x00000000;

    /// <summary><c>PIPE_READMODE_BYTE</c>.</summary>
    internal const uint PipeReadModeByte = 0x00000000;

    /// <summary><c>PIPE_WAIT</c>; blocking (asynchronous, in practice) I/O.</summary>
    internal const uint PipeWait = 0x00000000;

    /// <summary><c>PIPE_REJECT_REMOTE_CLIENTS</c>; the pipe is local to this machine.</summary>
    internal const uint PipeRejectRemoteClients = 0x00000008;

    /// <summary><c>PROCESS_QUERY_LIMITED_INFORMATION</c>; enough to read a token.</summary>
    internal const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary><c>TOKEN_QUERY</c>.</summary>
    internal const uint TokenQuery = 0x0008;

    /// <summary><c>TOKEN_DUPLICATE</c>; required to derive an impersonation token.</summary>
    internal const uint TokenDuplicate = 0x0002;

    /// <summary><c>SecurityImpersonation</c>.</summary>
    internal const int SecurityImpersonation = 2;

    /// <summary><c>TokenImpersonation</c>.</summary>
    internal const int TokenImpersonation = 2;

    /// <summary><c>TokenUser</c> information class.</summary>
    internal const int TokenUserInformation = 1;

    /// <summary><c>SDDL_REVISION_1</c>.</summary>
    internal const uint SddlRevision1 = 1;

    /// <summary>The value <c>CreateNamedPipeW</c> returns on failure.</summary>
    internal static readonly IntPtr InvalidHandleValue = new(-1);

    /// <summary><c>SECURITY_ATTRIBUTES</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SecurityAttributes
    {
        public uint Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }

    /// <summary><c>TOKEN_USER</c>: a single <c>SID_AND_ATTRIBUTES</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct TokenUser
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern IntPtr CreateNamedPipe(
        string name,
        uint openMode,
        uint pipeMode,
        uint maxInstances,
        uint outBufferSize,
        uint inBufferSize,
        uint defaultTimeout,
        ref SecurityAttributes securityAttributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern IntPtr OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern IntPtr LocalFree(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    /// <summary>
    /// Derives an impersonation token from a primary token.
    /// </summary>
    /// <remarks>
    /// <c>CheckTokenMembership</c> accepts an impersonation token only: a primary process
    /// token is rejected with <c>ERROR_NO_IMPERSONATION_TOKEN</c> (1309) even when it was
    /// opened with <c>TOKEN_QUERY | TOKEN_DUPLICATE</c>. This wrapper is what makes the
    /// membership check usable on a process token.
    /// </remarks>
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DuplicateTokenEx(
        IntPtr existingToken,
        uint desiredAccess,
        IntPtr tokenAttributes,
        int impersonationLevel,
        int tokenType,
        out IntPtr newToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        IntPtr tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CheckTokenMembership(
        IntPtr tokenHandle,
        IntPtr sidToCheck,
        [MarshalAs(UnmanagedType.Bool)] out bool isMember);

    [DllImport(
        "advapi32.dll",
        EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW",
        SetLastError = true,
        CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(
        string stringSecurityDescriptor,
        uint stringSdRevision,
        out IntPtr securityDescriptor,
        out uint securityDescriptorSize);

    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSidToSidW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ConvertStringSidToSid(string stringSid, out IntPtr sid);

    [DllImport("advapi32.dll", EntryPoint = "ConvertSidToStringSidW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ConvertSidToStringSid(IntPtr sid, out IntPtr stringSid);
}
