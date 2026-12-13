using System.Drawing;
using System.Windows.Forms;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Ui;
using DeviceControl.App.Windows.Ui.Panic;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.Panic;

public sealed class PanicPageTests
{
    [Fact]
    public void Metadata_CanonicalCheckboxes_AndConstructorValidation_MatchContract()
    {
        StaTestRunner.Run(() =>
        {
            Assert.Throws<ArgumentNullException>(() => new PanicPage(null!));

            var services = new FakeSettingsHostServices();
            using var page = new PanicPage(services);

            Assert.Equal("panic", page.PageId);
            Assert.Equal("Lockdown", page.Title);
            Assert.Equal(30, page.SortOrder);
            Assert.Equal(AutoScaleMode.Dpi, page.AutoScaleMode);
            Assert.Equal(DockStyle.Fill, page.Dock);
            Assert.False(page.IsDirty);

            var allCheckBoxes = CollectControls<CheckBox>(page);
            var checkBoxes = allCheckBoxes
                .Where(cb => cb.Name.StartsWith("panicCategoryCheckBox_", StringComparison.Ordinal))
                .ToList();
            Assert.Equal(5, checkBoxes.Count);
            Assert.Equal(
                new[]
                {
                    "panicCategoryCheckBox_Mic",
                    "panicCategoryCheckBox_Camera",
                    "panicCategoryCheckBox_Bluetooth",
                    "panicCategoryCheckBox_Wifi",
                    "panicCategoryCheckBox_Ethernet",
                },
                checkBoxes.Select(cb => cb.Name).ToArray());

            foreach (var checkBox in checkBoxes)
            {
                Assert.False(string.IsNullOrWhiteSpace(checkBox.AccessibleDescription));
            }

            var autoProfileRestoreCheckBox = Assert.Single(allCheckBoxes, cb => cb.Name == "autoProfileRestoreCheckBox");
            Assert.True(autoProfileRestoreCheckBox.Checked);
        });
    }

    [Fact]
    public void DefaultIncludes_LoadAllFiveFamilies_WithConnectivityWarningVisible()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new PanicPage(services);

            var dirtyChangedCount = 0;
            page.DirtyChanged += (_, _) => dirtyChangedCount++;

            page.LoadFromConfig(new ConfigDocument());

            Assert.False(page.IsDirty);
            Assert.Equal(0, dirtyChangedCount);
            Assert.Equal(ConfigPanic.DefaultIncludes, page.SelectedCategories);

