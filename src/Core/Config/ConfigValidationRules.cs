using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Config;

public static class ConfigValidationRules
{
    public const int MaxPathLength = 1024;
    public const int MaxArgumentCount = 64;
    public const int MaxArgumentLength = 8192;

    public static readonly string ActionIdRule =
        $"must be 1-{ConfigActionCatalog.MaxActionIdLength} characters using lowercase letters, digits, '.', '_' or '-', starting with a letter or digit";

    public static bool IsValidActionId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > ConfigActionCatalog.MaxActionIdLength)
        {
            return false;
        }

        if (!IsLowerAsciiLetterOrDigit(id[0]))
        {
            return false;
        }

        foreach (var character in id)
        {
            if (!IsLowerAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool ValidateActionId(string? id, string path, List<ConfigError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        if (!IsValidActionId(id))
        {
            errors.Add(new ConfigError(path, ActionIdRule));
            return false;
        }

        return true;
    }

    public static void ValidateAbsolutePathText(
        string? text,
        string path,
        string label,
        List<ConfigError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        if (string.IsNullOrWhiteSpace(text))
        {
            errors.Add(new ConfigError(path, "must not be empty"));
            return;
        }

        if (text.Length > MaxPathLength)
        {
            errors.Add(new ConfigError(path, $"must be at most {MaxPathLength} characters"));
            return;
        }

        if (text.Any(char.IsControl))
        {
            errors.Add(new ConfigError(path, "must not contain control characters"));
            return;
        }

        if (!Path.IsPathFullyQualified(text))
        {
            // Rooted is not enough: "C:foo.exe" and "\foo.exe" resolve against the
            // current directory, which for an autostarted tray app is System32.
            errors.Add(new ConfigError(path, $"{label} must be a fully qualified absolute path"));
            return;
        }

        if (Path.EndsInDirectorySeparator(text))
        {
            errors.Add(new ConfigError(path, $"{label} must name a file, not a directory"));
            return;
        }

        if (IsDevicePath(text))
        {
            errors.Add(new ConfigError(path, $"{label} must not be a device path"));
        }
    }

    public static bool IsDevicePath(string path) =>
        path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
        path.StartsWith(@"\\?\GLOBALROOT", StringComparison.OrdinalIgnoreCase);

    public static bool LaunchTargetSupportsArguments(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        var trimmed = target.Trim();
        if (Path.EndsInDirectorySeparator(trimmed))
        {
            return false;
        }

        var fileName = Path.GetFileName(trimmed).TrimEnd('.', ' ');
        if (fileName.Length == 0)
        {
            return false;
        }

        var extension = Path.GetExtension(fileName);
        return string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".ps1", StringComparison.OrdinalIgnoreCase);
    }

    public static void ValidateArgumentList(
        IReadOnlyList<string> arguments,
        string path,
        List<ConfigError> errors)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(errors);

        if (arguments.Count > MaxArgumentCount)
        {
            errors.Add(new ConfigError(path, $"must contain at most {MaxArgumentCount} arguments"));
            return;
        }

        for (var i = 0; i < arguments.Count; i++)
        {
            ValidateArgumentText(arguments[i], $"{path}[{i}]", errors);
        }
    }

    public static void ValidateArgumentText(
        string? argument,
        string itemPath,
        List<ConfigError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        if (argument is null)
        {
            errors.Add(new ConfigError(itemPath, "expected a string"));
            return;
        }

        if (argument.Length > MaxArgumentLength)
        {
            errors.Add(new ConfigError(
                itemPath,
                $"must be at most {MaxArgumentLength} characters (was {argument.Length})"));
        }
    }

    public static bool ValidateHotkey(
        string? hotkey,
        string path,
        List<ConfigError> errors,
        out HotkeyCombo combo)
    {
        ArgumentNullException.ThrowIfNull(errors);

        if (HotkeyParser.TryParse(hotkey, out combo, out var message))
        {
            return true;
        }

        errors.Add(new ConfigError(path, message));
        return false;
    }

    public static void ValidateTriggerActionReference(
        string? actionId,
        string path,
        IReadOnlySet<string> knownIds,
        List<ConfigError> errors)
    {
        ArgumentNullException.ThrowIfNull(knownIds);
        ArgumentNullException.ThrowIfNull(errors);

        if (string.IsNullOrWhiteSpace(actionId))
        {
            errors.Add(new ConfigError(path, "must not be empty"));
        }
        else if (!string.Equals(actionId, actionId.Trim(), StringComparison.Ordinal))
        {
            errors.Add(new ConfigError(path, "must not have leading or trailing whitespace"));
        }
        else if (!knownIds.Contains(actionId))
        {
            errors.Add(new ConfigError(path, $"unknown action id '{actionId}'"));
        }
    }

    public static bool IsLowerAsciiLetterOrDigit(char character) =>
        (character >= 'a' && character <= 'z') || (character >= '0' && character <= '9');
}
