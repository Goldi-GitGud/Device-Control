using System.Text;
using System.Text.Json;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Core.Tests.Config;

public sealed class ConfigLoaderTests
{
    [Fact]
    public void Parse_MinimalDocument_AppliesDefaults()
    {
        var result = ConfigLoader.Parse("""{ "schemaVersion": 1 }""");

        Assert.True(result.IsSuccess, Describe(result));
        var config = result.Config!;
        Assert.Equal(ConfigDocument.CurrentSchemaVersion, config.SchemaVersion);
        Assert.Equal(ConfigLogLevel.Info, config.Settings.Logging.Level);
        Assert.False(config.Settings.Autostart);
        Assert.Equal(ConfigPanic.DefaultIncludes.ToArray(), config.Settings.Panic.Includes.ToArray());
        Assert.Empty(config.Actions);
        Assert.Empty(config.Triggers);
    }

    [Fact]
    public void Parse_InvalidJson_ReportsPositionWithoutExceptionText()
    {
        var result = ConfigLoader.Parse("{ \"schemaVersion\": 1, ");

        Assert.False(result.IsSuccess);
        Assert.Null(result.Config);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$", error.Path);
        Assert.StartsWith("invalid JSON at line ", error.Message);
        Assert.Contains("column", error.Message);
        Assert.DoesNotContain("JsonException", error.Message);
        Assert.DoesNotContain("System.Text.Json", error.Message);
    }

