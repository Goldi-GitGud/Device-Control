using System.Diagnostics;
using System.Security.Principal;

namespace DeviceControl.Service.Windows.Logging;

public sealed record ServiceIdentity(
    string Name,
    string Sid,
    int SessionId,
    bool IsLocalSystem,
    bool IsUserInteractive)
{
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

    public string ToLogMessage()
        => "name=" + Name
            + " sid=" + (Sid.Length == 0 ? "unknown" : Sid)
            + " session=" + SessionId
            + " isLocalSystem=" + (IsLocalSystem ? "true" : "false")
            + " userInteractive=" + (IsUserInteractive ? "true" : "false");
}