            var warningBanner = FindBanner(page, "Connectivity warning banner");
            var emptyNote = FindBanner(page, "Empty lockdown selection note");
            Assert.True(warningBanner.Visible);
            Assert.False(emptyNote.Visible);
            Assert.Equal(SystemColors.Info, warningBanner.BackColor);
            Assert.Equal(SystemColors.InfoText, warningBanner.ForeColor);
        });
    }

    [Fact]
    public void NonNetworkIncludes_HideConnectivityWarning_AndTogglingWifiOrEthernetControlsBanner()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new PanicPage(services);

            var nonNetworkDoc = new ConfigDocument
            {
                Settings = new ConfigSettings
                {
                    Panic = new ConfigPanic
                    {
                        Includes = new[]
                        {
                            ConfigPanicCategory.Mic,
                            ConfigPanicCategory.Camera,
                            ConfigPanicCategory.Bluetooth,
                        },
                    },
                },
            };

            page.LoadFromConfig(nonNetworkDoc);

            var warningBanner = FindBanner(page, "Connectivity warning banner");
            var warningMessage = FindLabel(page, "Connectivity warning message");
            var emptyNote = FindBanner(page, "Empty lockdown selection note");
            var wifiCheckBox = FindCheckBox(page, ConfigPanicCategory.Wifi);
            var ethernetCheckBox = FindCheckBox(page, ConfigPanicCategory.Ethernet);

            Assert.False(page.IsDirty);
            Assert.False(warningBanner.Visible);
            Assert.False(emptyNote.Visible);
            Assert.Contains("Lockdown", warningMessage.Text, StringComparison.Ordinal);
            Assert.Contains("End Lockdown / Restore All", warningMessage.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("panic.", warningMessage.Text, StringComparison.OrdinalIgnoreCase);

            // Check WiFi -> warning shown, dirty true.
            wifiCheckBox.Checked = true;
            Assert.True(warningBanner.Visible);
            Assert.True(page.IsDirty);

            // Uncheck WiFi -> back to loaded baseline, warning hidden, dirty false.
            wifiCheckBox.Checked = false;
            Assert.False(warningBanner.Visible);
            Assert.False(page.IsDirty);

            // Check Ethernet -> warning shown, dirty true.
            ethernetCheckBox.Checked = true;
            Assert.True(warningBanner.Visible);
            Assert.True(page.IsDirty);

            // Check both WiFi and Ethernet -> warning stays shown.
            wifiCheckBox.Checked = true;
            Assert.True(warningBanner.Visible);

            // Uncheck WiFi only -> Ethernet still checked so warning stays shown.
            wifiCheckBox.Checked = false;
            Assert.True(warningBanner.Visible);

            // Uncheck Ethernet -> neither network family checked, warning hides and dirty clears.
            ethernetCheckBox.Checked = false;
            Assert.False(warningBanner.Visible);
            Assert.False(page.IsDirty);
        });
    }

    [Fact]
    public void EmptyAndSubsetSelections_ShowInlineNoteAndValidateCleanly()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new PanicPage(services);

            var baseDocument = new ConfigDocument();
            page.LoadFromConfig(baseDocument);

            var warningBanner = FindBanner(page, "Connectivity warning banner");
            var emptyNote = FindBanner(page, "Empty lockdown selection note");
            var emptyNoteLabel = FindLabel(page, "Empty lockdown selection message");

            foreach (var category in Enum.GetValues<ConfigPanicCategory>())
            {
                FindCheckBox(page, category).Checked = false;
            }

            Assert.True(page.IsDirty);
            Assert.False(warningBanner.Visible);
            Assert.True(emptyNote.Visible);
            Assert.Contains("Lockdown", emptyNoteLabel.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("panic.", emptyNoteLabel.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(page.SelectedCategories);
            Assert.Empty(page.ValidatePage());

            var emptyDraft = page.ApplyToConfig(baseDocument);
            Assert.Empty(emptyDraft.Settings.Panic.Includes);

            var emptyValidation = SettingsDocumentValidation.Validate(emptyDraft);
            Assert.True(emptyValidation.IsSuccess);
            Assert.Empty(emptyValidation.Config!.Settings.Panic.Includes);

            // Subset selection (Camera + Wifi) validates and preserves canonical order.
            FindCheckBox(page, ConfigPanicCategory.Wifi).Checked = true;
            FindCheckBox(page, ConfigPanicCategory.Camera).Checked = true;

            Assert.False(emptyNote.Visible);
            Assert.True(warningBanner.Visible);
            Assert.Equal(
                new[] { ConfigPanicCategory.Camera, ConfigPanicCategory.Wifi },
                page.SelectedCategories);

            var subsetDraft = page.ApplyToConfig(baseDocument);
            var subsetValidation = SettingsDocumentValidation.Validate(subsetDraft);
            Assert.True(subsetValidation.IsSuccess);
            Assert.Equal(
                new[] { ConfigPanicCategory.Camera, ConfigPanicCategory.Wifi },
                subsetValidation.Config!.Settings.Panic.Includes);
        });
    }

    [Fact]
    public void ResetToDefaults_RestoresDefaultMembershipAndTracksDirtyAccurately()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new PanicPage(services);
            var resetButton = FindButton(page, "Reset to Defaults");
            var warningBanner = FindBanner(page, "Connectivity warning banner");
            var emptyNote = FindBanner(page, "Empty lockdown selection note");

            // Case 1: Baseline is non-default subset; editing then resetting sets dirty cleanly once.
            page.LoadFromConfig(new ConfigDocument
            {
                Settings = new ConfigSettings
                {
                    Panic = new ConfigPanic
                    {
                        Includes = new[]
                        {
                            ConfigPanicCategory.Mic,
                            ConfigPanicCategory.Camera,
                            ConfigPanicCategory.Bluetooth,
                        },
                    },
                },
            });

            FindCheckBox(page, ConfigPanicCategory.Bluetooth).Checked = false;
            Assert.True(page.IsDirty);

            var dirtyEvents = 0;
            page.DirtyChanged += (_, _) => dirtyEvents++;

            resetButton.PerformClick();

            Assert.Equal(ConfigPanic.DefaultIncludes, page.SelectedCategories);
            Assert.True(page.IsDirty);
            Assert.Equal(0, dirtyEvents); // Remained dirty without transient false->true flicker.
            Assert.True(warningBanner.Visible);
            Assert.False(emptyNote.Visible);

            // Case 2: Baseline is already DefaultIncludes; uncheck one then reset clears dirty.
            page.LoadFromConfig(new ConfigDocument());
            Assert.False(page.IsDirty);

            FindCheckBox(page, ConfigPanicCategory.Wifi).Checked = false;
            Assert.True(page.IsDirty);
            Assert.True(warningBanner.Visible);

            resetButton.PerformClick();

            Assert.Equal(ConfigPanic.DefaultIncludes, page.SelectedCategories);
            Assert.False(page.IsDirty);
            Assert.True(warningBanner.Visible);
            Assert.False(emptyNote.Visible);
        });
    }

    [Fact]
    public void SessionController_SaveAndReloadRoundTrip_PreservesNonPanicSettingsActionsAndTriggers()
    {
        StaTestRunner.Run(() =>
        {
            using var temp = new TempUiDirectory("panic-roundtrip");
            var configPath = temp.PathFor("config.json");

            var initialDocument = new ConfigDocument
            {
                SchemaVersion = ConfigDocument.CurrentSchemaVersion,
                Settings = new ConfigSettings
                {
                    Logging = new ConfigLogging { Level = ConfigLogLevel.Debug },
                    Autostart = true,
                    Panic = new ConfigPanic
                    {
                        Includes = ConfigPanic.DefaultIncludes,
                    },
                },
                Actions = new[]
                {
                    new ConfigAction
                    {
                        Id = "mic.off",
                        Type = ConfigActionType.Device,
                        Device = ConfigActionCatalog.AutoDevice,
                    },
                    new ConfigAction
                    {
                        Id = "launch.notepad",
                        Type = ConfigActionType.Launch,
                        Executable = @"C:\Windows\System32\notepad.exe",
                        Arguments = new[] { @"C:\temp\notes.txt" },
                    },
                    new ConfigAction
                    {
                        Id = "audio.notify",
                        Type = ConfigActionType.Audio,
                        File = @"C:\Windows\Media\notify.wav",
                    },
                },
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.toggle" },
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+Shift+P", Action = ConfigActionCatalog.PanicAll },
                },
            };

            var initialSave = ConfigWriter.Save(configPath, initialDocument);
            Assert.True(initialSave.IsSuccess);

            var services = new DiskBackedSettingsHostServices(configPath);
            using var page = new PanicPage(services);
            using var form = new SettingsForm(
                services,
                new ISettingsPage[] { page },
                confirmDiscard: (_, _) => true,
                ownsPages: false);

            form.Show();
            Assert.False(form.Controller.HasUnsavedChanges);
            Assert.True(FindBanner(page, "Connectivity warning banner").Visible);

            // Uncheck network categories + Bluetooth, leaving Mic and Camera.
            FindCheckBox(page, ConfigPanicCategory.Bluetooth).Checked = false;
            FindCheckBox(page, ConfigPanicCategory.Wifi).Checked = false;
            FindCheckBox(page, ConfigPanicCategory.Ethernet).Checked = false;

            Assert.True(form.Controller.HasUnsavedChanges);
            Assert.False(FindBanner(page, "Connectivity warning banner").Visible);

            var applyOutcome = form.TryApply();
            Assert.True(applyOutcome.IsSuccess);
            Assert.False(form.Controller.HasUnsavedChanges);
            Assert.False(page.IsDirty);

            var reloaded = ConfigLoader.LoadFile(configPath);
            Assert.True(reloaded.IsSuccess);
            var persisted = reloaded.Config!;

            Assert.Equal(
                new[] { ConfigPanicCategory.Mic, ConfigPanicCategory.Camera },
                persisted.Settings.Panic.Includes);
            Assert.Equal(ConfigLogLevel.Debug, persisted.Settings.Logging.Level);
            Assert.True(persisted.Settings.Autostart);
            Assert.Equal(3, persisted.Actions.Count);
            Assert.Equal("launch.notepad", persisted.Actions[1].Id);
            Assert.Equal(@"C:\Windows\System32\notepad.exe", persisted.Actions[1].Executable);
            Assert.Equal(new[] { @"C:\temp\notes.txt" }, persisted.Actions[1].Arguments);
            Assert.Equal("audio.notify", persisted.Actions[2].Id);
            Assert.Equal(@"C:\Windows\Media\notify.wav", persisted.Actions[2].File);
            Assert.Equal(2, persisted.Triggers.Count);
            Assert.Equal("Ctrl+Alt+M", persisted.Triggers[0].Hotkey);
            Assert.Equal(ConfigActionCatalog.PanicAll, persisted.Triggers[1].Action);
        });
    }

    [Fact]
    public void NamedProfiles_CreatePresetUpdateRemoveAndSaveRoundTrip_WorksCleanly()
    {
        StaTestRunner.Run(() =>
        {
            using var temp = new TempUiDirectory("panic-profiles-roundtrip");
            var configPath = temp.PathFor("config.json");
            Assert.True(ConfigWriter.Save(configPath, new ConfigDocument()).IsSuccess);

            var services = new DiskBackedSettingsHostServices(configPath);
            using var page = new PanicPage(services);
            using var form = new SettingsForm(
                services,
                new ISettingsPage[] { page },
                confirmDiscard: (_, _) => true,
                ownsPages: false);

            form.Show();
            Assert.False(page.IsDirty);

            // Adding the built-in Meeting Privacy preset marks page dirty and populates list.
            var presetButton = FindButton(page, "Add Meeting Privacy preset");
            presetButton.PerformClick();

            Assert.True(page.IsDirty);
            Assert.Empty(page.ValidatePage());

            var profilesList = FindControl<ListView>(page, c => c.Name == "profilesListView");
            var nameBox = FindControl<TextBox>(page, c => c.Name == "profileNameTextBox");
            var idBox = FindControl<TextBox>(page, c => c.Name == "profileIdTextBox");
            var targetsList = FindControl<CheckedListBox>(page, c => c.Name == "profileTargetsCheckedList");
            Assert.NotNull(profilesList);
            Assert.NotNull(nameBox);
            Assert.NotNull(idBox);
            Assert.NotNull(targetsList);

            Assert.Single(profilesList!.Items);
            Assert.Equal("Meeting Privacy", profilesList.Items[0].Text);
            Assert.Equal("profile.meeting", profilesList.Items[0].SubItems[1].Text);

            // Rename selected profile and toggle Bluetooth target cleanly.
            nameBox!.Text = "Streaming Mode";
            idBox!.Text = "profile.stream";
            targetsList!.SetItemChecked(2, true);
            FindButton(page, "Update profile").PerformClick();

            Assert.Equal("Streaming Mode", profilesList.Items[0].Text);
            Assert.Equal("profile.stream", profilesList.Items[0].SubItems[1].Text);

            // Create a second custom profile manually.
            profilesList.SelectedIndices.Clear();
            nameBox.Text = "Deep Focus";
            idBox.Text = "profile.focus";
            for (var i = 0; i < targetsList.Items.Count; i++)
            {
                targetsList.SetItemChecked(i, i == 0);
            }

            FindButton(page, "Add profile").PerformClick();
            Assert.Equal(2, profilesList.Items.Count);

            var outcome = form.TryApply();
            Assert.True(outcome.IsSuccess);
            Assert.False(page.IsDirty);

            var reloaded = ConfigLoader.LoadFile(configPath);
            Assert.True(reloaded.IsSuccess);
            var savedProfiles = reloaded.Config!.GetProfiles();
            Assert.Equal(2, savedProfiles.Count);
            Assert.Equal("profile.stream", savedProfiles[0].Id);
            Assert.Contains(ConfigProfileTarget.Bluetooth, savedProfiles[0].Includes);
            Assert.Equal("profile.focus", savedProfiles[1].Id);
            Assert.Equal(new[] { ConfigProfileTarget.Mic }, savedProfiles[1].Includes);

            // Removing one profile marks dirty and saves cleanly again.
            profilesList.Items[1].Selected = true;
            FindButton(page, "Remove profile").PerformClick();
            Assert.True(page.IsDirty);
            Assert.True(form.TryApply().IsSuccess);

            var reloadedAfterRemove = ConfigLoader.LoadFile(configPath);
            Assert.Single(reloadedAfterRemove.Config!.GetProfiles());
        });
    }

    [Fact]
    public void AutoProfiles_AddSaveAndRemoveRoundTripsCleanly()
    {
        StaTestRunner.Run(() =>
        {
            using var temp = new TempUiDirectory("panic-auto-profiles");
            var configPath = temp.PathFor("config.json");
            var initial = new ConfigDocument
            {
                Profiles = new[]
                {
                    new ConfigProfile
                    {
                        Id = "profile.meeting",
                        Name = "Meeting Privacy",
                        Includes = new[] { ConfigProfileTarget.Mic, ConfigProfileTarget.Camera },
                    },
                },
            };
            Assert.True(ConfigWriter.Save(configPath, initial).IsSuccess);

            var services = new DiskBackedSettingsHostServices(configPath);
            using var page = new PanicPage(services);
            using var form = new SettingsForm(
                services,
                new ISettingsPage[] { page },
                confirmDiscard: (_, _) => true,
                ownsPages: false);

            form.Show();
            Assert.False(page.IsDirty);

            var processBox = FindControl<TextBox>(page, c => c.Name == "autoProfileProcessTextBox")!;
            var restoreCheck = FindControl<CheckBox>(page, c => c.Name == "autoProfileRestoreCheckBox")!;
            var rulesList = FindControl<ListView>(page, c => c.Name == "autoProfilesListView")!;

            processBox.Text = "zoom.exe";
            restoreCheck.Checked = false;
            FindButton(page, "Add auto-profile rule").PerformClick();

            Assert.True(page.IsDirty);
            Assert.Single(rulesList.Items);
            Assert.Empty(page.ValidatePage());
            Assert.True(form.TryApply().IsSuccess);
            Assert.False(page.IsDirty);

            var reloaded = ConfigLoader.LoadFile(configPath);
            Assert.True(reloaded.IsSuccess);
            var savedRule = Assert.Single(reloaded.Config!.GetAutoProfiles());
            Assert.Equal("zoom.exe", savedRule.Process);
            Assert.Equal("profile.meeting", savedRule.Profile);
            Assert.False(savedRule.RestoreOnExit);

            rulesList.Items[0].Selected = true;
            FindButton(page, "Remove auto-profile rule").PerformClick();
            Assert.True(page.IsDirty);
            Assert.True(form.TryApply().IsSuccess);

            var afterRemoveText = File.ReadAllText(configPath);
            Assert.DoesNotContain("autoProfiles", afterRemoveText, StringComparison.Ordinal);
        });
    }

    private static CheckBox FindCheckBox(Control root, ConfigPanicCategory category)
    {
        var checkBox = FindControl<CheckBox>(root, c => c.Name == $"panicCategoryCheckBox_{category}");
        Assert.NotNull(checkBox);
        return checkBox!;
    }

    private static Panel FindBanner(Control root, string accessibleName)
    {
        var panel = FindControl<Panel>(root, c => c.AccessibleName == accessibleName);
        Assert.NotNull(panel);
        return panel!;
    }

    private static Label FindLabel(Control root, string accessibleName)
    {
        var label = FindControl<Label>(root, c => c.AccessibleName == accessibleName);
        Assert.NotNull(label);
        return label!;
    }

    private static Button FindButton(Control root, string accessibleName)
    {
        var button = FindControl<Button>(root, c => c.AccessibleName == accessibleName);
        Assert.NotNull(button);
        return button!;
    }

    private static List<T> CollectControls<T>(Control root) where T : Control
    {
        var results = new List<T>();
        CollectRecursive(root, results);
        return results;
    }

    private static void CollectRecursive<T>(Control root, List<T> results) where T : Control
    {
        foreach (Control child in root.Controls)
        {
            if (child is T typed)
            {
                results.Add(typed);
            }

            CollectRecursive(child, results);
        }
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

    private sealed class DiskBackedSettingsHostServices : ISettingsHostServices
    {
        private readonly FakeSettingsHostServices inner;

        public DiskBackedSettingsHostServices(string configPath)
        {
            inner = new FakeSettingsHostServices
            {
                ConfigPath = configPath,
                SaveAndReloadHandler = draft =>
                {
                    var save = ConfigWriter.Save(configPath, draft);
                    if (!save.IsSuccess)
                    {
                        return SettingsSaveOutcome.ValidationFailed(save.Errors);
                    }

                    var reloaded = ConfigLoader.LoadFile(configPath);
                    return reloaded.IsSuccess
                        ? SettingsSaveOutcome.Succeeded(
                            new ConfigReloadResult(true, reloaded.Config!, Array.Empty<ConfigError>())
                            {
                                HotkeysRunning = true,
                            })
                        : SettingsSaveOutcome.ReloadFailed(
                            new ConfigReloadResult(false, null, reloaded.Errors));
                },
            };
        }

        public string ConfigPath => inner.ConfigPath;

        public string AppLogDirectory => inner.AppLogDirectory;

        public string ServiceLogDirectory => inner.ServiceLogDirectory;

        public DeviceControl.Core.Status.ActionStatusTracker StatusTracker => inner.StatusTracker;

        public DeviceControl.Core.Hotkeys.IHotkeyConflictChecker ConflictChecker => inner.ConflictChecker;

        public ConfigLoadResult LoadConfig() => ConfigLoader.LoadFile(ConfigPath);

        public ConfigLoadResult ValidateConfig(ConfigDocument draft) => SettingsDocumentValidation.Validate(draft);

        public SettingsSaveOutcome SaveAndReload(ConfigDocument draft) => inner.SaveAndReload(draft);

        public Task<DeviceControl.Core.Actions.ActionResult> RunActionAsync(
            string actionId,
            string trigger,
            CancellationToken cancellationToken) =>
            inner.RunActionAsync(actionId, trigger, cancellationToken);

        public ValueTask<DeviceControl.App.Windows.Recovery.RecoveryRestoreOutcome> RestoreAllAsync(
            CancellationToken cancellationToken) =>
            inner.RestoreAllAsync(cancellationToken);
    }
}
