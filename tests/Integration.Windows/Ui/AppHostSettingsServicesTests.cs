using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Ui;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;
using DeviceControl.Integration.Windows.Tray;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui;

public sealed class AppHostSettingsServicesTests
{
    [Fact]
    public async Task SaveAndReload_WritesConfigWithBackupAndReloadsRealAppHost()
    {
        using var temp = new TempUiDirectory("apphost-save");
        var configPath = temp.PathFor("config.json");
        var initialJson = """
            {
              "schemaVersion": 1,
              "settings": {
                "autostart": false,
                "logging": { "level": "info" },
                "panic": { "includes": ["mic", "camera"] }
              },
              "actions": [],
              "triggers": [
                { "hotkey": "Ctrl+Alt+M", "action": "mic.toggle" }
              ]
            }
            """;
        File.WriteAllText(configPath, initialJson);

        Assert.True(HotkeyParser.TryParse("Ctrl+Alt+C", out var conflictCombo, out _));
        var hotkeys = new FakeHotkeyProvider
        {
            Conflicts = new[]
            {
                new HotkeyConflict(
                    conflictCombo,
                    1409,
                    "Ctrl+Alt+C is already registered by another app."),
            },
        };
        var notifications = new RecordingNotificationSink();
        using var dispatcher = new ActionDispatcher();
        using var host = new AppHost(
            configPath,
            hotkeys,
            dispatcher,
            notifications,
            enableRecovery: false,
            logDirectory: temp.PathFor("logs"));

        var micHandler = new RecordingActionHandler(ActionHandlerResult.Ok(verifiedState: "muted"));
        host.RegisterHandlers(registry => registry.Register("mic.toggle", micHandler));

        var startResult = host.Start();
        Assert.True(startResult.Success);

        var services = new AppHostSettingsServices(
            host,
            (actionId, trigger, ct) => dispatcher.EnqueueAsync(
                new ActionRequest
                {
                    ActionId = actionId,
                    DeviceKey = AppHost.DeviceKeyFor(actionId),
                    Layer = AppHost.LayerFor(actionId),
                    Trigger = trigger,
                    Handler = micHandler,
                },
                ct),
            hotkeys,
            appLogDirectory: temp.PathFor("applogs"),
            serviceLogDirectory: temp.PathFor("servicelogs"));

        var loaded = services.LoadConfig();
        Assert.True(loaded.IsSuccess);

        var updated = loaded.Config! with
        {
            Triggers = new[]
            {
                new ConfigTrigger { Hotkey = "Ctrl+Alt+C", Action = "camera.toggle" },
            },
        };

        var validation = services.ValidateConfig(updated);
        Assert.True(validation.IsSuccess);

        var outcome = services.SaveAndReload(updated);

        Assert.True(outcome.IsSuccess);
        Assert.NotNull(outcome.ReloadResult);
        Assert.True(File.Exists(configPath + ".bak"));
        Assert.Single(outcome.Warnings);
        Assert.Contains("Ctrl+Alt+C", outcome.Warnings[0], StringComparison.Ordinal);
        Assert.NotNull(host.Config);
        Assert.Single(host.Config!.Triggers);
        Assert.Equal("camera.toggle", host.Config.Triggers[0].Action);
        Assert.Single(hotkeys.Bindings);
        Assert.Equal("camera.toggle", hotkeys.Bindings[0].ActionId);

        var actionResult = await services.RunActionAsync("mic.toggle", "ui", CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, actionResult.Status);

        var restoreOutcome = await services.RestoreAllAsync(CancellationToken.None);
        Assert.False(restoreOutcome.Answered);
    }

    [Fact]
    public void ValidateConfig_HandlesUnsupportedEnumValuesWithoutThrowing()
    {
        var invalidDraft = new ConfigDocument
        {
            Settings = new ConfigSettings
            {
                Logging = new ConfigLogging { Level = (ConfigLogLevel)999 },
            },
        };

        var result = SettingsDocumentValidation.Validate(invalidDraft);

        Assert.False(result.IsSuccess);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void SaveAndReload_WhenDraftIsInvalid_DoesNotModifyDiskOrCallReload()
    {
        using var temp = new TempUiDirectory("apphost-invalid");
        var configPath = temp.PathFor("config.json");
        var original = """
            {
              "schemaVersion": 1,
              "triggers": [
                { "hotkey": "Ctrl+Alt+M", "action": "mic.toggle" }
              ]
            }
            """;
        File.WriteAllText(configPath, original);

        var hotkeys = new FakeHotkeyProvider();
        var notifications = new RecordingNotificationSink();
        using var dispatcher = new ActionDispatcher();
        using var host = new AppHost(configPath, hotkeys, dispatcher, notifications, enableRecovery: false, logDirectory: temp.PathFor("logs"));
        host.Start();

        var services = new AppHostSettingsServices(
            host,
            (_, _, _) => Task.FromResult(new ActionResult
            {
                ActionId = "mic.toggle",
                DeviceKey = "mic",
                Layer = ActionLayer.UserSession,
                Status = ActionStatus.Ok,
                Mechanism = "test",
                Duration = TimeSpan.Zero,
            }),
            hotkeys);

        var invalidDraft = new ConfigDocument
        {
            Triggers = new[] { new ConfigTrigger { Hotkey = "BadKey", Action = "mic.toggle" } },
        };

        var outcome = services.SaveAndReload(invalidDraft);

        Assert.False(outcome.IsSuccess);
        Assert.NotEmpty(outcome.ValidationErrors);
        Assert.Null(outcome.ReloadResult);
        Assert.False(File.Exists(configPath + ".bak"));
        Assert.Equal(original, File.ReadAllText(configPath));
        Assert.Equal("mic.toggle", host.Config!.Triggers[0].Action);
    }

    [Fact]
    public void SaveAndReload_WhenConfigFileIsReadOnly_ReturnsSaveFailedWithErrors()
    {
        using var temp = new TempUiDirectory("apphost-readonly");
        var configPath = temp.PathFor("config.json");
        File.WriteAllText(configPath, "{\"schemaVersion\":1}");

        var hotkeys = new FakeHotkeyProvider();
        var notifications = new RecordingNotificationSink();
        using var dispatcher = new ActionDispatcher();
        using var host = new AppHost(configPath, hotkeys, dispatcher, notifications, enableRecovery: false, logDirectory: temp.PathFor("logs"));
        host.Start();

        File.SetAttributes(configPath, FileAttributes.ReadOnly);
        try
        {
            var services = new AppHostSettingsServices(
                host,
                (_, _, _) => Task.FromResult(new ActionResult
                {
                    ActionId = "mic.toggle",
                    DeviceKey = "mic",
                    Layer = ActionLayer.UserSession,
                    Status = ActionStatus.Ok,
                    Mechanism = "test",
                    Duration = TimeSpan.Zero,
                }),
                hotkeys);

            var outcome = services.SaveAndReload(new ConfigDocument());

            Assert.False(outcome.IsSuccess);
            Assert.NotEmpty(outcome.ValidationErrors);
            Assert.False(string.IsNullOrWhiteSpace(outcome.ErrorMessage));
        }
        finally
        {
            File.SetAttributes(configPath, FileAttributes.Normal);
        }
    }
}
