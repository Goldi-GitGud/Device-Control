using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

/// <summary>
/// Validation helpers matching <c>ConfigValidator</c> rules for custom Launch/Audio actions
/// and hotkey triggers, shared between inline UI feedback and <see cref="ShortcutsPage.ValidatePage"/>.
/// </summary>
internal static class ShortcutsValidation
{
    private const int MaxPathLength = 1024;
    private const int MaxArgumentCount = 64;
    private const int MaxArgumentLength = 8192;

    private static readonly string ActionIdRule =
        $"must be 1-{ConfigActionCatalog.MaxActionIdLength} characters using lowercase letters, digits, '.', '_' or '-', starting with a letter or digit";

    internal sealed record CustomActionDraft(
        ConfigAction Action,
        string? ArgumentsParseError);

    internal static IReadOnlyList<ConfigError> ValidateCustomAction(
        CustomActionDraft draft,
        string actionPath,
        IReadOnlySet<string> reservedNonCustomIds)
    {
        var errors = new List<ConfigError>();
        var action = draft.Action;

        var idPath = $"{actionPath}.id";
        if (ValidateActionId(action.Id, idPath, errors))
        {
            if (ConfigActionCatalog.IsBuiltIn(action.Id))
            {
                errors.Add(new ConfigError(idPath, $"'{action.Id}' is reserved for a built-in action"));
            }
            else if (reservedNonCustomIds.Contains(action.Id))
            {
                errors.Add(new ConfigError(idPath, $"duplicate action id '{action.Id}'"));
            }
        }

        switch (action.Type)
        {
            case ConfigActionType.Launch:
                ValidateAbsolutePath(action.Executable, $"{actionPath}.executable", "executable", errors);
                if (!string.IsNullOrEmpty(draft.ArgumentsParseError))
                {
                    errors.Add(new ConfigError($"{actionPath}.arguments", draft.ArgumentsParseError));
                }
                else if (action.Arguments is { } args)
                {
                    ValidateArguments(args, $"{actionPath}.arguments", errors);
                }

                break;

            case ConfigActionType.Audio:
                ValidateAbsolutePath(action.File, $"{actionPath}.file", "file", errors);
                break;

            default:
                errors.Add(new ConfigError($"{actionPath}.type", "custom actions must be 'launch' or 'audio'"));
                break;
        }

        return errors;
    }

    internal static IReadOnlyList<ConfigError> ValidateAll(
        IReadOnlyList<CustomActionDraft> customActions,
        IReadOnlyList<ConfigAction> preservedNonCustomActions,
        IReadOnlyList<ConfigTrigger> triggers)
    {
        var errors = new List<ConfigError>();

        var reservedNonCustomIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var action in preservedNonCustomActions)
        {
            if (!string.IsNullOrEmpty(action.Id))
            {
                reservedNonCustomIds.Add(action.Id);
            }
        }

        var declaredCustomIds = new HashSet<string>(StringComparer.Ordinal);
        var seenCustomIds = new Dictionary<string, int>(StringComparer.Ordinal);

        for (var i = 0; i < customActions.Count; i++)
        {
            var actionIndex = preservedNonCustomActions.Count + i;
            var actionPath = $"$.actions[{actionIndex}]";
            var draft = customActions[i];

            errors.AddRange(ValidateCustomAction(draft, actionPath, reservedNonCustomIds));

            var id = draft.Action.Id;
            if (!string.IsNullOrEmpty(id))
            {
                declaredCustomIds.Add(id);
                if (IsValidActionId(id))
                {
                    if (seenCustomIds.TryGetValue(id, out var firstCustomIndex))
                    {
                        var firstActionIndex = preservedNonCustomActions.Count + firstCustomIndex;
                        errors.Add(new ConfigError(
                            $"{actionPath}.id",
                            $"duplicate action id '{id}' (first declared at $.actions[{firstActionIndex}].id)"));
                    }
                    else
                    {
                        seenCustomIds.Add(id, i);
                    }
                }
            }
        }

        var knownActionIds = new HashSet<string>(ConfigActionCatalog.BuiltInActionIds, StringComparer.Ordinal);
        knownActionIds.UnionWith(reservedNonCustomIds);
        knownActionIds.UnionWith(declaredCustomIds);

        var seenHotkeys = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < triggers.Count; i++)
        {
            var trigger = triggers[i];
            var triggerPath = $"$.triggers[{i}]";

            if (HotkeyParser.TryParse(trigger.Hotkey, out var combo, out var hotkeyError))
            {
                var canonical = combo.Canonical;
                if (seenHotkeys.TryGetValue(canonical, out var first))
                {
                    errors.Add(new ConfigError(
                        $"{triggerPath}.hotkey",
                        $"duplicate hotkey '{trigger.Hotkey}' (first used at $.triggers[{first}].hotkey)"));
                }
                else
                {
                    seenHotkeys.Add(canonical, i);
                }
            }
            else
            {
                errors.Add(new ConfigError($"{triggerPath}.hotkey", hotkeyError));
            }

            if (string.IsNullOrWhiteSpace(trigger.Action))
            {
                errors.Add(new ConfigError($"{triggerPath}.action", "must not be empty"));
            }
            else if (!string.Equals(trigger.Action, trigger.Action.Trim(), StringComparison.Ordinal))
            {
                errors.Add(new ConfigError($"{triggerPath}.action", "must not have leading or trailing whitespace"));
            }
            else if (!knownActionIds.Contains(trigger.Action))
            {
                errors.Add(new ConfigError($"{triggerPath}.action", $"unknown action id '{trigger.Action}'"));
            }
        }

        return errors;
    }

    internal static bool IsValidActionId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > ConfigActionCatalog.MaxActionIdLength)
        {
            return false;
        }

        if (!IsLowerAsciiLetterOrDigit(id[0]))
        {
            return false;
        }

        foreach (var ch in id)
        {
            if (!IsLowerAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ValidateActionId(string? id, string path, List<ConfigError> errors)
    {
        if (!IsValidActionId(id))
        {
            errors.Add(new ConfigError(path, ActionIdRule));
            return false;
        }

        return true;
    }

    private static void ValidateAbsolutePath(
        string? text,
        string path,
        string label,
        List<ConfigError> errors)
    {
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

    private static void ValidateArguments(IReadOnlyList<string> arguments, string path, List<ConfigError> errors)
    {
        if (arguments.Count > MaxArgumentCount)
        {
            errors.Add(new ConfigError(path, $"must contain at most {MaxArgumentCount} arguments"));
            return;
        }

        for (var i = 0; i < arguments.Count; i++)
        {
            var arg = arguments[i];
            if (arg is null)
            {
                errors.Add(new ConfigError($"{path}[{i}]", "expected a string"));
                continue;
            }

            if (arg.Length > MaxArgumentLength)
            {
                errors.Add(new ConfigError(
                    $"{path}[{i}]",
                    $"must be at most {MaxArgumentLength} characters (was {arg.Length})"));
            }
        }
    }

    private static bool IsDevicePath(string path) =>
        path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
        path.StartsWith(@"\\?\GLOBALROOT", StringComparison.OrdinalIgnoreCase);

    private static bool IsLowerAsciiLetterOrDigit(char character) =>
        (character >= 'a' && character <= 'z') || (character >= '0' && character <= '9');
}
