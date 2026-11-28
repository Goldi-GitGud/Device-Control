namespace DeviceControl.Service.Windows.Ipc;

/// <summary>
/// The DACL attached to the IPC pipe when <c>CreateNamedPipeW</c> creates it.
/// </summary>
/// <remarks>
/// <para>
/// <c>D:P</c> makes the DACL protected, so nothing is inherited and a later change to the
/// parent container cannot widen it.
/// </para>
/// <para>
/// <c>SY</c> (LocalSystem) and <c>BA</c> (Builtin Administrators) get <c>GA</c> — generic
/// all — so the service can recreate or repair the pipe. <c>IU</c> (the
/// <c>INTERACTIVE</c> logon SID, <c>S-1-5-4</c>) gets <c>GR</c> and <c>GW</c> for ordinary
/// clients. <c>BUILTIN\Users</c> is deliberately not used: it also covers network and batch
/// logons, which is broader than "somebody at this machine".
/// </para>
/// <para>
/// <b>Known consequence.</b> <c>GENERIC_WRITE</c> includes <c>FILE_CREATE_PIPE_INSTANCE</c>,
/// so an interactive process could create an extra instance of the same name. That is inside
/// the documented same-user limit: such a process can already do anything the caller can.
/// The DACL still keeps out other users, network logons, and anonymous callers.
/// </para>
/// <para>
/// The pipe mode additionally sets <c>PIPE_REJECT_REMOTE_CLIENTS</c>, so the DACL is not the
/// only barrier against a remote caller.
/// </para>
/// </remarks>
public static class IpcPipeSecurity
{
    /// <summary>The production DACL, as an SDDL string.</summary>
    public const string InteractiveUserDescriptor = "D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGW;;;IU)";
}
