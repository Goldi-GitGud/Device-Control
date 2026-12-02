using DeviceControl.App.Windows.Startup;

namespace DeviceControl.App.Windows.Tray;

public static class TrayDiagnostics
{
    internal const long DefaultMaxBytes = 512 * 1024;

    private static readonly object WriteGate = new();

    public static string FilePath => Path.Combine(AppPaths.LogDirectory, "tray-diagnostics.log");

    public static void Write(string message) => WriteToPath(FilePath, message);

    internal static void WriteToPath(string filePath, string message, long maxBytes = DefaultMaxBytes)
    {
        if (string.IsNullOrWhiteSpace(filePath) || maxBytes <= 0)
        {
            return;
        }

        try
        {
            lock (WriteGate)
            {
                var directory = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                if (File.Exists(filePath) && new FileInfo(filePath).Length >= maxBytes)
                {
                    File.Move(filePath, filePath + ".1", overwrite: true);
                }

                File.AppendAllText(
                    filePath,
                    DateTimeOffset.Now.ToString("O") + " " + message + Environment.NewLine);
            }
        }
        catch (Exception)
        {
            // Best effort only: no diagnostics failure may reach the caller.
        }
    }
}
