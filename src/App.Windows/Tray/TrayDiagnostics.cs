using DeviceControl.App.Windows.Startup;

namespace DeviceControl.App.Windows.Tray;

/// <summary>
/// A last-resort record of tray diagnostics and of notifications that could not be shown
/// as a balloon because the icon was not visible yet.
/// <para>
/// This is not the structured log (M1-7 owns that). It exists so a missing icon or an
/// early notification is never silent, and so manual verification has evidence.
/// </para>
/// </summary>
public static class TrayDiagnostics
{
    /// <summary>Maximum size of the active <c>tray-diagnostics.log</c> before rolling into a single backup.</summary>
    internal const long DefaultMaxBytes = 512 * 1024;

    private static readonly object WriteGate = new();

    /// <summary>Diagnostics file under the log directory.</summary>
    public static string FilePath => Path.Combine(AppPaths.LogDirectory, "tray-diagnostics.log");

    /// <summary>
    /// Appends one line. Every failure is ignored: diagnostics must never break the app.
    /// </summary>
    public static void Write(string message) => WriteToPath(FilePath, message);

    /// <summary>
    /// Appends one diagnostics line to <paramref name="filePath"/>, rolling the active file
    /// into <c>&lt;filePath&gt;.1</c> once it reaches <paramref name="maxBytes"/>.
    /// </summary>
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
