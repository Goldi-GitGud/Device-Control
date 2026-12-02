using System.Security.Principal;

namespace DeviceControl.App.Windows.Startup;

public static class AppPaths
{
    public const string AppFolderName = "DeviceControl";

    public const string DefaultConfigFileName = "config.json";

    public const string DefaultThemeFileName = "theme.json";

    public const string DefaultObsSettingsFileName = "obs.json";

    public const string LogFolderName = "logs";

    public static string RootDirectory => Path.Combine(LocalAppDataDirectory, AppFolderName);

    public static string ConfigDirectory => RootDirectory;

    public static string DefaultConfigPath => Path.Combine(ConfigDirectory, DefaultConfigFileName);

    public static string DefaultThemePath => Path.Combine(ConfigDirectory, DefaultThemeFileName);

    public static string DefaultObsSettingsPath => Path.Combine(ConfigDirectory, DefaultObsSettingsFileName);

    public static string LogDirectory => Path.Combine(RootDirectory, LogFolderName);

    public static string SingleInstanceName => "DeviceControl.App.Windows." + CurrentUserKey();

    public static string SingleInstanceSignalName => SingleInstanceName + ".Activate";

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
