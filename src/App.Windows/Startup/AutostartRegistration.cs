using System.Security;
using Microsoft.Win32;

namespace DeviceControl.App.Windows.Startup;

public sealed class AutostartRegistration
{
    public const string DefaultKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public const string DefaultValueName = "DeviceControl";

    private const string ConfigArgument = " --config ";

    public AutostartRegistration()
        : this(null, null)
    {
    }

    public AutostartRegistration(string? keyPath, string? valueName)
    {
        KeyPath = string.IsNullOrWhiteSpace(keyPath) ? DefaultKeyPath : keyPath.Trim();
        ValueName = string.IsNullOrWhiteSpace(valueName) ? DefaultValueName : valueName.Trim();

        if (KeyPath.StartsWith("HKEY_", StringComparison.OrdinalIgnoreCase)
            || KeyPath.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase)
            || KeyPath.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The autostart key path must be relative to HKEY_CURRENT_USER.",
                nameof(keyPath));
        }
    }

    public string KeyPath { get; }

    public string ValueName { get; }

    public static string BuildCommand(
        string executablePath,
        string? configPath = null,
        bool isDefault = true)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("The executable path is required.", nameof(executablePath));
        }

        var executable = executablePath.Trim();
        if (executable.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The executable path contains a double quote and cannot be written to the Run key.",
                nameof(executablePath));
        }

        var command = "\"" + executable + "\"";

        if (isDefault)
        {
            return command;
        }

        if (string.IsNullOrWhiteSpace(configPath))
        {
            throw new ArgumentException(
                "A non-default configuration requires a configuration path.",
                nameof(configPath));
        }

        var path = configPath.Trim();
        if (path.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The configuration path contains a double quote and cannot be written to the Run key.",
                nameof(configPath));
        }

        return command + ConfigArgument + "\"" + path + "\"";
    }

    public bool Apply(bool enabled, string command)
    {
        if (!enabled)
        {
            return Remove(command);
        }

        if (string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
            if (key is null)
            {
                return false;
            }

            key.SetValue(ValueName, command, RegistryValueKind.String);
            return true;
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            return false;
        }
    }

    public string? ReadCommand()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false);
            return key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            return null;
        }
    }

    public bool Remove() => RemoveCore(expectedCommand: null);

    public bool Remove(string? expectedCommand) => RemoveCore(expectedCommand);

    private bool RemoveCore(string? expectedCommand)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            if (key is null)
            {
                return true;
            }

            var stored = key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (stored is null)
            {
                return true;
            }

            if (stored is not string command)
            {
                // A value of another registry kind is not something this app ever writes;
                // leave it alone and report that the entry could not be updated.
                return false;
            }

            if (!BelongsToUs(command, expectedCommand))
            {
                return false;
            }

            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            return false;
        }
    }

    private static bool BelongsToUs(string stored, string? expectedCommand)
    {
        if (string.IsNullOrWhiteSpace(expectedCommand))
        {
            return false;
        }

        if (string.Equals(stored, expectedCommand, StringComparison.Ordinal))
        {
            return true;
        }

        // Legacy shape: the quoted executable on its own (with or without the command's
        // --config suffix). Older builds wrote exactly "\"<exe>\"", so that data can never be
        // a different application's entry for the same executable.
        var executablePrefix = QuotedExecutablePrefix(expectedCommand);
        if (executablePrefix is null)
        {
            return false;
        }

        return string.Equals(stored, executablePrefix, StringComparison.Ordinal)
            || string.Equals(stored, executablePrefix.Trim('"'), StringComparison.Ordinal);
    }

    private static string? QuotedExecutablePrefix(string command)
    {
        if (!command.StartsWith('"'))
        {
            return null;
        }

        var closingQuote = command.IndexOf('"', 1);
        return closingQuote > 0 ? command[..(closingQuote + 1)] : null;
    }

    private static bool IsRegistryFailure(Exception exception) =>
        exception is UnauthorizedAccessException
            or SecurityException
            or IOException
            or ObjectDisposedException;
}
