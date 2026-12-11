using System.Drawing;
using System.Windows.Forms;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;
using DeviceControl.App.Windows.Ui;
using DeviceControl.App.Windows.Ui.FirstRun;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using DeviceControl.Integration.Windows.Tray;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui;

public sealed class SettingsWiringTests
{
    private const string ValidConfigJson = """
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

    [Fact]
    public async Task AppHostRunActionAsync_ExecutesRegisteredHandlerAndUpdatesStatusTracker()
    {
        using var temp = new TempUiDirectory("apphost-runaction");
        var configPath = temp.PathFor("config.json");
        File.WriteAllText(configPath, ValidConfigJson);

        var hotkeys = new FakeHotkeyProvider();
        var notifications = new RecordingNotificationSink();
        using var dispatcher = new ActionDispatcher();
        using var host = new AppHost(
            configPath,
            hotkeys,
            dispatcher,
            notifications,
            enableRecovery: false,
            logDirectory: temp.PathFor("logs"));

        var micHandler = new RecordingActionHandler(
            ActionHandlerResult.Ok(verifiedState: "muted", message: "Mic muted from UI"));
        host.RegisterHandlers(registry => registry.Register("mic.toggle", micHandler));

        var startResult = host.Start();
        Assert.True(startResult.Success);

        await Assert.ThrowsAsync<ArgumentException>(() => host.RunActionAsync(" ", AppHost.UiTrigger));
        await Assert.ThrowsAsync<ArgumentException>(() => host.RunActionAsync("mic.toggle", ""));

        var result = await host.RunActionAsync("mic.toggle", AppHost.UiTrigger);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("muted", result.VerifiedState);
        Assert.Equal(1, micHandler.CallCount);
        Assert.NotNull(micHandler.LastContext);
        Assert.Equal("mic.toggle", micHandler.LastContext!.ActionId);
        Assert.Equal("mic", micHandler.LastContext.DeviceKey);
        Assert.Equal(ActionLayer.L2Device, micHandler.LastContext.Layer);
        Assert.Equal(AppHost.UiTrigger, micHandler.LastContext.Trigger);

        var micStatus = host.StatusTracker.GetFamily(ConfigDeviceKind.Microphone);
        Assert.Equal("mic.toggle", micStatus.LastActionId);
        Assert.Equal(ActionStatus.Ok, micStatus.LastStatus);
        Assert.Equal("muted", micStatus.VerifiedState);

        var missing = await host.RunActionAsync("camera.toggle", AppHost.UiTrigger);
        Assert.Equal(ActionStatus.Failed, missing.Status);
        Assert.Contains("is not available", missing.Message, StringComparison.Ordinal);

        host.Shutdown();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => host.RunActionAsync("mic.toggle", AppHost.UiTrigger));
    }

    [Fact]
    public void SettingsFormCreateDefault_RegistersAllSixPagesNavigatesSavesAndDisposes()
    {
        StaTestRunner.Run(() =>
        {
            using var temp = new TempUiDirectory("settings-default");
            var configPath = temp.PathFor("config.json");
            File.WriteAllText(configPath, ValidConfigJson);

            var hotkeys = new FakeHotkeyProvider();
            var notifications = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher();
            using var host = new AppHost(
                configPath,
                hotkeys,
                dispatcher,
                notifications,
                enableRecovery: false,
                logDirectory: temp.PathFor("logs"));

            Assert.True(host.Start().Success);

            var services = new AppHostSettingsServices(
                host,
                host.RunActionAsync,
                hotkeys,
                appLogDirectory: temp.PathFor("applogs"),
                serviceLogDirectory: temp.PathFor("servicelogs"));

            using var form = SettingsForm.CreateDefault(
                services,
                confirmDiscard: (_, _) => false,
                themePath: temp.PathFor("theme.json"));
            Assert.Equal(new Size(860, 580), form.MinimumSize);
            Assert.Equal(new Size(1160, 760), form.ClientSize);

            var expectedOrder = new[] { "status", "shortcuts", "panic", "hardware", "logs", "service", "appearance" };
            Assert.Equal(expectedOrder, form.Controller.Pages.Select(p => p.PageId).ToArray());

            var pages = form.Controller.Pages.ToArray();
            form.Show();

            foreach (var pageId in expectedOrder)
            {
                Assert.True(form.SelectPage(pageId));
                Assert.Equal(pageId, form.Controller.ActivePage?.PageId);
            }

            var servicePage = Assert.IsType<ServiceSetupPage>(pages.Single(p => p.PageId == "service"));
            servicePage.AutostartChecked = true;
            Assert.True(form.Controller.HasUnsavedChanges);

            var outcome = form.TryApply();
            Assert.True(outcome.IsSuccess);
            Assert.False(form.Controller.HasUnsavedChanges);
            Assert.True(host.Config!.Settings.Autostart);
            Assert.True(File.Exists(configPath + ".bak"));

            form.Dispose();
            foreach (var page in pages)
            {
                Assert.True(page.View.IsDisposed);
            }
        });
    }

    [Fact]
    public void TrayApplicationContext_SettingsLifecycleReusesSingleWindowAndClosesDirtyOnShutdown()
    {
        StaTestRunner.Run(() =>
        {
            using var temp = new TempUiDirectory("tray-settings");
            var configPath = temp.PathFor("config.json");
            File.WriteAllText(configPath, ValidConfigJson);

            var guardName = "DeviceControl.UiWiringTest." + Guid.NewGuid().ToString("N");
            using var guard = new SingleInstanceGuard(guardName);
            Assert.True(guard.TryAcquire());

            var discardPromptCalls = 0;
            var factoryCalls = 0;

            using var tray = new TrayApplicationContext(
                new CommandLineOptions(configPath, Error: null, ShutdownRequested: false),
                guard,
                handlerProviders: null,
                settingsFormFactory: services =>
                {
                    factoryCalls++;
                    return SettingsForm.CreateDefault(
                        services,
                        confirmDiscard: (_, _) =>
                        {
                            discardPromptCalls++;
                            return false;
                        },
                        themePath: temp.PathFor("theme.json"));
                },
                actionSoundPlayer: NullActionSoundPlayer.Instance);

            try
            {
                Assert.Null(tray.ActiveSettingsForm);
                Assert.Equal(0, factoryCalls);

                var menu = tray.TrayContextMenu;
                Assert.NotNull(menu);
                Assert.True(menu!.Items.Count >= 3);
                Assert.IsType<ToolStripSeparator>(menu.Items[1]);
                var settingsMenuItem = Assert.IsType<ToolStripMenuItem>(menu.Items[2]);
                Assert.Equal("Settings...", settingsMenuItem.Text);

                var first = tray.ShowSettings();
                Assert.NotNull(first);
                Assert.Same(first, tray.ActiveSettingsForm);
                Assert.Equal(1, factoryCalls);
                Assert.True(first!.Visible);

                first.WindowState = FormWindowState.Minimized;
                var second = tray.ShowSettings();
                Application.DoEvents();
                Assert.Same(first, second);
                Assert.Equal(1, factoryCalls);
                Assert.Equal(FormWindowState.Normal, first.WindowState);

                first.Close();
                Assert.Null(tray.ActiveSettingsForm);
                Assert.True(first.IsDisposed);

                settingsMenuItem.PerformClick();
                var reopened = tray.ActiveSettingsForm;
                Assert.NotNull(reopened);
                Assert.NotSame(first, reopened);
                Assert.Equal(2, factoryCalls);

                Assert.True(reopened!.SelectPage("service"));
                var servicePage = Assert.IsType<ServiceSetupPage>(reopened.Controller.ActivePage);
                servicePage.AutostartChecked = true;
                Assert.True(reopened.Controller.HasUnsavedChanges);

                tray.Shutdown();

                Assert.Equal(0, discardPromptCalls);
                Assert.Null(tray.ActiveSettingsForm);
                Assert.True(reopened.IsDisposed);
                Assert.Null(tray.ShowSettings());
            }
            finally
            {
                tray.Shutdown();
            }
        });
    }

    [Fact]
    public void TrayApplicationContext_ShutdownFromBackgroundThreadClosesDirtySettingsFormCleanly()
    {
        StaTestRunner.Run(() =>
        {
            using var temp = new TempUiDirectory("tray-settings-xthread");
            var configPath = temp.PathFor("config.json");
            File.WriteAllText(configPath, ValidConfigJson);

            var guardName = "DeviceControl.UiWiringTest." + Guid.NewGuid().ToString("N");
            using var guard = new SingleInstanceGuard(guardName);
            Assert.True(guard.TryAcquire());

            var discardPromptCalls = 0;

            using var tray = new TrayApplicationContext(
                new CommandLineOptions(configPath, Error: null, ShutdownRequested: false),
                guard,
                handlerProviders: null,
                settingsFormFactory: services => SettingsForm.CreateDefault(
                    services,
                    confirmDiscard: (_, _) =>
                    {
                        discardPromptCalls++;
                        return false;
                    },
                    themePath: temp.PathFor("theme.json")),
                actionSoundPlayer: NullActionSoundPlayer.Instance);

            try
            {
                var form = tray.ShowSettings();
                Assert.NotNull(form);
                Assert.True(form!.IsHandleCreated);

                Assert.True(form.SelectPage("service"));
                var servicePage = Assert.IsType<ServiceSetupPage>(form.Controller.ActivePage);
                servicePage.AutostartChecked = true;
                Assert.True(form.Controller.HasUnsavedChanges);

                var shutdownTask = Task.Run(() => tray.Shutdown());
                var deadline = Environment.TickCount64 + 5000;
                while (!shutdownTask.IsCompleted && Environment.TickCount64 < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }

                Assert.True(shutdownTask.IsCompleted, "Background tray.Shutdown() timed out.");
                shutdownTask.GetAwaiter().GetResult();

                Assert.Equal(0, discardPromptCalls);
                Assert.Null(tray.ActiveSettingsForm);
                Assert.True(form.IsDisposed);
            }
            finally
            {
                tray.Shutdown();
            }
        });
    }

    [Fact]
    public void SettingsFormThemeWiring_LoadsDarkThemePreviewsLiveRevertsOnDiscardAndSavesAtomically()
    {
        StaTestRunner.Run(() =>
        {
            using var temp = new TempUiDirectory("settings-theme-wiring");
            var configPath = temp.PathFor("config.json");
            var themePath = temp.PathFor("theme.json");
            File.WriteAllText(configPath, ValidConfigJson);
            UiThemeStore.Save(themePath, UiTheme.Dark);

            var initialConfigLoad = ConfigLoader.LoadFile(configPath);
            Assert.True(initialConfigLoad.IsSuccess);
            var baselineConfig = initialConfigLoad.Config!;

            var hotkeys = new FakeHotkeyProvider();
            var notifications = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher();
            using var host = new AppHost(
                configPath,
                hotkeys,
                dispatcher,
                notifications,
                enableRecovery: false,
                logDirectory: temp.PathFor("logs"));

            Assert.True(host.Start().Success);

            var services = new AppHostSettingsServices(
                host,
                host.RunActionAsync,
                hotkeys,
                appLogDirectory: temp.PathFor("applogs"),
                serviceLogDirectory: temp.PathFor("servicelogs"));

            Assert.True(UiThemeColors.TryParseHex(UiTheme.Dark.Background, out var darkBg));
            Assert.True(UiThemeColors.TryParseHex(UiTheme.Light.Background, out var lightBg));
            Assert.True(UiThemeColors.TryParseHex(UiTheme.Dark.WarningBackground, out var darkWarnBg));
            Assert.True(UiThemeColors.TryParseHex(UiTheme.Dark.WarningText, out var darkWarnFg));
            Assert.True(UiThemeColors.TryParseHex(UiTheme.Dark.ErrorBackground, out var darkErrBg));
            Assert.True(UiThemeColors.TryParseHex(UiTheme.Dark.ErrorText, out var darkErrFg));

            using (var form = SettingsForm.CreateDefault(
                services,
                confirmDiscard: (_, _) => true,
                themePath: themePath))
            {
                Assert.Equal(darkBg, form.BackColor);
                form.Show();
                Assert.True(form.IsHandleCreated);
                Assert.Equal(darkBg, form.BackColor);

                // Switching tabs in Dark mode keeps active page themed.
                Assert.True(form.SelectPage("logs"));
                Assert.Equal(darkBg, form.Controller.ActivePage!.View.BackColor);

                // Navigate to Appearance and preview Light theme live.
                Assert.True(form.SelectPage("appearance"));
                var appearancePage = Assert.IsType<AppearancePage>(form.Controller.ActivePage);
                var presetCombo = FindControl<ComboBox>(appearancePage, c => c.Name == "presetComboBox")!;
                presetCombo.SelectedItem = UiThemePreset.Light;

                Assert.True(form.Controller.HasUnsavedChanges);
                Assert.Equal(UiThemePreset.Light, appearancePage.CurrentTheme.Preset);
                Assert.Equal(lightBg, form.BackColor);

                // DiscardChanges reverts live theme back to Dark without overwriting theme.json.
                form.Controller.DiscardChanges();
                Assert.False(form.Controller.HasUnsavedChanges);
                Assert.Equal(UiThemePreset.Dark, appearancePage.CurrentTheme.Preset);
                Assert.Equal(darkBg, form.BackColor);
                Assert.Equal(UiTheme.Dark, UiThemeStore.LoadOrDefault(themePath).Theme);

                // Discard status banner uses Dark WarningBackground / WarningText.
                var banner = FindControl<Panel>(form, c => c.AccessibleName == "Settings status banner")!;
                var bannerLabel = FindControl<Label>(form, c => c.AccessibleName == "Settings banner message")!;
                Assert.True(banner.Visible);
                Assert.Equal(darkWarnBg, banner.BackColor);
                Assert.Equal(darkWarnFg, bannerLabel.ForeColor);

                // Invalid hex triggers validation error banner using Dark ErrorBackground / ErrorText.
                var bgHexBox = FindControl<TextBox>(appearancePage, c => c.Name == "hexTextBox_Background")!;
                bgHexBox.Text = "not-hex";
                var invalidOutcome = form.TryApply();
                Assert.False(invalidOutcome.IsSuccess);
                Assert.True(banner.Visible);
                Assert.Equal(darkErrBg, banner.BackColor);
                Assert.Equal(darkErrFg, bannerLabel.ForeColor);

                // Switch to Light theme with custom hex and commit via TryApply().
                presetCombo.SelectedItem = UiThemePreset.Light;
                var surfaceHexBox = FindControl<TextBox>(appearancePage, c => c.Name == "hexTextBox_Surface")!;
                surfaceHexBox.Text = "#FAFAFC";
                Assert.True(form.Controller.HasUnsavedChanges);

                var applyOutcome = form.TryApply();
                Assert.True(applyOutcome.IsSuccess);
                Assert.False(form.Controller.HasUnsavedChanges);

                var persistedTheme = UiThemeStore.LoadOrDefault(themePath);
                Assert.True(persistedTheme.LoadedFromFile);
                Assert.Equal(UiThemePreset.Custom, persistedTheme.Theme.Preset);
                Assert.Equal("#FAFAFC", persistedTheme.Theme.Surface);

                // config.json Actions / Triggers / Settings remain untouched.
                var reloadedConfig = ConfigLoader.LoadFile(configPath);
                Assert.True(reloadedConfig.IsSuccess);
                Assert.Equal(baselineConfig.Settings.Autostart, reloadedConfig.Config!.Settings.Autostart);
                Assert.Equal(baselineConfig.Settings.Logging, reloadedConfig.Config.Settings.Logging);
                Assert.Equal(baselineConfig.Settings.Panic.Includes, reloadedConfig.Config.Settings.Panic.Includes);
                Assert.Equal(baselineConfig.Actions, reloadedConfig.Config.Actions);
                Assert.Equal(baselineConfig.Triggers, reloadedConfig.Config.Triggers);
            }

            // Also verify TryCancelAndClose reverts unsaved theme changes without writing theme.json.
            var savedBeforeCancel = UiThemeStore.LoadOrDefault(themePath).Theme;
            var discardPrompts = 0;
            using (var cancelForm = SettingsForm.CreateDefault(
                services,
                confirmDiscard: (_, _) =>
                {
                    discardPrompts++;
                    return true;
                },
                themePath: themePath))
            {
                cancelForm.Show();
                Assert.True(cancelForm.SelectPage("appearance"));
                var appearancePage = Assert.IsType<AppearancePage>(cancelForm.Controller.ActivePage);
                var presetCombo = FindControl<ComboBox>(appearancePage, c => c.Name == "presetComboBox")!;
                presetCombo.SelectedItem = UiThemePreset.Dark;
                Assert.True(cancelForm.Controller.HasUnsavedChanges);
                Assert.Equal(darkBg, cancelForm.BackColor);

                Assert.True(cancelForm.TryCancelAndClose());
                Assert.Equal(1, discardPrompts);
                Assert.Equal(savedBeforeCancel, UiThemeStore.LoadOrDefault(themePath).Theme);
            }
        });
    }

    [Fact]
    public void SettingsFormTryApply_ShowsErrorBannerWhenThemeCommitFails()
    {
        StaTestRunner.Run(() =>
        {
            using var temp = new TempUiDirectory("settings-theme-save-fail");
            var configPath = temp.PathFor("config.json");
            File.WriteAllText(configPath, ValidConfigJson);

            // Create a regular file where themePath expects a parent directory so UiThemeStore.Save fails.
            var blockerFile = temp.PathFor("blocked-dir");
            File.WriteAllText(blockerFile, "not-a-directory");
            var blockedThemePath = Path.Combine(blockerFile, "theme.json");

            var hotkeys = new FakeHotkeyProvider();
            var notifications = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher();
            using var host = new AppHost(
                configPath,
                hotkeys,
                dispatcher,
                notifications,
                enableRecovery: false,
                logDirectory: temp.PathFor("logs"));

            Assert.True(host.Start().Success);

            var services = new AppHostSettingsServices(
                host,
                host.RunActionAsync,
                hotkeys,
                appLogDirectory: temp.PathFor("applogs"),
                serviceLogDirectory: temp.PathFor("servicelogs"));

            using var form = SettingsForm.CreateDefault(
                services,
                confirmDiscard: (_, _) => true,
                themePath: blockedThemePath);
            form.Show();
            Assert.True(form.SelectPage("appearance"));

            var appearancePage = Assert.IsType<AppearancePage>(form.Controller.ActivePage);
            var presetCombo = FindControl<ComboBox>(appearancePage, c => c.Name == "presetComboBox")!;
            presetCombo.SelectedItem = UiThemePreset.Dark;
            Assert.True(form.Controller.HasUnsavedChanges);

            var outcome = form.TryApply();
            Assert.False(outcome.IsSuccess);
            Assert.False(string.IsNullOrWhiteSpace(outcome.ErrorMessage));

            var banner = FindControl<Panel>(form, c => c.AccessibleName == "Settings status banner")!;
            var bannerLabel = FindControl<Label>(form, c => c.AccessibleName == "Settings banner message")!;
            Assert.True(banner.Visible);
            Assert.Contains("Failed to save theme", bannerLabel.Text, StringComparison.Ordinal);
        });
    }

    private static T? FindControl<T>(Control root, Func<T, bool> predicate) where T : Control
    {
        foreach (Control child in root.Controls)
        {
            if (child is T typed && predicate(typed))
            {
                return typed;
            }

            var nested = FindControl(child, predicate);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
