using DeviceControl.Core.Models;

namespace DeviceControl.Core.Config;

internal static class ConfigNormalizer
{
    public static ConfigDocument Normalize(ConfigDocument config)
    {
        var settings = config.Settings ?? new ConfigSettings();
        var logging = settings.Logging ?? new ConfigLogging();
        var panic = settings.Panic ?? new ConfigPanic();
        var includes = panic.Includes ?? ConfigPanic.DefaultIncludes;
        var persistence = settings.Persistence;
        var normalizedPersistence = persistence is null
            ? null
            : new ConfigPersistence
            {
                Mic = persistence.Mic ?? ConfigFamilyPersistence.Default,
                Camera = persistence.Camera ?? ConfigFamilyPersistence.Default,
                Bluetooth = persistence.Bluetooth ?? ConfigFamilyPersistence.Default,
                Wifi = persistence.Wifi ?? ConfigFamilyPersistence.Default,
                Ethernet = persistence.Ethernet ?? ConfigFamilyPersistence.Default,
            };
        if (normalizedPersistence is { HasAnyPersistence: false })
        {
            normalizedPersistence = null;
        }

        var normalizedDeviceTargets = settings.DeviceTargets?.Normalized();
        if (normalizedDeviceTargets is { HasAnyTarget: false })
        {
            normalizedDeviceTargets = null;
        }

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

        IReadOnlyList<ConfigProfile>? profiles = null;
        if (config.Profiles is { Count: > 0 } declaredProfiles)
        {
            var normalizedProfiles = new ConfigProfile[declaredProfiles.Count];
            for (var i = 0; i < normalizedProfiles.Length; i++)
            {
                var profile = declaredProfiles[i] ?? new ConfigProfile();
                var profileIncludes = (profile.Includes ?? Array.Empty<ConfigProfileTarget>()).ToArray();
                normalizedProfiles[i] = profile with
                {
                    Id = (profile.Id ?? string.Empty).Trim(),
                    Name = (profile.Name ?? string.Empty).Trim(),
                    Includes = Array.AsReadOnly(profileIncludes),
                };
            }

            profiles = Array.AsReadOnly(normalizedProfiles);
        }

        IReadOnlyList<ConfigAutoProfileRule>? autoProfiles = null;
        if (config.AutoProfiles is { Count: > 0 } declaredAutoProfiles)
        {
            var normalizedRules = new ConfigAutoProfileRule[declaredAutoProfiles.Count];
            for (var i = 0; i < normalizedRules.Length; i++)
            {
                var rule = declaredAutoProfiles[i] ?? new ConfigAutoProfileRule();
                normalizedRules[i] = rule with
                {
                    Process = (rule.Process ?? string.Empty).Trim().ToLowerInvariant(),
                    Profile = (rule.Profile ?? string.Empty).Trim(),
                };
            }

            autoProfiles = Array.AsReadOnly(normalizedRules);
        }

        return config with
        {
            Settings = settings with
            {
                Logging = logging,
                Panic = panic with { Includes = includes },
                Persistence = normalizedPersistence,
                DeviceTargets = normalizedDeviceTargets,
            },
            Actions = Array.AsReadOnly(actions),
            Triggers = Array.AsReadOnly(triggers),
            Profiles = profiles,
            AutoProfiles = autoProfiles,
        };
    }

    private static ConfigAction NormalizeAction(ConfigAction action)
    {
        if (action.Type != ConfigActionType.Device)
        {
            return action;
        }

        if (string.IsNullOrWhiteSpace(action.Device) ||
            string.Equals(action.Device.Trim(), ConfigActionCatalog.AutoDevice, StringComparison.OrdinalIgnoreCase))
        {
            return action with { Device = ConfigActionCatalog.AutoDevice };
        }

        return action with { Device = action.Device.Trim() };
    }
}
