namespace DeviceControl.Service.Windows.Logging;

public sealed class ServicePaths
{
    public const string FolderName = "DeviceControl";

    public const string LogFolderName = "logs";

    public const string StateFolderName = "state";

    public const string ServiceLogFileName = "service.log";

    public const string StateFileName = "state.json";

    public ServicePaths(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        RootDirectory = Path.GetFullPath(rootDirectory);
    }

    public string RootDirectory { get; }

    public string LogDirectory => Path.Combine(RootDirectory, LogFolderName);

    public string StateDirectory => Path.Combine(RootDirectory, StateFolderName);

    public string ServiceLogPath => Path.Combine(LogDirectory, ServiceLogFileName);

    public string StateFilePath => Path.Combine(StateDirectory, StateFileName);

    public static ServicePaths ForProgramData()
        => new(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            FolderName));

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(LogDirectory);
        Directory.CreateDirectory(StateDirectory);
    }
}
