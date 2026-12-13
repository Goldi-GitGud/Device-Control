using System.Text.Json;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Config;

internal static class ConfigValidator
{
    private const string RootPath = "$";

    private static readonly IReadOnlySet<string> RootKeys =
        Keys("schemaVersion", "settings", "actions", "triggers", "profiles", "autoProfiles");

    private static readonly IReadOnlySet<string> SettingsKeys =
        Keys("logging", "autostart", "panic", "persistence", "deviceTargets");

    private static readonly IReadOnlySet<string> LoggingKeys = Keys("level");

    private static readonly IReadOnlySet<string> PanicKeys = Keys("includes");

    private static readonly IReadOnlySet<string> PersistenceFamilyKeys =
        Keys("mic", "camera", "bluetooth", "wifi", "ethernet");

    private static readonly IReadOnlySet<string> DeviceTargetFamilyKeys =
        Keys("mic", "camera", "bluetooth", "wifi", "ethernet");

    private static readonly IReadOnlySet<string> PersistenceFlagKeys =
        Keys("stayOffOnCleanExit", "stayOffAfterCrashOrReboot");

    private static readonly IReadOnlySet<string> ActionKeys =
        Keys("id", "type", "device", "executable", "arguments", "file");

    private static readonly IReadOnlySet<string> ProfileKeys =
        Keys("id", "name", "includes");

    private static readonly IReadOnlySet<string> AutoProfileKeys =
        Keys("process", "profile", "restoreOnExit");

    private static readonly IReadOnlySet<string> TriggerKeys = Keys("hotkey", "action");

