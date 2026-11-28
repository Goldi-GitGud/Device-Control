using DeviceControl.App.Windows.Tray;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class TrayDiagnosticsTests
{
    [Fact]
    public void WriteToPath_AppendsBelowCapAndRotatesIntoSingleBackupAtCap()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "dc-tray-diag-" + Guid.NewGuid().ToString("N"));
        var logFile = Path.Combine(tempRoot, "tray-diagnostics.log");
        var backupFile = logFile + ".1";

        try
        {
            TrayDiagnostics.WriteToPath(logFile, "first", maxBytes: 120);
            Assert.True(File.Exists(logFile));
            Assert.False(File.Exists(backupFile));

            TrayDiagnostics.WriteToPath(logFile, "second", maxBytes: 120);
            Assert.False(File.Exists(backupFile));

            // Push past the 120-byte threshold so the next write rotates into .1.
            TrayDiagnostics.WriteToPath(logFile, new string('A', 120), maxBytes: 120);
            Assert.False(File.Exists(backupFile));

            TrayDiagnostics.WriteToPath(logFile, "post-rotation-1", maxBytes: 120);
            Assert.True(File.Exists(backupFile));
            var activeAfterFirstRoll = File.ReadAllText(logFile);
            var backupAfterFirstRoll = File.ReadAllText(backupFile);
            Assert.Contains("post-rotation-1", activeAfterFirstRoll, StringComparison.Ordinal);
            Assert.Contains("first", backupAfterFirstRoll, StringComparison.Ordinal);
            Assert.DoesNotContain("post-rotation-1", backupAfterFirstRoll, StringComparison.Ordinal);

            // Push past cap a second time to verify .1 is overwritten rather than accumulating .2/.3.
            TrayDiagnostics.WriteToPath(logFile, new string('B', 120), maxBytes: 120);
            TrayDiagnostics.WriteToPath(logFile, "post-rotation-2", maxBytes: 120);

            var activeAfterSecondRoll = File.ReadAllText(logFile);
            var backupAfterSecondRoll = File.ReadAllText(backupFile);
            Assert.Contains("post-rotation-2", activeAfterSecondRoll, StringComparison.Ordinal);
            Assert.Contains("post-rotation-1", backupAfterSecondRoll, StringComparison.Ordinal);
            Assert.DoesNotContain("first", backupAfterSecondRoll, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(tempRoot, "*.2"));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
