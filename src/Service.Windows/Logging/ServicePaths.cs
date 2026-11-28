namespace DeviceControl.Service.Windows.Logging;

/// <summary>
/// The single definition of the per-machine locations used by the Windows service.
/// </summary>
/// <remarks>
/// <para>
/// Everything lives under <c>%ProgramData%\DeviceControl</c> as fixed by the M2-1 names in
/// <c>TASKS.md</c>: <c>logs\service.log</c> for diagnostics and <c>state\state.json</c> for the
/// restore record. The tray app's <c>%LOCALAPPDATA%</c> tree is deliberately not used;
/// the service runs in session 0 as LocalSystem and must not write into a user profile.
/// </para>
/// <para>
/// The installer creates these directories with an explicit ACL (SYSTEM and
/// Administrators FullControl, <c>BUILTIN\Users</c> read-only). The service only
/// creates a missing directory as a best-effort fallback for console diagnosis.
/// </para>
/// </remarks>
public sealed class ServicePaths
{
    /// <summary>Folder under <c>%ProgramData%</c> owned by this application.</summary>
    public const string FolderName = "DeviceControl";

    /// <summary>Folder name under the application root that holds log files.</summary>
    public const string LogFolderName = "logs";

    /// <summary>Folder name under the application root that holds state files.</summary>
    public const string StateFolderName = "state";

    /// <summary>Service log file name (fixed at M2-1).</summary>
    public const string ServiceLogFileName = "service.log";

    /// <summary>State file name (fixed at M2-1).</summary>
    public const string StateFileName = "state.json";

    /// <summary>Creates a path set rooted at <paramref name="rootDirectory"/>.</summary>
    /// <param name="rootDirectory">
    /// Absolute or relative root. Relative values are resolved against the process working
    /// directory; the default factory always passes an absolute <c>%ProgramData%</c> path.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="rootDirectory"/> is null, empty, or whitespace.</exception>
    public ServicePaths(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        RootDirectory = Path.GetFullPath(rootDirectory);
    }

    /// <summary>The application root, normally <c>C:\ProgramData\DeviceControl</c>.</summary>
    public string RootDirectory { get; }

    /// <summary>Log directory: <c>%ProgramData%\DeviceControl\logs</c>.</summary>
    public string LogDirectory => Path.Combine(RootDirectory, LogFolderName);

    /// <summary>State directory: <c>%ProgramData%\DeviceControl\state</c>.</summary>
    public string StateDirectory => Path.Combine(RootDirectory, StateFolderName);

    /// <summary>Full service log path: <c>%ProgramData%\DeviceControl\logs\service.log</c>.</summary>
    public string ServiceLogPath => Path.Combine(LogDirectory, ServiceLogFileName);

    /// <summary>Full state path: <c>%ProgramData%\DeviceControl\state\state.json</c>.</summary>
    public string StateFilePath => Path.Combine(StateDirectory, StateFileName);

    /// <summary>Builds the production path set from <see cref="Environment.SpecialFolder.CommonApplicationData"/>.</summary>
    public static ServicePaths ForProgramData()
        => new(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            FolderName));

    /// <summary>
    /// Creates the log and state directories when they do not exist.
    /// </summary>
    /// <remarks>
    /// The installer is responsible for the ACL. This method exists so a console run on a
    /// machine that has never been installed still produces a log; it does not relax or
    /// replace the installed ACL.
    /// </remarks>
    /// <exception cref="IOException">A directory could not be created.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller cannot create the directory.</exception>
    public void EnsureDirectories()
    {
        Directory.CreateDirectory(LogDirectory);
        Directory.CreateDirectory(StateDirectory);
    }
}
