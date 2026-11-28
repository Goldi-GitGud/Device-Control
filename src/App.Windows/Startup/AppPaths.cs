using System.Security.Principal;

namespace DeviceControl.App.Windows.Startup;

/// <summary>
/// The single definition of the per-user locations used by the tray app.
/// <para>
/// Everything lives under <c>%LOCALAPPDATA%\DeviceControl</c>. The log directory is
/// defined here once and consumed by the tray menu and diagnostics; structured logging
/// (M1-7) writes its files there too.
/// </para>
/// </summary>
public static class AppPaths
{
    /// <summary>Folder under <c>%LOCALAPPDATA%</c> owned by this application.</summary>
    public const string AppFolderName = "DeviceControl";

    /// <summary>File name of the default configuration document.</summary>
    public const string DefaultConfigFileName = "config.json";

    /// <summary>File name of the customizable UI theme document.</summary>
    public const string DefaultThemeFileName = "theme.json";

    /// <summary>Folder name under the application root that holds log files.</summary>
    public const string LogFolderName = "logs";

    /// <summary>The application data root: <c>%LOCALAPPDATA%\DeviceControl</c>.</summary>
    public static string RootDirectory => Path.Combine(LocalAppDataDirectory, AppFolderName);

    /// <summary>Directory that holds the configuration file (the application root).</summary>
    public static string ConfigDirectory => RootDirectory;

    /// <summary>Default configuration path: <c>%LOCALAPPDATA%\DeviceControl\config.json</c>.</summary>
    public static string DefaultConfigPath => Path.Combine(ConfigDirectory, DefaultConfigFileName);

    /// <summary>Default UI theme path: <c>%LOCALAPPDATA%\DeviceControl\theme.json</c>.</summary>
    public static string DefaultThemePath => Path.Combine(ConfigDirectory, DefaultThemeFileName);

    /// <summary>Log directory: <c>%LOCALAPPDATA%\DeviceControl\logs</c>.</summary>
    public static string LogDirectory => Path.Combine(RootDirectory, LogFolderName);

    /// <summary>
    /// Per-user single-instance mutex name. The current user's SID keeps one user's
    /// instance from blocking another user's instance. It intentionally has no
    /// <c>Global\</c> prefix, so it stays inside the caller's session.
    /// </summary>
    public static string SingleInstanceName => "DeviceControl.App.Windows." + CurrentUserKey();

    /// <summary>Named event the second instance sets to wake the running instance.</summary>
    public static string SingleInstanceSignalName => SingleInstanceName + ".Activate";

    /// <summary>Named event that asks the running instance to exit cleanly.</summary>
    public static string SingleInstanceShutdownName => SingleInstanceName + ".Shutdown";

    private static string LocalAppDataDirectory
    {
        get
        {
            var path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(path))
            {
                path = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                path = Path.GetTempPath();
            }

            return path;
        }
    }

    private static string CurrentUserKey()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User?.Value;
            if (!string.IsNullOrWhiteSpace(sid))
            {
                return Sanitize(sid);
            }
        }
        catch (Exception exception) when (exception is PlatformNotSupportedException or UnauthorizedAccessException)
        {
            // Fall through to the user name; both are per-user, only the SID is exact.
        }

        return Sanitize(Environment.UserName);
    }

    private static string Sanitize(string value)
    {
        var characters = value.Select(character => char.IsLetterOrDigit(character) ? character : '_').ToArray();
        return new string(characters);
    }
}
