using System.Diagnostics;
using System.Security.Principal;

namespace DeviceControl.Service.Windows.Logging;

/// <summary>
/// The identity the service is running as, captured once at startup for the log.
/// </summary>
/// <remarks>
/// A service installed by <c>tools/install/install-service.ps1</c> runs as
/// <c>NT AUTHORITY\SYSTEM</c> in session 0. Console diagnosis runs as the interactive
/// user, so the same line distinguishes the two cases without guessing from
/// <see cref="Environment.UserInteractive"/>.
/// </remarks>
/// <param name="Name">Account name, for example <c>NT AUTHORITY\SYSTEM</c>.</param>
/// <param name="Sid">String form of the account SID, or an empty string when unavailable.</param>
/// <param name="SessionId">Terminal Services session id, or -1 when unavailable.</param>
/// <param name="IsLocalSystem">True when the process token is the LocalSystem SID.</param>
/// <param name="IsUserInteractive">The value of <see cref="Environment.UserInteractive"/>.</param>
public sealed record ServiceIdentity(
    string Name,
    string Sid,
    int SessionId,
    bool IsLocalSystem,
    bool IsUserInteractive)
{
    /// <summary>Reads the current process identity. Never throws.</summary>
    public static ServiceIdentity Capture()
    {
        var name = Environment.UserName;
        var sid = string.Empty;
        var isLocalSystem = false;

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity is not null)
            {
                name = identity.Name;
                sid = identity.User?.Value ?? string.Empty;
                isLocalSystem = identity.IsSystem;
            }
        }
        catch (Exception)
        {
            // Identity logging must never stop the service from starting.
        }

        var sessionId = -1;
        try
        {
            using var process = Process.GetCurrentProcess();
            sessionId = process.SessionId;
        }
        catch (Exception)
        {
            // Session lookup is diagnostic only.
        }

        return new ServiceIdentity(name, sid, sessionId, isLocalSystem, Environment.UserInteractive);
    }

    /// <summary>One line suitable for a lifecycle log entry.</summary>
    public string ToLogMessage()
        => "name=" + Name
            + " sid=" + (Sid.Length == 0 ? "unknown" : Sid)
            + " session=" + SessionId
            + " isLocalSystem=" + (IsLocalSystem ? "true" : "false")
            + " userInteractive=" + (IsUserInteractive ? "true" : "false");
}