    [Fact]
    public void Parse_UnknownKeys_ReportsEveryPath()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "extra": true,
              "settings": { "autostart": false, "mystery": 1 },
              "actions": [
                { "id": "mic.off", "type": "device", "device": "auto", "colour": "red" }
              ],
              "triggers": [
                { "hotkey": "Ctrl+Alt+M", "action": "mic.toggle", "note": "x" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        Assert.Equal(
            new[] { "$.extra", "$.settings.mystery", "$.actions[0].colour", "$.triggers[0].note" },
            result.Errors.Select(error => error.Path).ToArray());
        Assert.All(result.Errors, error => Assert.StartsWith("unknown property", error.Message));
    }

    [Fact]
    public void Parse_DuplicateProperty_IsRejected()
    {
        var result = ConfigLoader.Parse("""{ "schemaVersion": 1, "schemaVersion": 1 }""");

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.schemaVersion", error.Path);
        Assert.Contains("duplicate property", error.Message);
    }

    [Fact]
    public void Parse_MissingRequiredFields_ReportsAllOfThem()
    {
        const string json = """
            {
              "actions": [
                { "id": "launch.x", "type": "launch" },
                { "type": "audio" }
              ],
              "triggers": [
                { "hotkey": "Ctrl+Alt+M" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        Assert.Equal(
            new[]
            {
                "$.schemaVersion",
                "$.actions[0].executable",
                "$.actions[1].id",
                "$.actions[1].file",
                "$.triggers[0].action",
            },
            result.Errors.Select(error => error.Path).ToArray());
        Assert.All(result.Errors, error => Assert.Contains("is required", error.Message));
    }

    [Fact]
    public void Parse_DuplicateActionIds_AreRejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "actions": [
                { "id": "mic.off", "type": "device", "device": "auto" },
                { "id": "mic.off", "type": "device", "device": "auto" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.actions[1].id", error.Path);
        Assert.Contains("duplicate action id 'mic.off'", error.Message);
        Assert.Contains("$.actions[0].id", error.Message);
    }

    [Fact]
    public void Parse_DuplicateTriggers_AreDetectedRegardlessOfCaseAndOrder()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "triggers": [
                { "hotkey": "Ctrl+Alt+M", "action": "mic.toggle" },
                { "hotkey": "alt+ctrl+m", "action": "camera.toggle" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.triggers[1].hotkey", error.Path);
        Assert.Contains("duplicate hotkey", error.Message);
    }

    [Fact]
    public void Parse_TriggerPointingAtUnknownAction_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "triggers": [
                { "hotkey": "Ctrl+Alt+M", "action": "mic.dance" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.triggers[0].action", error.Path);
        Assert.Contains("unknown action id 'mic.dance'", error.Message);
    }

    [Fact]
    public void Parse_UserActionReusingBuiltInId_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "actions": [
                {
                  "id": "mic.off",
                  "type": "launch",
                  "executable": "C:\\Windows\\System32\\notepad.exe"
                }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.actions[0].id", error.Path);
        Assert.Contains("reserved for a built-in action", error.Message);
    }

    [Fact]
    public void Parse_DeviceActionWithUnknownBuiltInId_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "actions": [
                { "id": "mic.dance", "type": "device", "device": "auto" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.actions[0].id", error.Path);
        Assert.Contains("is not a built-in device action", error.Message);
    }

    [Fact]
    public void Parse_PanicActionWithUnknownId_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "actions": [
                { "id": "panic.custom", "type": "panic" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.actions[0].id", error.Path);
        Assert.Contains("panic actions must use 'panic.all' or 'panic.restore'", error.Message);
    }

    [Fact]
    public void Parse_PanicRestoreActionAndTrigger_LoadsCleanly()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "actions": [
                { "id": "panic.restore", "type": "panic" }
              ],
              "triggers": [
                { "hotkey": "Ctrl+Alt+Shift+R", "action": "panic.restore" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.True(result.IsSuccess);
        var action = Assert.Single(result.Config!.Actions);
        Assert.Equal(ConfigActionCatalog.PanicRestore, action.Id);
        Assert.Equal(ConfigActionType.Panic, action.Type);
        var trigger = Assert.Single(result.Config.Triggers);
        Assert.Equal(ConfigActionCatalog.PanicRestore, trigger.Action);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" micropad ")]
    [InlineData("mic\0id")]
    public void Parse_InvalidDeviceSelector_IsRejected(string selector)
    {
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            actions = new[] { new { id = "mic.off", type = "device", device = selector } },
        });

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.actions[0].device", error.Path);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Theory]
    [InlineData(@"USB\VID_1234&PID_5678\0001")]
    [InlineData("{4d36e96c-e325-11ce-bfc1-08002be10318}")]
    [InlineData("Studio USB Mic")]
    [InlineData("obs-virtualcam")]
    public void Parse_ValidDeviceSelectors_AcceptWindowsInstanceIdsGuidsAndNames(string selector)
    {
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            actions = new[] { new { id = "camera.off", type = "device", device = selector } },
        });

        var result = ConfigLoader.Parse(json);

        Assert.True(result.IsSuccess, Describe(result));
        var action = Assert.Single(result.Config!.Actions);
        Assert.Equal(selector, action.Device);
    }

    [Fact]
    public void Parse_DeviceTargets_RoundTripsValidSelectorsAndRejectsUnknownFamily()
    {
        const string validJson = """
            {
              "schemaVersion": 1,
              "settings": {
                "deviceTargets": {
                  "mic": "{0.0.1.00000000}.{11111111-2222-3333-4444-555555555555}",
                  "camera": "USB\\VID_046D&PID_085E\\0001",
                  "virtualCamera": "obs-virtualcam",
                  "wifi": "{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}"
                }
              }
            }
            """;

        var parsed = ConfigLoader.Parse(validJson);
        Assert.True(parsed.IsSuccess, Describe(parsed));
        var targets = parsed.Config!.Settings.EffectiveDeviceTargets();
        Assert.Equal("{0.0.1.00000000}.{11111111-2222-3333-4444-555555555555}", targets.ForFamily(ConfigDeviceKind.Microphone));
        Assert.Equal(@"USB\VID_046D&PID_085E\0001", targets.ForFamily(ConfigDeviceKind.Camera));
        Assert.Equal("obs-virtualcam", targets.ForActionId(ConfigActionCatalog.VirtualCameraOff));
        Assert.Null(targets.ForFamily(ConfigDeviceKind.Bluetooth));

        const string invalidJson = """
            {
              "schemaVersion": 1,
              "settings": {
                "deviceTargets": {
                  "scanner": "foo"
                }
              }
            }
            """;

        var bad = ConfigLoader.Parse(invalidJson);
        Assert.False(bad.IsSuccess);
        Assert.Contains(bad.Errors, e => e.Path == "$.settings.deviceTargets.scanner");
    }

    [Fact]
    public void Parse_DeviceSelectorLongerThanLimit_IsRejected()
    {
        var selector = new string('a', ConfigActionCatalog.MaxDeviceNameLength + 1);
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            actions = new[] { new { id = "mic.off", type = "device", device = selector } },
        });

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.actions[0].device", error.Path);
        Assert.Contains("at most 512 characters", error.Message);
    }

    [Fact]
    public void Parse_LaunchWithRelativeExecutable_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "actions": [
                { "id": "launch.notepad", "type": "launch", "executable": "notepad.exe" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.actions[0].executable", error.Path);
        Assert.Contains("absolute path", error.Message);
    }

    [Fact]
    public void Parse_AudioWithRelativeFile_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "actions": [
                { "id": "audio.alert", "type": "audio", "file": "alert.wav" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.actions[0].file", error.Path);
        Assert.Contains("absolute path", error.Message);
    }

    [Fact]
    public void Parse_InvalidAndDuplicatePanicCategories_AreReported()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "settings": {
                "panic": { "includes": ["mic", "ports", "MIC"] }
              }
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        Assert.Equal(
            new[] { "$.settings.panic.includes[1]", "$.settings.panic.includes[2]" },
            result.Errors.Select(error => error.Path).ToArray());
        Assert.Contains("unknown panic category 'ports'", result.Errors[0].Message);
        Assert.Contains("duplicate panic category 'mic'", result.Errors[1].Message);
    }

    [Fact]
    public void Parse_FieldsNotValidForActionType_AreRejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "actions": [
                {
                  "id": "mic.off",
                  "type": "device",
                  "device": "auto",
                  "executable": "C:\\Windows\\System32\\notepad.exe"
                },
                {
                  "id": "audio.alert",
                  "type": "audio",
                  "file": "C:\\Windows\\Media\\alert.wav",
                  "device": "auto"
                }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        Assert.Equal(
            new[] { "$.actions[0].executable", "$.actions[1].device" },
            result.Errors.Select(error => error.Path).ToArray());
        Assert.All(result.Errors, error => Assert.Contains("is not allowed for action type", error.Message));
    }

    [Theory]
    [InlineData("{ \"schemaVersion\": 2 }", "unsupported schema version 2")]
    [InlineData("{ \"schemaVersion\": \"1\" }", "expected an integer")]
    public void Parse_InvalidSchemaVersion_IsRejected(string json, string expectedMessage)
    {
        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.schemaVersion", error.Path);
        Assert.Contains(expectedMessage, error.Message);
    }

    [Fact]
    public void Parse_UnknownLogLevel_ListsAllowedValues()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "settings": { "logging": { "level": "verbose" } }
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.settings.logging.level", error.Path);
        Assert.Contains("must be one of: trace, debug, info, warn, error, off", error.Message);
    }

    [Fact]
    public void Parse_BuiltInActionWithoutDeclaration_IsUsableInTrigger()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "triggers": [
                { "hotkey": "Ctrl+Alt+M", "action": "mic.toggle" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.True(result.IsSuccess, Describe(result));
        Assert.Single(result.Config!.Triggers);
    }

    [Fact]
    public void Parse_DeclaredDeviceAction_KeepsDeviceSelectorAndDefaultsToAuto()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "actions": [
                { "id": "mic.off", "type": "device", "device": "Studio Microphone" },
                { "id": "camera.off", "type": "device" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.True(result.IsSuccess, Describe(result));
        var actions = result.Config!.Actions;
        Assert.Equal("Studio Microphone", actions[0].Device);
        Assert.Equal(ConfigActionCatalog.AutoDevice, actions[1].Device);
    }

    [Fact]
    public void Parse_PanicAction_IsAccepted()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "actions": [
                { "id": "panic.all", "type": "panic" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.True(result.IsSuccess, Describe(result));
        Assert.Equal(ConfigActionType.Panic, result.Config!.Actions[0].Type);
    }

    [Fact]
    public void Parse_EnumValues_AreCaseInsensitive()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "settings": { "logging": { "level": "DEBUG" } },
              "actions": [
                { "id": "mic.off", "type": "DEVICE" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.True(result.IsSuccess, Describe(result));
        var config = result.Config!;
        Assert.Equal(ConfigLogLevel.Debug, config.Settings.Logging.Level);
        Assert.Equal(ConfigActionType.Device, config.Actions[0].Type);
    }

    [Theory]
    [InlineData("{ \"schemaVersion\": 1, \"actions\": 5 }", "$.actions", "expected an array")]
    [InlineData("{ \"schemaVersion\": 1, \"actions\": [ 5 ] }", "$.actions[0]", "expected a JSON object")]
    [InlineData("{ \"schemaVersion\": 1, \"triggers\": [ null ] }", "$.triggers[0]", "expected a JSON object")]
    [InlineData("{ \"schemaVersion\": 1, \"settings\": [] }", "$.settings", "expected a JSON object")]
    public void Parse_WrongContainerShape_ReportsExactPath(string json, string path, string expectedMessage)
    {
        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal(path, error.Path);
        Assert.Contains(expectedMessage, error.Message);
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1, "actions": [ { "id": "\ud800x", "type": "device", "device": "auto" } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "triggers": [ { "hotkey": "Ctrl+Alt+\udc00", "action": "mic.off" } ] }""")]
    public void Parse_InvalidUtf16Surrogate_ReturnsErrorInsteadOfThrowing(string json)
    {
        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Config);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$", error.Path);
        Assert.Contains("invalid UTF-16", error.Message);
    }

    [Fact]
    public void LoadFile_NonUtf8Bytes_ReturnsDecodeErrorInsteadOfACorruptConfig()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "config.json");
        var bytes = Encoding.UTF8
            .GetBytes("""{ "schemaVersion": 1, "actions": [ { "id": "launch.cafe", "type": "launch", "executable": "C:\\Tools\\caf""")
            .Concat(new byte[] { 0xE9 })
            .Concat(Encoding.UTF8.GetBytes(""".exe" } ] }"""))
            .ToArray();
        File.WriteAllBytes(path, bytes);

        var result = ConfigLoader.LoadFile(path);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Config);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$", error.Path);
        Assert.Contains("not valid UTF-8", error.Message);
        Assert.Contains(path, error.Message);
    }

    [Fact]
    public void Parse_TextStartingWithAByteOrderMark_IsAccepted()
    {
        var result = ConfigLoader.Parse("\uFEFF{ \"schemaVersion\": 1 }");

        Assert.True(result.IsSuccess, Describe(result));
        Assert.Equal(ConfigDocument.CurrentSchemaVersion, result.Config!.SchemaVersion);
    }

    [Theory]
    [InlineData("C:foo.exe")]
    [InlineData("\\foo.exe")]
    [InlineData("C:\\dir\\")]
    [InlineData("\\\\.\\C:\\a.exe")]
    [InlineData("\\\\?\\GLOBALROOT\\Device\\HarddiskVolumeShadowCopy1\\a.exe")]
    public void Parse_PathThatDoesNotNameAFullyQualifiedFile_IsRejected(string executable)
    {
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            actions = new[] { new { id = "launch.x", type = "launch", executable } },
        });

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.actions[0].executable", error.Path);
        Assert.Contains("executable", error.Message);
    }

    [Theory]
    [InlineData("C:\\a.exe")]
    [InlineData("\\\\server\\share\\a.exe")]
    [InlineData("\\\\?\\C:\\a.exe")]
    public void Parse_FullyQualifiedFilePath_IsAccepted(string executable)
    {
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            actions = new[] { new { id = "launch.x", type = "launch", executable } },
        });

        var result = ConfigLoader.Parse(json);

        Assert.True(result.IsSuccess, Describe(result));
        Assert.Equal(executable, result.Config!.Actions[0].Executable);
    }

    [Theory]
    [InlineData("M")]
    [InlineData("Ctrl+Banana")]
    [InlineData("Ctrl+Ctrl+M")]
    public void Parse_UnparseableHotkey_IsRejectedAtTheHotkeyField(string hotkey)
    {
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            triggers = new[] { new { hotkey, action = "mic.toggle" } },
        });

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.triggers[0].hotkey", error.Path);
        Assert.Contains("hotkey", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Ctrl+Alt+M")]
    [InlineData("Alt+F13")]
    [InlineData("Ctrl+Shift+F24")]
    [InlineData("ctrl+alt+m")]
    public void Parse_ParseableHotkey_IsAccepted(string hotkey)
    {
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            triggers = new[] { new { hotkey, action = "mic.toggle" } },
        });

        var result = ConfigLoader.Parse(json);

        Assert.True(result.IsSuccess, Describe(result));
        Assert.Single(result.Config!.Triggers);
    }

    [Fact]
    public void Parse_CaseVariantHotkeys_AreDeduplicatedByCanonicalForm()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "triggers": [
                { "hotkey": "ctrl+alt+m", "action": "mic.toggle" },
                { "hotkey": "CTRL+ALT+M", "action": "camera.toggle" }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.triggers[1].hotkey", error.Path);
        Assert.Contains("duplicate hotkey", error.Message);
    }

    [Fact]
    public void Parse_NullArguments_MeansNoArguments()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "actions": [
                {
                  "id": "launch.x",
                  "type": "launch",
                  "executable": "C:\\a.exe",
                  "arguments": null
                }
              ]
            }
            """;

        var result = ConfigLoader.Parse(json);

        Assert.True(result.IsSuccess, Describe(result));
        Assert.Null(result.Config!.Actions[0].Arguments);
    }

    [Fact]
    public void Parse_TooManyArguments_IsRejected()
    {
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            actions = new[]
            {
                new
                {
                    id = "launch.x",
                    type = "launch",
                    executable = "C:\\a.exe",
                    arguments = Enumerable.Repeat("--flag", 65).ToArray(),
                },
            },
        });

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.actions[0].arguments", error.Path);
        Assert.Contains("at most 64 arguments", error.Message);
    }

    [Fact]
    public void Parse_OverlongArgument_IsRejected()
    {
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            actions = new[]
            {
                new
                {
                    id = "launch.x",
                    type = "launch",
                    executable = "C:\\a.exe",
                    arguments = new[] { new string('a', 9000) },
                },
            },
        });

        var result = ConfigLoader.Parse(json);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$.actions[0].arguments[0]", error.Path);
        Assert.Contains("at most 8192 characters", error.Message);
    }

    [Fact]
    public void LoadFile_MissingFile_ReturnsDocumentError()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "device-control-missing-" + Guid.NewGuid().ToString("N") + ".json");

        var result = ConfigLoader.LoadFile(path);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$", error.Path);
        Assert.Contains("not found", error.Message);
        Assert.DoesNotContain("FileNotFoundException", error.Message);
    }

    [Fact]
    public void LoadFile_EmptyPath_ReturnsDocumentError()
    {
        var result = ConfigLoader.LoadFile(" ");

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$", error.Path);
        Assert.Contains("path is required", error.Message);
    }

    [Fact]
    public void Parse_PersistenceDefaultsToAllAutoRestore_AndCustomFlagsRoundTrip()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "settings": {
                "persistence": {
                  "mic": { "stayOffOnCleanExit": true, "stayOffAfterCrashOrReboot": false },
                  "camera": { "stayOffOnCleanExit": true, "stayOffAfterCrashOrReboot": true }
                }
              }
            }
            """;

        var parsed = ConfigLoader.Parse(json);
        Assert.True(parsed.IsSuccess, Describe(parsed));

        var persistence = parsed.Config!.Settings.EffectivePersistence();
        Assert.True(persistence.Mic.StayOffOnCleanExit);
        Assert.False(persistence.Mic.StayOffAfterCrashOrReboot);
        Assert.True(persistence.Camera.StayOffOnCleanExit);
        Assert.True(persistence.Camera.StayOffAfterCrashOrReboot);
        Assert.False(persistence.Wifi.HasAnyPersistence);
        Assert.False(persistence.Ethernet.HasAnyPersistence);
        Assert.False(persistence.Bluetooth.HasAnyPersistence);
    }

    [Fact]
    public void Parse_Persistence_RejectsUnknownFamilyAndNonBooleanFlags()
    {
        const string unknownFamily = """
            {
              "schemaVersion": 1,
              "settings": {
                "persistence": {
                  "printer": { "stayOffOnCleanExit": true }
                }
              }
            }
            """;

        var unknownResult = ConfigLoader.Parse(unknownFamily);
        Assert.False(unknownResult.IsSuccess);
        Assert.Contains(unknownResult.Errors, e => e.Path == "$.settings.persistence.printer");

        const string badFlag = """
            {
              "schemaVersion": 1,
              "settings": {
                "persistence": {
                  "camera": { "stayOffAfterCrashOrReboot": "yes" }
                }
              }
            }
            """;

        var badFlagResult = ConfigLoader.Parse(badFlag);
        Assert.False(badFlagResult.IsSuccess);
        Assert.Contains(badFlagResult.Errors, e => e.Path == "$.settings.persistence.camera.stayOffAfterCrashOrReboot");
    }

    [Fact]
    public void Parse_LaunchDocumentOrFolderTargetWithArguments_IsRejected()
    {
        const string pdfWithArgs = """
            {
              "schemaVersion": 1,
              "actions": [
                {
                  "id": "launch.manual",
                  "type": "launch",
                  "executable": "C:\\Docs\\manual.pdf",
                  "arguments": ["--page=2"]
                }
              ]
            }
            """;

        var pdfResult = ConfigLoader.Parse(pdfWithArgs);
        Assert.False(pdfResult.IsSuccess);
        var pdfError = Assert.Single(pdfResult.Errors);
        Assert.Equal("$.actions[0].arguments", pdfError.Path);
        Assert.Contains(".exe and .ps1", pdfError.Message, StringComparison.Ordinal);

        const string folderWithArgs = """
            {
              "schemaVersion": 1,
              "actions": [
                {
                  "id": "launch.folder",
                  "type": "launch",
                  "executable": "C:\\Tools\\Scripts",
                  "arguments": ["--flag"]
                }
              ]
            }
            """;

        var folderResult = ConfigLoader.Parse(folderWithArgs);
        Assert.False(folderResult.IsSuccess);
        var folderError = Assert.Single(folderResult.Errors);
        Assert.Equal("$.actions[0].arguments", folderError.Path);

        const string pdfWithoutArgs = """
            {
              "schemaVersion": 1,
              "actions": [
                {
                  "id": "launch.manual",
                  "type": "launch",
                  "executable": "C:\\Docs\\manual.pdf",
                  "arguments": []
                },
                {
                  "id": "launch.script",
                  "type": "launch",
                  "executable": "C:\\Tools\\run.ps1",
                  "arguments": ["-NoProfile"]
                },
                {
                  "id": "launch.app",
                  "type": "launch",
                  "executable": "C:\\Windows\\System32\\notepad.exe",
                  "arguments": ["--flag"]
                }
              ]
            }
            """;

        var validResult = ConfigLoader.Parse(pdfWithoutArgs);
        Assert.True(validResult.IsSuccess, Describe(validResult));
    }

    private static string Describe(ConfigLoadResult result) =>
        string.Join(Environment.NewLine, result.Errors.Select(error => error.ToString()));

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "device-control-core-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort cleanup.
            }
            catch (UnauthorizedAccessException)
            {
                // Best effort cleanup.
            }
        }
    }
}
