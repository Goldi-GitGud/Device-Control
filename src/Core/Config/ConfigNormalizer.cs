using DeviceControl.Core.Models;

namespace DeviceControl.Core.Config;

/// <summary>
/// Applies the schema defaults that cannot be expressed by a property initializer
/// alone (device actions always carry an explicit <c>auto</c> selector) and trims
/// the one field where surrounding whitespace is harmless (the hotkey string).
/// </summary>
internal static class ConfigNormalizer
{
    public static ConfigDocument Normalize(ConfigDocument config)
    {
        var settings = config.Settings ?? new ConfigSettings();
        var logging = settings.Logging ?? new ConfigLogging();
        var panic = settings.Panic ?? new ConfigPanic();
        var includes = panic.Includes ?? ConfigPanic.DefaultIncludes;

        var declaredActions = config.Actions ?? Array.Empty<ConfigAction>();
        var actions = new ConfigAction[declaredActions.Count];
        for (var i = 0; i < actions.Length; i++)
        {
            var action = declaredActions[i] ?? new ConfigAction();
            actions[i] = NormalizeAction(action);
        }

        var declaredTriggers = config.Triggers ?? Array.Empty<ConfigTrigger>();
        var triggers = new ConfigTrigger[declaredTriggers.Count];
        for (var i = 0; i < triggers.Length; i++)
        {
            var trigger = declaredTriggers[i] ?? new ConfigTrigger();
            triggers[i] = trigger with { Hotkey = (trigger.Hotkey ?? string.Empty).Trim() };
        }

        return config with
        {
            Settings = settings with
            {
                Logging = logging,
                Panic = panic with { Includes = includes },
            },
            Actions = Array.AsReadOnly(actions),
            Triggers = Array.AsReadOnly(triggers),
        };
    }

    private static ConfigAction NormalizeAction(ConfigAction action)
    {
        if (action.Type != ConfigActionType.Device)
        {
            return action;
        }

        if (string.IsNullOrEmpty(action.Device) ||
            string.Equals(action.Device, ConfigActionCatalog.AutoDevice, StringComparison.OrdinalIgnoreCase))
        {
            return action with { Device = ConfigActionCatalog.AutoDevice };
        }

        return action;
    }
}
