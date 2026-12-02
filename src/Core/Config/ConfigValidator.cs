using System.Text.Json;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Config;

internal static class ConfigValidator
{
    private const string RootPath = "$";
    private const int MaxPathLength = 1024;
    private const int MaxArgumentCount = 64;
    private const int MaxArgumentLength = 8192;

    private static readonly string ActionIdRule =
        $"must be 1-{ConfigActionCatalog.MaxActionIdLength} characters using lowercase letters, digits, '.', '_' or '-', starting with a letter or digit";

    private static readonly IReadOnlySet<string> RootKeys =
        Keys("schemaVersion", "settings", "actions", "triggers");

    private static readonly IReadOnlySet<string> SettingsKeys =
        Keys("logging", "autostart", "panic");

    private static readonly IReadOnlySet<string> LoggingKeys = Keys("level");

    private static readonly IReadOnlySet<string> PanicKeys = Keys("includes");

    private static readonly IReadOnlySet<string> ActionKeys =
        Keys("id", "type", "device", "executable", "arguments", "file");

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
            idIsValid = ValidateActionId(id, idPath, errors);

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
                    && !ConfigActionCatalog.IsScreenAction(id)
                    && !ConfigActionCatalog.IsObsAction(id))
                {
                    Add(
                        errors,
                        idPath,
                        $"'{id}' is not a built-in device action (expected one of: {string.Join(", ", ConfigActionCatalog.DeviceActionIds)}, {string.Join(", ", ConfigActionCatalog.ScreenActionIds)}, {string.Join(", ", ConfigActionCatalog.ObsActionIds)})");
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

                if (!properties.TryGetValue("executable", out var executable))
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
            if (ValidateHotkey(hotkey, $"{path}.hotkey", errors, out var combo))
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
            var actionId = actionElement.GetString();
            if (string.IsNullOrWhiteSpace(actionId))
            {
                Add(errors, $"{path}.action", "must not be empty");
            }
            else if (!string.Equals(actionId, actionId.Trim(), StringComparison.Ordinal))
            {
                Add(errors, $"{path}.action", "must not have leading or trailing whitespace");
            }
            else if (!knownIds.Contains(actionId))
            {
                Add(errors, $"{path}.action", $"unknown action id '{actionId}'");
            }
        }
    }

    private static bool ValidateActionId(string? id, string path, List<ConfigError> errors)
    {
        if (string.IsNullOrEmpty(id) || id.Length > ConfigActionCatalog.MaxActionIdLength)
        {
            Add(errors, path, ActionIdRule);
            return false;
        }

        if (!IsLowerAsciiLetterOrDigit(id[0]))
        {
            Add(errors, path, ActionIdRule);
            return false;
        }

        foreach (var character in id)
        {
            if (!IsLowerAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-'))
            {
                Add(errors, path, ActionIdRule);
                return false;
            }
        }

        return true;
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
            return;
        }

        if (text.IndexOfAny(new[] { '\\', '/', '{', '}' }) >= 0)
        {
            Add(
                errors,
                path,
                $"must be '{ConfigActionCatalog.AutoDevice}' or a device name without path or id characters");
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

        var text = element.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            Add(errors, path, "must not be empty");
            return;
        }

        if (text.Length > MaxPathLength)
        {
            Add(errors, path, $"must be at most {MaxPathLength} characters");
            return;
        }

        if (text.Any(char.IsControl))
        {
            Add(errors, path, "must not contain control characters");
            return;
        }

        if (!Path.IsPathFullyQualified(text))
        {
            // Rooted is not enough: "C:foo.exe" and "\foo.exe" resolve against the
            // current directory, which for an autostarted tray app is System32.
            Add(errors, path, $"{label} must be a fully qualified absolute path");
            return;
        }

        if (Path.EndsInDirectorySeparator(text))
        {
            Add(errors, path, $"{label} must name a file, not a directory");
            return;
        }

        if (IsDevicePath(text))
        {
            Add(errors, path, $"{label} must not be a device path");
        }
    }

    private static bool IsDevicePath(string path) =>
        path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
        path.StartsWith(@"\\?\GLOBALROOT", StringComparison.OrdinalIgnoreCase);

    private static void ValidateArguments(JsonElement element, string path, List<ConfigError> errors)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            Add(errors, path, "expected an array");
            return;
        }

        if (element.GetArrayLength() > MaxArgumentCount)
        {
            Add(errors, path, $"must contain at most {MaxArgumentCount} arguments");
            return;
        }

        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                Add(errors, $"{path}[{index}]", "expected a string");
            }
            else if (item.GetString() is { Length: > MaxArgumentLength } text)
            {
                Add(errors, $"{path}[{index}]", $"must be at most {MaxArgumentLength} characters (was {text.Length})");
            }

            index++;
        }
    }

    private static bool ValidateHotkey(
        string? hotkey,
        string path,
        List<ConfigError> errors,
        out HotkeyCombo combo)
    {
        // Delegate to the one parser the provider uses: validating characters here used to
        // accept "M", "Ctrl+Banana" and "Ctrl+Ctrl+M", which then registered nothing.
        if (HotkeyParser.TryParse(hotkey, out combo, out var message))
        {
            return true;
        }

        Add(errors, path, message);
        return false;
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

    private static bool IsLowerAsciiLetterOrDigit(char character) =>
        (character >= 'a' && character <= 'z') || (character >= '0' && character <= '9');

    private static IReadOnlySet<string> Keys(params string[] names) =>
        new HashSet<string>(names, StringComparer.Ordinal);

    private static void Add(List<ConfigError> errors, string path, string message) =>
        errors.Add(new ConfigError(path, message));
}
