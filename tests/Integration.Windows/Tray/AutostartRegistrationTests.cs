using DeviceControl.App.Windows.Startup;
using Microsoft.Win32;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

/// <summary>
/// Every test here uses a throwaway subkey under
/// <c>HKCU\Software\DeviceControl.Tests\...</c> and deletes it afterwards. The real Run key
/// is never read or written.
/// </summary>
public sealed class AutostartRegistrationTests
{
    [Fact]
    public void ApplyWritesTheQuotedCommandAndRemoveDeletesIt()
    {
        var keyPath = NewTestKeyPath();
        var valueName = "DeviceControl.Tests." + Guid.NewGuid().ToString("N");
        var executable = @"C:\Program Files\Device Control\DeviceControl.App.Windows.exe";

        try
        {
            var registration = new AutostartRegistration(keyPath, valueName);

            Assert.True(registration.Apply(true, AutostartRegistration.BuildCommand(executable)));
            Assert.Equal("\"" + executable + "\"", registration.ReadCommand());

            using (var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: false))
            {
                Assert.NotNull(key);
                Assert.Equal("\"" + executable + "\"", key!.GetValue(valueName) as string);
            }

            Assert.True(registration.Apply(false, AutostartRegistration.BuildCommand(executable)));
            Assert.Null(registration.ReadCommand());

            // Removing again is still success.
            Assert.True(registration.Remove());
        }
        finally
        {
            DeleteTestKey(keyPath);
        }
    }

    [Fact]
    public void CommandAlwaysQuotesTheExecutablePath()
    {
        Assert.Equal("\"C:\\Tools\\app.exe\"", AutostartRegistration.BuildCommand(@"C:\Tools\app.exe"));
        Assert.Throws<ArgumentException>(() => AutostartRegistration.BuildCommand(" "));
    }

    [Fact]
    public void NonDefaultConfigIsQuotedIntoTheCommand()
    {
        Assert.Equal(
            "\"C:\\Program Files\\App\\app.exe\" --config \"C:\\Users\\u\\cfg.json\"",
            AutostartRegistration.BuildCommand(
                @"C:\Program Files\App\app.exe",
                @"C:\Users\u\cfg.json",
                isDefault: false));

        Assert.Equal(
            "\"C:\\Tools\\app.exe\"",
            AutostartRegistration.BuildCommand(
                @"C:\Tools\app.exe",
                @"C:\Users\u\cfg.json",
                isDefault: true));
    }

    [Fact]
    public void ShellCharactersStayLiteralInsideTheSingleCommandString()
    {
        var command = AutostartRegistration.BuildCommand(
            @"C:\Program Files\A&B\app.exe",
            @"C:\Users\u\My Configs\a&b.json",
            isDefault: false);

        Assert.Equal(
            "\"C:\\Program Files\\A&B\\app.exe\" --config \"C:\\Users\\u\\My Configs\\a&b.json\"",
            command);
        Assert.DoesNotContain("%", command, StringComparison.Ordinal);
        Assert.DoesNotContain("^", command, StringComparison.Ordinal);
    }

    [Fact]
    public void PathsContainingQuotesAreRefused()
    {
        Assert.Throws<ArgumentException>(() =>
            AutostartRegistration.BuildCommand("C:\\Tools\\a\"b.exe"));

        Assert.Throws<ArgumentException>(() =>
            AutostartRegistration.BuildCommand(
                @"C:\Tools\app.exe",
                "C:\\Users\\u\\a\"b.json",
                isDefault: false));

        Assert.Throws<ArgumentException>(() =>
            AutostartRegistration.BuildCommand(@"C:\Tools\app.exe", " ", isDefault: false));
    }

    [Fact]
    public void ForeignValueWithOurNameSurvivesRemoval()
    {
        var keyPath = NewTestKeyPath();
        var valueName = "DeviceControl.Tests." + Guid.NewGuid().ToString("N");
        const string foreign = "\"C:\\Other\\app.exe\" --config \"C:\\Other\\cfg.json\"";

        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true))
            {
                key!.SetValue(valueName, foreign, RegistryValueKind.String);
            }

            var registration = new AutostartRegistration(keyPath, valueName);

            Assert.False(registration.Apply(false, AutostartRegistration.BuildCommand(@"C:\Tools\app.exe")));
            Assert.Equal(foreign, registration.ReadCommand());

            // Without a command to compare against there is no proof of ownership either.
            Assert.False(registration.Remove());
            Assert.Equal(foreign, registration.ReadCommand());
        }
        finally
        {
            DeleteTestKey(keyPath);
        }
    }

    [Fact]
    public void OurOwnValueIsRemovedEvenWhenItPredatesTheConfigArgument()
    {
        var keyPath = NewTestKeyPath();
        var valueName = "DeviceControl.Tests." + Guid.NewGuid().ToString("N");
        const string executable = @"C:\Tools\app.exe";
        var legacy = AutostartRegistration.BuildCommand(executable);
        var current = AutostartRegistration.BuildCommand(executable, @"C:\Users\u\cfg.json", isDefault: false);

        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true))
            {
                key!.SetValue(valueName, legacy, RegistryValueKind.String);
            }

            var registration = new AutostartRegistration(keyPath, valueName);

            Assert.True(registration.Apply(false, current));
            Assert.Null(registration.ReadCommand());
        }
        finally
        {
            DeleteTestKey(keyPath);
        }
    }

    [Fact]
    public void DefaultsTargetTheProductionRunKeyWithoutTouchingIt()
    {
        var registration = new AutostartRegistration();

        Assert.Equal(AutostartRegistration.DefaultKeyPath, registration.KeyPath);
        Assert.Equal(AutostartRegistration.DefaultValueName, registration.ValueName);
    }

    [Fact]
    public void FullyQualifiedHivePathsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new AutostartRegistration(@"HKEY_LOCAL_MACHINE\Software\Run", "x"));
        Assert.Throws<ArgumentException>(() => new AutostartRegistration(@"HKLM\Software\Run", "x"));
        Assert.Throws<ArgumentException>(() => new AutostartRegistration(@"HKCU\Software\Run", "x"));
    }

    private static string NewTestKeyPath() =>
        @"Software\DeviceControl.Tests\" + Guid.NewGuid().ToString("N");

    private static void DeleteTestKey(string keyPath)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        }
        catch (Exception)
        {
            // Cleanup is best effort; a leaked temp key is harmless.
        }
    }
}
