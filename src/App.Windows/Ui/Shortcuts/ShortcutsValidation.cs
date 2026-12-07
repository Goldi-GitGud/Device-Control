using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

internal static class ShortcutsValidation
{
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
        if (ConfigValidationRules.ValidateActionId(action.Id, idPath, errors))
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
                ConfigValidationRules.ValidateAbsolutePathText(action.Executable, $"{actionPath}.executable", "executable", errors);
                if (!string.IsNullOrEmpty(draft.ArgumentsParseError))
                {
                    errors.Add(new ConfigError($"{actionPath}.arguments", draft.ArgumentsParseError));
                }
                else if (action.Arguments is { } args)
                {
                    ConfigValidationRules.ValidateArgumentList(args, $"{actionPath}.arguments", errors);
                    if (args.Count > 0
                        && !string.IsNullOrWhiteSpace(action.Executable)
                        && Path.IsPathFullyQualified(action.Executable)
                        && !ConfigValidationRules.LaunchTargetSupportsArguments(action.Executable))
                    {
                        errors.Add(new ConfigError(
                            $"{actionPath}.arguments",
                            "arguments are only supported for .exe and .ps1 targets"));
                    }
                }

                break;

            case ConfigActionType.Audio:
                ConfigValidationRules.ValidateAbsolutePathText(action.File, $"{actionPath}.file", "file", errors);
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
        IReadOnlyList<ConfigTrigger> triggers,
        IReadOnlyList<string>? profileActionIds = null)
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

        if (profileActionIds is not null)
        {
            foreach (var profileId in profileActionIds)
            {
                if (!string.IsNullOrWhiteSpace(profileId))
                {
                    reservedNonCustomIds.Add(profileId);
                }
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

            if (ConfigValidationRules.ValidateHotkey(trigger.Hotkey, $"{triggerPath}.hotkey", errors, out var combo))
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

            ConfigValidationRules.ValidateTriggerActionReference(
                trigger.Action,
                $"{triggerPath}.action",
                knownActionIds,
                errors);
        }

        return errors;
    }

    internal static bool IsValidActionId(string? id) => ConfigValidationRules.IsValidActionId(id);
}
