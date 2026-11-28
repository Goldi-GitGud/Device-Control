using System.Security;
using Microsoft.Win32;

namespace DeviceControl.App.Windows.Startup;

/// <summary>
/// The HKCU Run entry that starts the app at logon.
/// <para>
/// The key path is injectable so tests can use a disposable subkey under
/// <c>HKCU\Software\DeviceControl.Tests\...</c>. The key path is always interpreted
/// relative to <c>HKEY_CURRENT_USER</c>; a fully qualified hive name is rejected so a
/// caller cannot accidentally write to another hive.
/// </para>
/// <para>
/// <b>Ownership rule:</b> the value name is fixed, but another application can own a value
/// with the same name. A value is treated as ours only when its data equals the command this
/// build would write, or one of the legacy shapes this app wrote before arguments were added
/// (the quoted executable on its own). Everything else is left alone and reported as a
/// failure, so the tray can tell the user the entry could not be updated instead of deleting
/// somebody else's logon entry.
/// </para>
/// </summary>
public sealed class AutostartRegistration
{
    /// <summary>The production Run key (relative to HKEY_CURRENT_USER).</summary>
    public const string DefaultKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>The value name owned by this application.</summary>
    public const string DefaultValueName = "DeviceControl";

    private const string ConfigArgument = " --config ";

    /// <summary>Creates a registration for the production Run key.</summary>
    public AutostartRegistration()
        : this(null, null)
    {
    }

    /// <summary>
    /// Creates a registration for an explicit key path and value name.
    /// Both are relative to <c>HKEY_CURRENT_USER</c>.
    /// </summary>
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

    /// <summary>Key path relative to <c>HKEY_CURRENT_USER</c>.</summary>
    public string KeyPath { get; }

    /// <summary>Name of the value this application owns.</summary>
    public string ValueName { get; }

    /// <summary>
    /// Builds the command value for the Run key.
    /// <para>
    /// The executable path is always quoted. When <paramref name="isDefault"/> is false the
    /// effective <paramref name="configPath"/> is appended as <c>--config "&lt;path&gt;"</c>,
    /// so a logon start loads the same configuration the interactive start used. Every path
    /// segment is quoted, which keeps spaces and shell characters literal inside the single
    /// string value. A quote inside either path cannot be represented safely, so it is
    /// refused rather than written.
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The executable path is missing, either path contains a double quote, or a non-default
    /// configuration path is missing.
    /// </exception>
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

    /// <summary>
    /// Applies the desired state. When <paramref name="enabled"/> is true the command is
    /// written; when false the application's value is removed. Returns false on failure,
    /// including when the existing value cannot be proven to be ours.
    /// </summary>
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

    /// <summary>Reads the current command value, or null when it is absent.</summary>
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

    /// <summary>
    /// Removes the value only when it can be proven to belong to this application. Without
    /// the command that would be written there is nothing to compare against, so a present
    /// value is left untouched and the call reports false.
    /// </summary>
    public bool Remove() => RemoveCore(expectedCommand: null);

    /// <summary>
    /// Removes the value only when its data equals <paramref name="expectedCommand"/> (the
    /// command this build would write) or a known legacy shape of it. A foreign value with
    /// the same name survives and the call reports false.
    /// </summary>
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

    /// <summary>
    /// True when the stored data is exactly what this build writes, or the executable-only
    /// form written by builds before the configuration argument was preserved.
    /// </summary>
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