    public static void Validate(JsonElement root, List<ConfigError> errors)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            Add(errors, RootPath, "expected a JSON object");
            return;
        }

        var rootProperties = ReadObject(root, RootPath, RootKeys, errors);

        ValidateSchemaVersion(rootProperties, errors);

        if (rootProperties.TryGetValue("settings", out var settings))
        {
            ValidateSettings(settings, errors);
        }

        // Collect declared ids first so triggers can resolve against them even when
        // the action itself has another problem (avoids cascading "unknown id" noise).
        var declaredIds = new HashSet<string>(StringComparer.Ordinal);
        if (rootProperties.TryGetValue("actions", out var actions))
        {
            ValidateActions(actions, declaredIds, errors);
        }

        var declaredProfileIds = new HashSet<string>(StringComparer.Ordinal);
        if (rootProperties.TryGetValue("profiles", out var profiles))
        {
            ValidateProfiles(profiles, declaredIds, declaredProfileIds, errors);
        }

        if (rootProperties.TryGetValue("autoProfiles", out var autoProfiles))
        {
            ValidateAutoProfiles(autoProfiles, declaredProfileIds, errors);
        }

        if (rootProperties.TryGetValue("triggers", out var triggers))
        {
            ValidateTriggers(triggers, declaredIds, errors);
        }
    }

    private static void ValidateSchemaVersion(Dictionary<string, JsonElement> properties, List<ConfigError> errors)
    {
        const string path = "$.schemaVersion";

        if (!properties.TryGetValue("schemaVersion", out var element))
        {
            Add(errors, path, "is required");
            return;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var version))
        {
            Add(errors, path, "expected an integer");
            return;
        }

        if (version != ConfigDocument.CurrentSchemaVersion)
        {
            Add(
                errors,
                path,
                $"unsupported schema version {version} (this build supports version {ConfigDocument.CurrentSchemaVersion})");
        }
    }

    private static void ValidateSettings(JsonElement element, List<ConfigError> errors)
    {
        var properties = ReadObject(element, "$.settings", SettingsKeys, errors);

        if (properties.TryGetValue("logging", out var logging))
        {
            var loggingProperties = ReadObject(logging, "$.settings.logging", LoggingKeys, errors);
            if (loggingProperties.TryGetValue("level", out var level))
            {
                ValidateNamedValue<ConfigLogLevel>(level, "$.settings.logging.level", errors);
            }
        }

        if (properties.TryGetValue("autostart", out var autostart) &&
            autostart.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            Add(errors, "$.settings.autostart", "expected a boolean");
        }

        if (properties.TryGetValue("panic", out var panic))
        {
            ValidatePanic(panic, errors);
        }

        if (properties.TryGetValue("persistence", out var persistence))
        {
            ValidatePersistence(persistence, errors);
        }

        if (properties.TryGetValue("deviceTargets", out var deviceTargets))
        {
            ValidateDeviceTargets(deviceTargets, errors);
        }
    }

    private static void ValidateDeviceTargets(JsonElement element, List<ConfigError> errors)
    {
        var targets = ReadObject(element, "$.settings.deviceTargets", DeviceTargetFamilyKeys, errors);
        foreach (var (familyKey, selectorElement) in targets)
        {
            if (selectorElement.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            ValidateDeviceSelector(selectorElement, $"$.settings.deviceTargets.{familyKey}", errors);
        }
    }

    private static void ValidatePersistence(JsonElement element, List<ConfigError> errors)
    {
        var families = ReadObject(element, "$.settings.persistence", PersistenceFamilyKeys, errors);
        foreach (var (familyKey, familyElement) in families)
        {
            var familyPath = $"$.settings.persistence.{familyKey}";
            var flags = ReadObject(familyElement, familyPath, PersistenceFlagKeys, errors);
            foreach (var (flagKey, flagElement) in flags)
            {
                if (flagElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    Add(errors, $"{familyPath}.{flagKey}", "expected a boolean");
                }
            }
        }
    }

    private static void ValidatePanic(JsonElement element, List<ConfigError> errors)
    {
        var properties = ReadObject(element, "$.settings.panic", PanicKeys, errors);
        if (!properties.TryGetValue("includes", out var includes))
        {
            return;
        }

        if (includes.ValueKind != JsonValueKind.Array)
        {
            Add(errors, "$.settings.panic.includes", "expected an array");
            return;
        }

        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in includes.EnumerateArray())
        {
            var path = $"$.settings.panic.includes[{index}]";
            if (item.ValueKind != JsonValueKind.String)
            {
                Add(errors, path, "expected a string");
            }
            else
            {
                var text = item.GetString();
                if (!TryParseNamed<ConfigPanicCategory>(text, out _))
                {
                    Add(
                        errors,
                        path,
                        $"unknown panic category '{text}' (expected one of: {DescribeNames<ConfigPanicCategory>()})");
                }
                else if (text is not null)
                {
                    var canonical = text.ToLowerInvariant();
                    if (seen.TryGetValue(canonical, out var first))
                    {
                        Add(
                            errors,
                            path,
                            $"duplicate panic category '{canonical}' (first used at $.settings.panic.includes[{first}])");
                    }
                    else
                    {
                        seen.Add(canonical, index);
                    }
                }
            }

            index++;
        }
    }

    private static void ValidateActions(
        JsonElement element,
        HashSet<string> declaredIds,
        List<ConfigError> errors)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            Add(errors, "$.actions", "expected an array");
            return;
        }

        var seenIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            ValidateAction(item, index, seenIds, declaredIds, errors);
            index++;
        }
    }

    private static void ValidateProfiles(
        JsonElement element,
        HashSet<string> declaredIds,
        HashSet<string> declaredProfileIds,
        List<ConfigError> errors)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            Add(errors, "$.profiles", "expected an array");
            return;
        }

        if (element.GetArrayLength() > ConfigActionCatalog.MaxProfileCount)
        {
            Add(errors, "$.profiles", $"must contain at most {ConfigActionCatalog.MaxProfileCount} profiles");
            return;
        }

        var seenProfileIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            ValidateProfile(item, index, seenProfileIds, declaredIds, declaredProfileIds, errors);
            index++;
        }
    }

    private static void ValidateProfile(
        JsonElement element,
        int index,
        Dictionary<string, int> seenProfileIds,
        HashSet<string> declaredIds,
        HashSet<string> declaredProfileIds,
        List<ConfigError> errors)
    {
        var path = $"$.profiles[{index}]";
        if (element.ValueKind != JsonValueKind.Object)
        {
            Add(errors, path, "expected a JSON object");
            return;
        }

        var properties = ReadObject(element, path, ProfileKeys, errors);

        var idPath = $"{path}.id";
        if (!properties.TryGetValue("id", out var idElement))
        {
            Add(errors, idPath, "is required");
        }
        else if (idElement.ValueKind != JsonValueKind.String)
        {
            Add(errors, idPath, "expected a string");
        }
        else
        {
            var id = idElement.GetString();
            if (ConfigValidationRules.ValidateActionId(id, idPath, errors))
            {
                if (!id!.StartsWith(ConfigActionCatalog.ProfileActionPrefix, StringComparison.Ordinal)
                    || id.Length <= ConfigActionCatalog.ProfileActionPrefix.Length)
                {
                    Add(errors, idPath, $"profile id '{id}' must start with '{ConfigActionCatalog.ProfileActionPrefix}'");
                }
                else if (ConfigActionCatalog.IsBuiltIn(id))
                {
                    Add(errors, idPath, $"'{id}' is reserved for a built-in action");
                }
                else if (seenProfileIds.TryGetValue(id, out var firstProfile))
                {
                    Add(errors, idPath, $"duplicate profile id '{id}' (first declared at $.profiles[{firstProfile}].id)");
                }
                else if (declaredIds.Contains(id))
                {
                    Add(errors, idPath, $"profile id '{id}' conflicts with an existing action id");
                }
                else
                {
                    seenProfileIds.Add(id, index);
                    declaredProfileIds.Add(id);
                }

                declaredIds.Add(id!);
            }
        }

        var namePath = $"{path}.name";
        if (!properties.TryGetValue("name", out var nameElement))
        {
            Add(errors, namePath, "is required");
        }
        else if (nameElement.ValueKind != JsonValueKind.String)
        {
            Add(errors, namePath, "expected a string");
        }
        else
        {
            var name = nameElement.GetString();
            if (string.IsNullOrWhiteSpace(name))
            {
                Add(errors, namePath, "must not be empty");
            }
            else if (name.Length > ConfigActionCatalog.MaxProfileNameLength)
            {
                Add(errors, namePath, $"must be at most {ConfigActionCatalog.MaxProfileNameLength} characters");
            }
            else if (name.Any(char.IsControl))
            {
                Add(errors, namePath, "must not contain control characters");
            }
        }

        var includesPath = $"{path}.includes";
        if (!properties.TryGetValue("includes", out var includesElement))
        {
            Add(errors, includesPath, "is required");
        }
        else if (includesElement.ValueKind != JsonValueKind.Array)
        {
            Add(errors, includesPath, "expected an array");
        }
        else if (includesElement.GetArrayLength() == 0)
        {
            Add(errors, includesPath, "must include at least one target");
        }
        else
        {
            var seenTargets = new Dictionary<string, int>(StringComparer.Ordinal);
            var targetIndex = 0;
            foreach (var item in includesElement.EnumerateArray())
            {
                var itemPath = $"{includesPath}[{targetIndex}]";
                if (item.ValueKind != JsonValueKind.String)
                {
                    Add(errors, itemPath, "expected a string");
                }
                else
                {
                    var text = item.GetString();
                    if (!TryParseNamed<ConfigProfileTarget>(text, out _))
                    {
                        Add(
                            errors,
                            itemPath,
                            $"unknown profile target '{text}' (expected one of: {DescribeNames<ConfigProfileTarget>()})");
                    }
                    else if (text is not null)
                    {
                        var canonical = text.ToLowerInvariant();
                        if (seenTargets.TryGetValue(canonical, out var firstTarget))
                        {
                            Add(
                                errors,
                                itemPath,
                                $"duplicate profile target '{canonical}' (first used at {includesPath}[{firstTarget}])");
                        }
                        else
                        {
                            seenTargets.Add(canonical, targetIndex);
                        }
                    }
                }

                targetIndex++;
            }
        }
    }

    private static void ValidateAutoProfiles(
        JsonElement element,
        HashSet<string> declaredProfileIds,
        List<ConfigError> errors)
    {
        if (element.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            Add(errors, "$.autoProfiles", "expected an array");
            return;
        }

        if (element.GetArrayLength() > ConfigAutoProfileRule.MaxRules)
        {
            Add(errors, "$.autoProfiles", $"must contain at most {ConfigAutoProfileRule.MaxRules} rules");
            return;
        }

        var seenProcesses = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            var path = $"$.autoProfiles[{index}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                Add(errors, path, "expected a JSON object");
                index++;
                continue;
            }

            var properties = ReadObject(item, path, AutoProfileKeys, errors);

            var processPath = $"{path}.process";
            if (!properties.TryGetValue("process", out var processElement))
            {
                Add(errors, processPath, "is required");
            }
            else if (processElement.ValueKind != JsonValueKind.String)
            {
                Add(errors, processPath, "expected a string");
            }
            else
            {
                var rawProcess = processElement.GetString();
                if (!ConfigAutoProfileRule.IsValidProcessName(rawProcess, out var procError))
                {
                    Add(errors, processPath, procError);
                }
                else
                {
                    var key = ConfigAutoProfileRule.NormalizeProcessKey(rawProcess);
                    if (seenProcesses.TryGetValue(key, out var first))
                    {
                        Add(
                            errors,
                            processPath,
                            $"duplicate auto-profile process '{rawProcess}' (first used at $.autoProfiles[{first}].process)");
                    }
                    else
                    {
                        seenProcesses.Add(key, index);
                    }
                }
            }

            var profilePath = $"{path}.profile";
            if (!properties.TryGetValue("profile", out var profileElement))
            {
                Add(errors, profilePath, "is required");
            }
            else if (profileElement.ValueKind != JsonValueKind.String)
            {
                Add(errors, profilePath, "expected a string");
            }
            else
            {
                var profileId = profileElement.GetString();
                if (string.IsNullOrWhiteSpace(profileId))
                {
                    Add(errors, profilePath, "must not be empty");
                }
                else if (!declaredProfileIds.Contains(profileId.Trim()))
                {
                    Add(errors, profilePath, $"profile '{profileId}' is not declared in $.profiles");
                }
            }

            if (properties.TryGetValue("restoreOnExit", out var restoreElement)
                && restoreElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                Add(errors, $"{path}.restoreOnExit", "expected a boolean");
            }

            index++;
        }
    }

    private static void ValidateAction(
        JsonElement element,
        int index,
        Dictionary<string, int> seenIds,
        HashSet<string> declaredIds,
        List<ConfigError> errors)
    {
        var path = $"$.actions[{index}]";
        if (element.ValueKind != JsonValueKind.Object)
        {
            Add(errors, path, "expected a JSON object");
            return;
        }

        var properties = ReadObject(element, path, ActionKeys, errors);

        string? id = null;
        var idIsValid = false;
        var idPath = $"{path}.id";

        if (!properties.TryGetValue("id", out var idElement))
        {
            Add(errors, idPath, "is required");
        }
        else if (idElement.ValueKind != JsonValueKind.String)
        {
            Add(errors, idPath, "expected a string");
        }
        else
        {
            id = idElement.GetString();
            idIsValid = ConfigValidationRules.ValidateActionId(id, idPath, errors);

            if (id is not null && id.Length > 0)
            {
                declaredIds.Add(id);

                if (idIsValid)
                {
                    if (seenIds.TryGetValue(id, out var first))
                    {
                        Add(errors, idPath, $"duplicate action id '{id}' (first declared at $.actions[{first}].id)");
                    }
                    else
                    {
                        seenIds.Add(id, index);
                    }
                }
            }
        }

        ConfigActionType? type = null;
        var typePath = $"{path}.type";

        if (!properties.TryGetValue("type", out var typeElement))
        {
            Add(errors, typePath, "is required");
        }
        else if (typeElement.ValueKind != JsonValueKind.String)
        {
            Add(errors, typePath, "expected a string");
        }
        else if (TryParseNamed<ConfigActionType>(typeElement.GetString(), out var parsedType))
        {
            type = parsedType;
        }
        else
        {
            Add(errors, typePath, $"must be one of: {DescribeNames<ConfigActionType>()}");
        }

        if (type is null)
        {
            return;
        }

        switch (type.Value)
        {
            case ConfigActionType.Device:
                if (idIsValid
                    && !ConfigActionCatalog.IsDeviceAction(id)
                    && !ConfigActionCatalog.IsScreenAction(id))
                {
                    Add(
                        errors,
                        idPath,
                        $"'{id}' is not a built-in device action (expected one of: {string.Join(", ", ConfigActionCatalog.DeviceActionIds)}, {string.Join(", ", ConfigActionCatalog.ScreenActionIds)})");
                }

                RejectField(properties, path, "executable", "device", errors);
                RejectField(properties, path, "arguments", "device", errors);
                RejectField(properties, path, "file", "device", errors);

                if (properties.TryGetValue("device", out var device))
                {
                    ValidateDeviceSelector(device, $"{path}.device", errors);
                }

                break;

            case ConfigActionType.Panic:
                if (id is not null && !ConfigActionCatalog.IsPanicAction(id))
                {
                    Add(
                        errors,
                        idPath,
                        $"panic actions must use '{ConfigActionCatalog.PanicAll}' or '{ConfigActionCatalog.PanicRestore}'");
                }

                RejectField(properties, path, "device", "panic", errors);
                RejectField(properties, path, "executable", "panic", errors);
                RejectField(properties, path, "arguments", "panic", errors);
                RejectField(properties, path, "file", "panic", errors);
                break;

            case ConfigActionType.Launch:
                if (idIsValid && ConfigActionCatalog.IsBuiltIn(id))
                {
                    Add(errors, idPath, $"'{id}' is reserved for a built-in action");
                }

                RejectField(properties, path, "device", "launch", errors);
                RejectField(properties, path, "file", "launch", errors);

                var hasExecutableString = properties.TryGetValue("executable", out var executable)
                    && executable.ValueKind == JsonValueKind.String;
                if (!properties.TryGetValue("executable", out executable))
                {
                    Add(errors, $"{path}.executable", "is required");
                }
                else
                {
                    ValidateAbsolutePath(executable, $"{path}.executable", "executable", errors);
                }

                if (properties.TryGetValue("arguments", out var arguments) &&
                    arguments.ValueKind != JsonValueKind.Null)
                {
                    // An explicit null means "no arguments", as the model documents.
                    ValidateArguments(arguments, $"{path}.arguments", errors);
                    if (arguments.ValueKind == JsonValueKind.Array
                        && arguments.GetArrayLength() > 0
                        && hasExecutableString
                        && !string.IsNullOrWhiteSpace(executable.GetString())
                        && Path.IsPathFullyQualified(executable.GetString()!)
                        && !ConfigValidationRules.LaunchTargetSupportsArguments(executable.GetString()))
                    {
                        Add(
                            errors,
                            $"{path}.arguments",
                            "arguments are only supported for .exe and .ps1 targets");
                    }
                }

                break;

            case ConfigActionType.Audio:
                if (idIsValid && ConfigActionCatalog.IsBuiltIn(id))
                {
                    Add(errors, idPath, $"'{id}' is reserved for a built-in action");
                }

                RejectField(properties, path, "device", "audio", errors);
                RejectField(properties, path, "executable", "audio", errors);
                RejectField(properties, path, "arguments", "audio", errors);

                if (!properties.TryGetValue("file", out var file))
                {
                    Add(errors, $"{path}.file", "is required");
                }
                else
                {
                    ValidateAbsolutePath(file, $"{path}.file", "file", errors);
                }

                break;
        }
    }

    private static void ValidateTriggers(
        JsonElement element,
        HashSet<string> declaredIds,
        List<ConfigError> errors)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            Add(errors, "$.triggers", "expected an array");
            return;
        }

        var knownIds = new HashSet<string>(ConfigActionCatalog.BuiltInActionIds, StringComparer.Ordinal);
        knownIds.UnionWith(declaredIds);

        var seenHotkeys = new Dictionary<string, int>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            ValidateTrigger(item, index, seenHotkeys, knownIds, errors);
            index++;
        }
    }

    private static void ValidateTrigger(
        JsonElement element,
        int index,
        Dictionary<string, int> seenHotkeys,
        HashSet<string> knownIds,
        List<ConfigError> errors)
    {
        var path = $"$.triggers[{index}]";
        if (element.ValueKind != JsonValueKind.Object)
        {
            Add(errors, path, "expected a JSON object");
            return;
        }

        var properties = ReadObject(element, path, TriggerKeys, errors);

        if (!properties.TryGetValue("hotkey", out var hotkeyElement))
        {
            Add(errors, $"{path}.hotkey", "is required");
        }
        else if (hotkeyElement.ValueKind != JsonValueKind.String)
        {
            Add(errors, $"{path}.hotkey", "expected a string");
        }
        else
        {
            var hotkey = hotkeyElement.GetString();
            if (ConfigValidationRules.ValidateHotkey(hotkey, $"{path}.hotkey", errors, out var combo))
            {
                var canonical = combo.Canonical;
                if (seenHotkeys.TryGetValue(canonical, out var first))
                {
                    Add(
                        errors,
                        $"{path}.hotkey",
                        $"duplicate hotkey '{hotkey}' (first used at $.triggers[{first}].hotkey)");
                }
                else
                {
                    seenHotkeys.Add(canonical, index);
                }
            }
        }

        if (!properties.TryGetValue("action", out var actionElement))
        {
            Add(errors, $"{path}.action", "is required");
        }
        else if (actionElement.ValueKind != JsonValueKind.String)
        {
            Add(errors, $"{path}.action", "expected a string");
        }
        else
        {
            ConfigValidationRules.ValidateTriggerActionReference(
                actionElement.GetString(),
                $"{path}.action",
                knownIds,
                errors);
        }
    }

    private static void ValidateDeviceSelector(JsonElement element, string path, List<ConfigError> errors)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            Add(errors, path, "expected a string");
            return;
        }

        var text = element.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            Add(errors, path, $"must be '{ConfigActionCatalog.AutoDevice}' or a device name");
            return;
        }

        if (text.Length > ConfigActionCatalog.MaxDeviceNameLength)
        {
            Add(errors, path, $"must be at most {ConfigActionCatalog.MaxDeviceNameLength} characters");
            return;
        }

        if (!string.Equals(text, text.Trim(), StringComparison.Ordinal))
        {
            Add(errors, path, "must not have leading or trailing whitespace");
            return;
        }

        if (text.Any(char.IsControl))
        {
            Add(errors, path, "must not contain control characters");
        }
    }

    private static void ValidateAbsolutePath(
        JsonElement element,
        string path,
        string label,
        List<ConfigError> errors)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            Add(errors, path, "expected a string");
            return;
        }

        ConfigValidationRules.ValidateAbsolutePathText(element.GetString(), path, label, errors);
    }

    private static void ValidateArguments(JsonElement element, string path, List<ConfigError> errors)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            Add(errors, path, "expected an array");
            return;
        }

        if (element.GetArrayLength() > ConfigValidationRules.MaxArgumentCount)
        {
            Add(errors, path, $"must contain at most {ConfigValidationRules.MaxArgumentCount} arguments");
            return;
        }

        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            ConfigValidationRules.ValidateArgumentText(
                item.ValueKind == JsonValueKind.String ? item.GetString() : null,
                $"{path}[{index}]",
                errors);
            index++;
        }
    }

    private static void ValidateNamedValue<TEnum>(JsonElement element, string path, List<ConfigError> errors)
        where TEnum : struct, Enum
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            Add(errors, path, "expected a string");
            return;
        }

        if (!TryParseNamed<TEnum>(element.GetString(), out _))
        {
            Add(errors, path, $"must be one of: {DescribeNames<TEnum>()}");
        }
    }

    private static bool TryParseNamed<TEnum>(string? text, out TEnum value)
        where TEnum : struct, Enum
    {
        value = default;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var name in Enum.GetNames<TEnum>())
        {
            if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase))
            {
                value = Enum.Parse<TEnum>(name);
                return true;
            }
        }

        return false;
    }

    private static string DescribeNames<TEnum>()
        where TEnum : struct, Enum =>
        string.Join(", ", Enum.GetNames<TEnum>().Select(name => name.ToLowerInvariant()));

    private static void RejectField(
        Dictionary<string, JsonElement> properties,
        string path,
        string field,
        string typeName,
        List<ConfigError> errors)
    {
        if (properties.ContainsKey(field))
        {
            Add(errors, $"{path}.{field}", $"is not allowed for action type '{typeName}'");
        }
    }

    private static Dictionary<string, JsonElement> ReadObject(
        JsonElement element,
        string path,
        IReadOnlySet<string> allowedKeys,
        List<ConfigError> errors)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (element.ValueKind != JsonValueKind.Object)
        {
            Add(errors, path, "expected a JSON object");
            return result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            var propertyPath = $"{path}.{property.Name}";
            if (!seen.Add(property.Name))
            {
                Add(errors, propertyPath, $"duplicate property '{property.Name}'");
                continue;
            }

            if (!allowedKeys.Contains(property.Name))
            {
                Add(errors, propertyPath, $"unknown property '{property.Name}'");
                continue;
            }

            result.Add(property.Name, property.Value);
        }

        return result;
    }

    private static IReadOnlySet<string> Keys(params string[] names) =>
        new HashSet<string>(names, StringComparer.Ordinal);

    private static void Add(List<ConfigError> errors, string path, string message) =>
        errors.Add(new ConfigError(path, message));
}
