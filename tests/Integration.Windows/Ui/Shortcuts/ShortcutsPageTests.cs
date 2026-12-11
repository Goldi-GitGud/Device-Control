using System.Drawing;
using System.Windows.Forms;
using DeviceControl.App.Windows.Ui;
using DeviceControl.App.Windows.Ui.Devices;
using DeviceControl.App.Windows.Ui.Shortcuts;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.Shortcuts;

public sealed class ShortcutsPageTests
{
    [Fact]
    public void PageMetadata_BuiltInActionsAndLoadFromConfig_ArePopulatedWithoutDirtying()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new ShortcutsPage(services, _ => null);

            Assert.Equal("shortcuts", page.PageId);
            Assert.Equal("Shortcuts", page.Title);
            Assert.Equal(20, page.SortOrder);
            Assert.Equal(AutoScaleMode.Dpi, page.AutoScaleMode);

            var actionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;
            var modeCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action mode")!;
            var listedIds = actionCombo.Items.Cast<string>().ToArray();
            foreach (var builtInTarget in ShortcutsPage.BuiltInActionTargets)
            {
                Assert.Contains(builtInTarget, listedIds);
            }

            Assert.DoesNotContain("mic.off", listedIds);
            Assert.DoesNotContain("mic.on", listedIds);
            Assert.DoesNotContain("mic.toggle", listedIds);
            Assert.Contains("panic.all", listedIds);
            Assert.Contains("panic.restore", listedIds);
            Assert.Equal(
                new[] { ConfigActionVerb.Toggle, ConfigActionVerb.Off, ConfigActionVerb.On },
                modeCombo.Items.Cast<ConfigActionVerb>().ToArray());

            var dirtyCount = 0;
            page.DirtyChanged += (_, _) => dirtyCount++;

            page.LoadFromConfig(new ConfigDocument
            {
                Actions = new[]
                {
                    new ConfigAction { Id = "mic.off", Type = ConfigActionType.Device, Device = "auto" },
                    new ConfigAction
                    {
                        Id = "launch.notes",
                        Type = ConfigActionType.Launch,
                        Executable = @"C:\Windows\System32\notepad.exe",
                        Arguments = new[] { @"C:\temp\my notes.txt" },
                    },
                    new ConfigAction
                    {
                        Id = "audio.ding",
                        Type = ConfigActionType.Audio,
                        File = @"C:\Windows\Media\chimes.wav",
                    },
                },
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.off" },
                    new ConfigTrigger { Hotkey = "F13", Action = "launch.notes" },
                },
            });

            Assert.False(page.IsDirty);
            Assert.Equal(0, dirtyCount);

            listedIds = actionCombo.Items.Cast<string>().ToArray();
            Assert.Contains("launch.notes", listedIds);
            Assert.Contains("audio.ding", listedIds);

            var triggersList = FindControl<ListView>(page, c => c.AccessibleName == "Triggers list")!;
            Assert.Equal(2, triggersList.Items.Count);
            Assert.Equal("Ctrl+Alt+M", triggersList.Items[0].SubItems[0].Text);
            Assert.Equal("Microphone \u2014 Off", triggersList.Items[0].SubItems[1].Text);
            Assert.Equal("mic", actionCombo.SelectedItem);
            Assert.Equal(ConfigActionVerb.Off, modeCombo.SelectedItem);
            Assert.True(modeCombo.Enabled);
            Assert.Equal("F13", triggersList.Items[1].SubItems[0].Text);
            Assert.Equal("launch.notes", triggersList.Items[1].SubItems[1].Text);
        });
    }

    [Fact]
    public void InlineValidation_AndValidatePage_DetectSyntaxDuplicatesUnknownActionsAndInvalidCustomActions()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new ShortcutsPage(services, _ => null);

            page.LoadFromConfig(new ConfigDocument
            {
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.toggle" },
                },
            });

            var hotkeyInput = FindControl<TextBox>(page, c => c.AccessibleName == "Hotkey input")!;
            var validationLabel = FindControl<Label>(page, c => c.AccessibleName == "Trigger validation status")!;
            var addTriggerButton = FindButton(page, "Add trigger");
            var actionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;

            // Invalid hotkey syntax surfaced inline and disables Add.
            hotkeyInput.Text = "M";
            Assert.Contains("must include a modifier", validationLabel.Text, StringComparison.OrdinalIgnoreCase);
            Assert.False(addTriggerButton.Enabled);

            // Normalized duplicate (Alt+Ctrl+M == Ctrl+Alt+M) surfaced inline and disables Add.
            page.SelectTrigger(-1);
            hotkeyInput.Text = "Alt+Ctrl+M";
            Assert.Contains("Duplicate hotkey", validationLabel.Text, StringComparison.OrdinalIgnoreCase);

            actionCombo.SelectedItem = "camera";
            Assert.False(addTriggerButton.Enabled);
            addTriggerButton.PerformClick();
            Assert.False(page.IsDirty);

            // Duplicate triggers loaded from config are caught by ValidatePage.
            page.LoadFromConfig(new ConfigDocument
            {
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.toggle" },
                    new ConfigTrigger { Hotkey = "Alt+Ctrl+M", Action = "camera.toggle" },
                },
            });
            var errors = page.ValidatePage();
            Assert.Contains(errors, e => e.Path == "$.triggers[1].hotkey" && e.Message.Contains("duplicate hotkey", StringComparison.OrdinalIgnoreCase));

            // Invalid custom action fields (invalid id, relative executable, unclosed quote)
            var actionIdBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action id")!;
            var actionPathBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action path")!;
            var actionArgsBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action arguments")!;
            var addActionButton = FindButton(page, "Add custom action");

            actionIdBox.Text = "Invalid_ID";
            actionPathBox.Text = @"relative\app.exe";
            actionArgsBox.Text = "\"unclosed";
            addActionButton.PerformClick();

            errors = page.ValidatePage();
            Assert.Contains(errors, e => e.Path.EndsWith(".id", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Path.EndsWith(".executable", StringComparison.Ordinal) && e.Message.Contains("absolute", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(errors, e => e.Path.EndsWith(".arguments", StringComparison.Ordinal) && e.Message.Contains("quotation", StringComparison.OrdinalIgnoreCase));

            // Loaded unknown action binding is also caught by ValidatePage.
            page.LoadFromConfig(new ConfigDocument
            {
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+K", Action = "missing.custom" },
                },
            });

            errors = page.ValidatePage();
            Assert.Contains(errors, e => e.Path == "$.triggers[0].action" && e.Message.Contains("unknown action id", StringComparison.OrdinalIgnoreCase));
        });
    }

    [Fact]
    public void ConflictChecker_StrictlyBlocksConflictingHotkeysAndAllowsSavingOnceFixed()
    {
        StaTestRunner.Run(() =>
        {
            var initialDoc = new ConfigDocument
            {
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Win+D", Action = "bluetooth.toggle" },
                },
            };

            var services = new FakeSettingsHostServices
            {
                LoadResultToReturn = SettingsDocumentValidation.Validate(initialDoc),
                ConflictChecker = new StubConflictChecker(combo =>
                    combo.Display == "Win+D"
                        ? new HotkeyConflict(combo, 1409, "Win+D is already registered by Windows.")
                        : null),
            };

            using var page = new ShortcutsPage(services, _ => null);
            using var controller = new SettingsSessionController(services, new ISettingsPage[] { page });
            controller.Load();

            var conflictLabel = FindControl<Label>(page, c => c.AccessibleName == "Hotkey conflict warnings")!;
            var addButton = FindButton(page, "Add trigger");
            var updateButton = FindButton(page, "Update trigger");
            var removeButton = FindButton(page, "Remove trigger");
            var hotkeyInput = FindControl<TextBox>(page, c => c.AccessibleName == "Hotkey input")!;
            var actionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;
            var triggersList = FindControl<ListView>(page, c => c.AccessibleName == "Triggers list")!;

            // Conflicting loaded trigger shows strict block warning, disables Add/Update, fails ValidatePage and Apply.
            Assert.Contains("Blocked", conflictLabel.Text, StringComparison.Ordinal);
            Assert.Contains("Win+D is already registered by Windows.", conflictLabel.Text, StringComparison.Ordinal);
            Assert.Equal(UiThemeApplier.ErrorSemanticColor, conflictLabel.ForeColor);
            Assert.False(addButton.Enabled);
            Assert.False(updateButton.Enabled);

            var errors = page.ValidatePage();
            Assert.Contains(errors, e => e.Path == "$.triggers[0].hotkey" && e.Message.Contains("Win+D is already registered", StringComparison.Ordinal));

            // Attempting to add another conflicting hotkey via PerformClick is refused.
            page.SelectTrigger(-1);
            hotkeyInput.Text = "Win+D";
            actionCombo.SelectedItem = "mic";
            Assert.False(addButton.Enabled);
            addButton.PerformClick();
            Assert.Single(triggersList.Items);

            // Apply refuses to save while the conflicting trigger remains.
            page.SelectTrigger(0);
            var blockedOutcome = controller.Apply();
            Assert.False(blockedOutcome.IsSuccess);
            Assert.Null(services.LastSavedDraft);
            Assert.Contains(controller.LastErrors, e => e.Path == "$.triggers[0].hotkey");

            // Updating the conflicting trigger to a clean hotkey enables Update, clears errors, and lets Apply succeed.
            hotkeyInput.Text = "Ctrl+Alt+F14";
            Assert.True(updateButton.Enabled);
            Assert.True(addButton.Enabled);
            updateButton.PerformClick();

            Assert.Empty(page.ValidatePage());
            Assert.Contains("No external hotkey conflicts", conflictLabel.Text, StringComparison.Ordinal);
            var fixedOutcome = controller.Apply();
            Assert.True(fixedOutcome.IsSuccess);
            Assert.NotNull(services.LastSavedDraft);
            Assert.Equal("Ctrl+Alt+F14", Assert.Single(services.LastSavedDraft!.Triggers).Hotkey);

            // Removing a conflicting trigger also clears ValidatePage and lets Apply succeed.
            services.LoadResultToReturn = SettingsDocumentValidation.Validate(initialDoc);
            controller.Load();
            Assert.NotEmpty(page.ValidatePage());
            Assert.True(removeButton.Enabled);
            removeButton.PerformClick();

            Assert.Empty(page.ValidatePage());
            var removedOutcome = controller.Apply();
            Assert.True(removedOutcome.IsSuccess);
            Assert.Empty(services.LastSavedDraft!.Triggers);
        });
    }

    [Fact]
    public void ConflictChecker_WhenCheckerThrows_DoesNotCrashValidatePage()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices
            {
                ConflictChecker = new ThrowingConflictChecker(),
            };

            using var page = new ShortcutsPage(services, _ => null);
            page.LoadFromConfig(new ConfigDocument
            {
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "F13", Action = "mic.toggle" },
                },
            });

            var conflictLabel = FindControl<Label>(page, c => c.AccessibleName == "Hotkey conflict warnings")!;
            Assert.Contains("Conflict check unavailable", conflictLabel.Text, StringComparison.Ordinal);
            Assert.Empty(page.ValidatePage());
        });
    }

    [Fact]
    public async Task TriggerInputs_FlushCleanlyOnRowSwitchDeselectAndClearButton()
    {
        var services = new FakePreviewServices((_, _, _) => Task.FromResult(new ActionResult
        {
            ActionId = "mic.toggle",
            DeviceKey = "mic",
            Layer = ActionLayer.UserSession,
            Status = ActionStatus.Ok,
            Mechanism = "core-audio",
            Duration = TimeSpan.FromMilliseconds(5),
            VerifiedState = "muted",
            Message = "Muted.",
        }));

        await RunOnStaAsync(async () =>
        {
            using var page = new ShortcutsPage(services, _ => null);
            using var form = new SettingsForm(
                services,
                new ISettingsPage[] { page },
                confirmDiscard: (_, _) => true,
                ownsPages: false);
            form.Show();

            page.LoadFromConfig(new ConfigDocument
            {
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.toggle" },
                    new ConfigTrigger { Hotkey = "F13", Action = "missing.action" },
                },
            });

            var triggersList = FindControl<ListView>(page, c => c.AccessibleName == "Triggers list")!;
            var captureBox = FindControl<HotkeyCaptureBox>(page, c => c.AccessibleName == "Trigger hotkey")!;
            var actionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;
            var modeCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action mode")!;
            var previewLabel = FindControl<Label>(page, c => c.AccessibleName == "Action test result")!;
            var previewButton = FindButton(page, "Preview trigger action");
            var addButton = FindButton(page, "Add trigger");
            var updateButton = FindButton(page, "Update trigger");
            var removeButton = FindButton(page, "Remove trigger");
            var clearButton = FindButton(page, "Clear trigger inputs");

            // Preview button text & accessible description preserved.
            Assert.Equal("Preview / Test", previewButton.Text);
            Assert.Contains("does not simulate pressing the shortcut key", previewButton.AccessibleDescription, StringComparison.Ordinal);

            // Browse filter includes *.ps1 alongside *.exe and expanded audio extensions.
            var launchFilter = ShortcutsPage.GetBrowseFileFilter(isLaunch: true);
            Assert.Contains("*.exe;*.ps1", launchFilter, StringComparison.Ordinal);
            Assert.Contains("PowerShell Scripts (*.ps1)|*.ps1", launchFilter, StringComparison.Ordinal);
            var audioFilter = ShortcutsPage.GetBrowseFileFilter(isLaunch: false);
            Assert.Contains("*.wav;*.mp3;*.m4a;*.aac;*.wma;*.flac", audioFilter, StringComparison.Ordinal);

            // Row 0 selected: Add disabled (duplicate), Update enabled when action changes.
            Assert.Equal("Ctrl+Alt+M", captureBox.HotkeyText);
            Assert.Equal("mic", actionCombo.SelectedItem);
            Assert.Equal(ConfigActionVerb.Toggle, modeCombo.SelectedItem);
            Assert.False(addButton.Enabled);
            actionCombo.SelectedItem = "camera";
            Assert.True(updateButton.Enabled);

            // Run preview to populate previewResultLabel, then arm recording + capture error.
            await page.PreviewSelectedActionAsync();
            Assert.Contains("Ok", previewLabel.Text, StringComparison.Ordinal);
            captureBox.SetRecording(true);
            Assert.True(captureBox.HandleCaptureKeyDown(Keys.M));
            Assert.NotNull(captureBox.LastCaptureError);
            Assert.False(updateButton.Enabled);

            // Row switch to row 1 (with unknown action): disarms recording, clears error & preview, sets empty action selection.
            page.SelectTrigger(1);
            Assert.False(captureBox.IsRecording);
            Assert.Null(captureBox.LastCaptureError);
            Assert.Equal("F13", captureBox.HotkeyText);
            Assert.Equal(-1, actionCombo.SelectedIndex);
            Assert.False(modeCombo.Enabled);
            Assert.Equal(string.Empty, previewLabel.Text);
            Assert.False(updateButton.Enabled);

            // Switch back to row 0, run preview, arm recording, then deselect via SelectedItems.Clear().
            page.SelectTrigger(0);
            await page.PreviewSelectedActionAsync();
            Assert.NotEmpty(previewLabel.Text);
            captureBox.SetRecording(true);
            Assert.True(captureBox.HandleCaptureKeyDown(Keys.Control | Keys.ControlKey));

            triggersList.SelectedItems.Clear();
            Assert.False(captureBox.IsRecording);
            Assert.Null(captureBox.LastCaptureError);
            Assert.Equal(string.Empty, captureBox.HotkeyText);
            Assert.Equal(string.Empty, previewLabel.Text);
            Assert.False(addButton.Enabled);
            Assert.False(updateButton.Enabled);
            Assert.False(removeButton.Enabled);

            // Select row 0 again, run preview, arm recording + capture error, and click Clear button.
            page.SelectTrigger(0);
            await page.PreviewSelectedActionAsync();
            Assert.NotEmpty(previewLabel.Text);
            captureBox.SetRecording(true);
            Assert.True(captureBox.HandleCaptureKeyDown(Keys.M));
            Assert.NotNull(captureBox.LastCaptureError);

            clearButton.PerformClick();
            Assert.Empty(triggersList.SelectedItems);
            Assert.False(captureBox.IsRecording);
            Assert.Null(captureBox.LastCaptureError);
            Assert.Equal(string.Empty, captureBox.HotkeyText);
            Assert.Equal(string.Empty, previewLabel.Text);
            Assert.False(addButton.Enabled);
            Assert.False(updateButton.Enabled);
            Assert.False(removeButton.Enabled);
        });
    }

    [Fact]
    public async Task PreviewSelectedAction_RunsActionAsyncWithUiTestTriggerDisplaysResultAndGuardsBusy()
    {
        var tcs = new TaskCompletionSource<ActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;
        string? capturedActionId = null;
        string? capturedTrigger = null;

        var services = new FakePreviewServices((actionId, trigger, _) =>
        {
            Interlocked.Increment(ref callCount);
            capturedActionId = actionId;
            capturedTrigger = trigger;
            return tcs.Task;
        });

        ShortcutsPage? page = null;
        Task? firstRun = null;

        await RunOnStaAsync(async () =>
        {
            page = new ShortcutsPage(services, _ => null);
            page.LoadFromConfig(new ConfigDocument
            {
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.toggle" },
                },
            });

            var previewButton = FindButton(page, "Preview trigger action");
            var resultLabel = FindControl<Label>(page, c => c.AccessibleName == "Action test result")!;

            firstRun = page.PreviewSelectedActionAsync();
            Assert.False(previewButton.Enabled);
            Assert.Contains("Testing 'Microphone \u2014 Toggle'", resultLabel.Text, StringComparison.Ordinal);

            // Second call while busy must be ignored.
            await page.PreviewSelectedActionAsync();
            Assert.Equal(1, Volatile.Read(ref callCount));

            tcs.SetResult(new ActionResult
            {
                ActionId = "mic.toggle",
                DeviceKey = "mic",
                Layer = ActionLayer.UserSession,
                Status = ActionStatus.Ok,
                Mechanism = "core-audio",
                Duration = TimeSpan.FromMilliseconds(12),
                VerifiedState = "muted",
                Message = "Microphone muted.",
            });

            await firstRun;

            Assert.Equal("mic.toggle", capturedActionId);
            Assert.Equal("ui-test", capturedTrigger);
            Assert.True(previewButton.Enabled);
            Assert.Contains("Ok", resultLabel.Text, StringComparison.Ordinal);
            Assert.Contains("muted", resultLabel.Text, StringComparison.Ordinal);

            page.Dispose();
        });
    }

    [Fact]
    public void RoundTripEditAndSave_PreservesNonCustomActionsAndSavesTriggersAndCustomActions()
    {
        StaTestRunner.Run(() =>
        {
            var initialDoc = new ConfigDocument
            {
                Settings = new ConfigSettings { Autostart = true },
                Actions = new[]
                {
                    new ConfigAction { Id = "mic.off", Type = ConfigActionType.Device, Device = "auto" },
                    new ConfigAction { Id = "camera.off", Type = ConfigActionType.Device, Device = "Integrated Webcam" },
                    new ConfigAction { Id = "panic.all", Type = ConfigActionType.Panic },
                    new ConfigAction { Id = "panic.restore", Type = ConfigActionType.Panic },
                },
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.off" },
                },
            };

            var services = new FakeSettingsHostServices
            {
                LoadResultToReturn = SettingsDocumentValidation.Validate(initialDoc),
            };

            var browseCalls = 0;
            using var page = new ShortcutsPage(
                services,
                browseFile: _ =>
                {
                    browseCalls++;
                    return browseCalls == 1
                        ? @"C:\Windows\System32\notepad.exe"
                        : @"C:\Windows\Media\Windows Notify System Generic.wav";
                });

            using var controller = new SettingsSessionController(services, new ISettingsPage[] { page });
            controller.Load();
            Assert.False(controller.HasUnsavedChanges);

            // Add Launch action using Browse delegate
            var actionIdBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action id")!;
            var actionTypeCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Custom action type")!;
            var actionArgsBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action arguments")!;
            var browseButton = FindButton(page, "Browse action file");
            var addActionButton = FindButton(page, "Add custom action");

            actionIdBox.Text = "launch.notes";
            actionTypeCombo.SelectedItem = ConfigActionType.Launch;
            browseButton.PerformClick();
            actionArgsBox.Text = "--flag \"hello world\"";
            addActionButton.PerformClick();

            // Add Audio action using Browse delegate
            actionIdBox.Text = "audio.alert";
            actionTypeCombo.SelectedItem = ConfigActionType.Audio;
            browseButton.PerformClick();
            addActionButton.PerformClick();

            Assert.Equal(2, browseCalls);

            // Add a trigger bound to the new custom Launch action + F14 standalone
            var hotkeyInput = FindControl<TextBox>(page, c => c.AccessibleName == "Hotkey input")!;
            var triggerActionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;
            var addTriggerButton = FindButton(page, "Add trigger");

            hotkeyInput.Text = "F14";
            triggerActionCombo.SelectedItem = "launch.notes";
            addTriggerButton.PerformClick();

            // Update the existing first trigger to panic.restore
            var updateTriggerButton = FindButton(page, "Update trigger");
            page.SelectTrigger(0);
            triggerActionCombo.SelectedItem = "panic.restore";
            updateTriggerButton.PerformClick();

            Assert.True(controller.HasUnsavedChanges);
            var outcome = controller.Apply();

            Assert.True(outcome.IsSuccess);
            Assert.False(controller.HasUnsavedChanges);
            Assert.NotNull(services.LastSavedDraft);

            var saved = services.LastSavedDraft!;
            // Preserved non-custom Device & Panic actions untouched
            Assert.Contains(saved.Actions, a => a.Id == "mic.off" && a.Type == ConfigActionType.Device && a.Device == "auto");
            Assert.Contains(saved.Actions, a => a.Id == "camera.off" && a.Type == ConfigActionType.Device && a.Device == "Integrated Webcam");
            Assert.Contains(saved.Actions, a => a.Id == "panic.all" && a.Type == ConfigActionType.Panic);
            Assert.Contains(saved.Actions, a => a.Id == "panic.restore" && a.Type == ConfigActionType.Panic);

            // Custom Launch & Audio saved
            var savedLaunch = Assert.Single(saved.Actions, a => a.Id == "launch.notes");
            Assert.Equal(ConfigActionType.Launch, savedLaunch.Type);
            Assert.Equal(@"C:\Windows\System32\notepad.exe", savedLaunch.Executable);
            Assert.Equal(new[] { "--flag", "hello world" }, savedLaunch.Arguments);

            var savedAudio = Assert.Single(saved.Actions, a => a.Id == "audio.alert");
            Assert.Equal(ConfigActionType.Audio, savedAudio.Type);
            Assert.Equal(@"C:\Windows\Media\Windows Notify System Generic.wav", savedAudio.File);

            // Triggers saved
            Assert.Equal(2, saved.Triggers.Count);
            Assert.Equal("panic.restore", saved.Triggers[0].Action);
            Assert.Equal("F14", saved.Triggers[1].Hotkey);
            Assert.Equal("launch.notes", saved.Triggers[1].Action);
        });
    }

    [Fact]
    public async Task PreviewSelectedAction_HandlesExceptionAndDisposeCancelsInFlightPreview()
    {
        var throwingServices = new FakePreviewServices((_, _, _) =>
            Task.FromException<ActionResult>(new InvalidOperationException("dispatcher offline")));

        await RunOnStaAsync(async () =>
        {
            using var page = new ShortcutsPage(throwingServices, _ => null);
            page.LoadFromConfig(new ConfigDocument
            {
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.toggle" },
                },
            });

            await page.PreviewSelectedActionAsync();

            var resultLabel = FindControl<Label>(page, c => c.AccessibleName == "Action test result")!;
            var previewButton = FindButton(page, "Preview trigger action");
            Assert.Contains("Action test failed: dispatcher offline", resultLabel.Text, StringComparison.Ordinal);
            Assert.True(previewButton.Enabled);
        });

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellableServices = new FakePreviewServices(async (_, _, ct) =>
        {
            started.TrySetResult();
            using var reg = ct.Register(() => observedCancelled.TrySetResult());
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new OperationCanceledException(ct);
        });

        await RunOnStaAsync(async () =>
        {
            var page = new ShortcutsPage(cancellableServices, _ => null);
            page.LoadFromConfig(new ConfigDocument
            {
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.toggle" },
                },
            });

            var pending = page.PreviewSelectedActionAsync();
            await started.Task;

            page.Dispose();
            await observedCancelled.Task;
            await pending;
        });
    }

    [Fact]
    public void UpdateAndRemoveCustomActionsAndTriggers_UpdatesValidationAndHostedForm()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new ShortcutsPage(services, _ => null);
            using var form = new SettingsForm(
                services,
                new ISettingsPage[] { page },
                confirmDiscard: (_, _) => true,
                ownsPages: false);

            form.Show();

            var actionIdBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action id")!;
            var actionPathBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action path")!;
            var addActionButton = FindButton(page, "Add custom action");
            var updateActionButton = FindButton(page, "Update custom action");
            var removeActionButton = FindButton(page, "Remove custom action");
            var customActionsList = FindControl<ListView>(page, c => c.AccessibleName == "Custom actions list")!;

            actionIdBox.Text = "launch.one";
            actionPathBox.Text = @"C:\Windows\System32\notepad.exe";
            addActionButton.PerformClick();

            var hotkeyInput = FindControl<TextBox>(page, c => c.AccessibleName == "Hotkey input")!;
            var triggerActionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;
            var addTriggerButton = FindButton(page, "Add trigger");
            var removeTriggerButton = FindButton(page, "Remove trigger");

            hotkeyInput.Text = "F15";
            triggerActionCombo.SelectedItem = "launch.one";
            addTriggerButton.PerformClick();

            // Update custom action executable
            customActionsList.Items[0].Selected = true;
            actionPathBox.Text = @"C:\Windows\System32\calc.exe";
            updateActionButton.PerformClick();
            Assert.Empty(page.ValidatePage());

            // Removing the custom action breaks the trigger binding until trigger is removed
            removeActionButton.PerformClick();
            var errors = page.ValidatePage();
            Assert.Contains(errors, e => e.Path == "$.triggers[0].action" && e.Message.Contains("launch.one", StringComparison.Ordinal));

            removeTriggerButton.PerformClick();
            Assert.Empty(page.ValidatePage());
            Assert.True(form.TrySaveAndClose());
        });
    }

    [Fact]
    public void ConflictChecker_CachesIdenticalComboSetsDuringTypingAndAlwaysChecksLiveOnValidatePage()
    {
        StaTestRunner.Run(() =>
        {
            var checker = new StubConflictChecker(_ => null);
            var services = new FakeSettingsHostServices
            {
                ConflictChecker = checker,
            };

            using var page = new ShortcutsPage(services, _ => null);
            page.LoadFromConfig(new ConfigDocument
            {
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.toggle" },
                },
            });

            var countAfterLoad = checker.CheckCallCount;
            Assert.Equal(1, countAfterLoad);

            var hotkeyInput = FindControl<TextBox>(page, c => c.AccessibleName == "Hotkey input")!;

            // Deselect and type partial/unparseable keystrokes: combo set is unchanged, so 0 new checks run.
            page.SelectTrigger(-1);
            Assert.Equal(countAfterLoad, checker.CheckCallCount);

            foreach (var partial in new[] { "C", "Ct", "Ctr", "Ctrl+" })
            {
                hotkeyInput.Text = partial;
                Assert.Equal(countAfterLoad, checker.CheckCallCount);
            }

            // Entering a new valid combo triggers exactly one live check.
            hotkeyInput.Text = "Ctrl+Alt+N";
            Assert.Equal(countAfterLoad + 1, checker.CheckCallCount);

            // Reordered modifiers with the same canonical combo hit the cache.
            hotkeyInput.Text = "Alt+Ctrl+N";
            Assert.Equal(countAfterLoad + 1, checker.CheckCallCount);

            // ValidatePage always performs a fresh live check.
            Assert.Empty(page.ValidatePage());
            Assert.Equal(countAfterLoad + 2, checker.CheckCallCount);

            Assert.Empty(page.ValidatePage());
            Assert.Equal(countAfterLoad + 3, checker.CheckCallCount);

            // OnNavigatedTo also invalidates and performs a fresh live check.
            page.OnNavigatedTo();
            Assert.Equal(countAfterLoad + 4, checker.CheckCallCount);
        });
    }

    [Fact]
    public void DarkTheme_PreservesLabelForeColorsAcrossValidationAndConflictUpdates()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices
            {
                ConflictChecker = new StubConflictChecker(combo =>
                    combo.Display == "Win+D"
                        ? new HotkeyConflict(combo, 1409, "Win+D is already registered by Windows.")
                        : null),
            };

            using var form = new Form();
            var _ = form.Handle;
            using var page = new ShortcutsPage(services, _ => null);
            form.Controls.Add(page);

            UiThemeApplier.Apply(form, UiTheme.Dark);

            var darkText = ColorTranslator.FromHtml(UiTheme.Dark.Text).ToArgb();
            var darkMutedText = ColorTranslator.FromHtml(UiTheme.Dark.MutedText).ToArgb();
            var darkWarningText = ColorTranslator.FromHtml(UiTheme.Dark.WarningText).ToArgb();
            var darkErrorText = ColorTranslator.FromHtml(UiTheme.Dark.ErrorText).ToArgb();

            var captureBox = FindControl<HotkeyCaptureBox>(page, c => c.AccessibleName == "Trigger hotkey")!;
            var hotkeyInput = FindControl<TextBox>(page, c => c.AccessibleName == "Hotkey input")!;
            var actionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;
            var validationLabel = FindControl<Label>(page, c => c.AccessibleName == "Trigger validation status")!;
            var conflictLabel = FindControl<Label>(page, c => c.AccessibleName == "Hotkey conflict warnings")!;
            var customActionLabel = FindControl<Label>(page, c => c.AccessibleName == "Custom action validation status")!;
            var actionIdBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action id")!;

            page.LoadFromConfig(new ConfigDocument
            {
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.toggle" },
                },
            });

            Assert.Equal(darkMutedText, validationLabel.ForeColor.ToArgb());
            Assert.Equal(darkMutedText, conflictLabel.ForeColor.ToArgb());
            Assert.Equal(darkMutedText, customActionLabel.ForeColor.ToArgb());
            Assert.NotEqual(darkText, validationLabel.ForeColor.ToArgb());
            Assert.NotEqual(darkText, conflictLabel.ForeColor.ToArgb());

            // Right-click while recording shows Dark WarningText (amber, not white).
            captureBox.SetRecording(true);
            Assert.True(captureBox.HandleCaptureMouseDown(MouseButtons.Right));
            Assert.Equal(HotkeyCaptureBox.RightClickNotSupportedMessage, validationLabel.Text);
            Assert.Equal(darkWarningText, validationLabel.ForeColor.ToArgb());
            Assert.NotEqual(darkText, validationLabel.ForeColor.ToArgb());
            captureBox.SetRecording(false);

            // Invalid hotkey input switches triggerValidationLabel to Dark ErrorText (red, not white).
            page.SelectTrigger(-1);
            hotkeyInput.Text = "M";
            Assert.Equal(darkErrorText, validationLabel.ForeColor.ToArgb());
            Assert.NotEqual(darkText, validationLabel.ForeColor.ToArgb());

            // External conflict switches conflictWarningLabel to Dark ErrorText, while duplicate action shows Dark WarningText
            // and switching to an unassigned action restores triggerValidationLabel to MutedText.
            hotkeyInput.Text = "Win+D";
            Assert.Equal(darkWarningText, validationLabel.ForeColor.ToArgb());
            actionCombo.SelectedItem = "camera";
            Assert.Equal(darkMutedText, validationLabel.ForeColor.ToArgb());
            Assert.Equal(darkErrorText, conflictLabel.ForeColor.ToArgb());
            Assert.NotEqual(darkText, conflictLabel.ForeColor.ToArgb());

            // Invalid custom action input switches customActionValidationLabel to Dark ErrorText, then back to MutedText.
            actionIdBox.Text = "Invalid_ID";
            Assert.Equal(darkErrorText, customActionLabel.ForeColor.ToArgb());
            actionIdBox.Text = string.Empty;
            Assert.Equal(darkMutedText, customActionLabel.ForeColor.ToArgb());
        });
    }

    [Fact]
    public void NamedProfiles_AppearInTriggerActionSelectorAndValidateTriggersCleanly()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new ShortcutsPage(services);

            var doc = new ConfigDocument
            {
                Profiles = new[]
                {
                    new ConfigProfile
                    {
                        Id = "profile.meeting",
                        Name = "Meeting Privacy",
                        Includes = new[] { ConfigProfileTarget.Mic, ConfigProfileTarget.Screen },
                    },
                },
            };

            page.LoadFromConfig(doc);

            var actionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;
            var hotkeyInput = FindControl<TextBox>(page, c => c.AccessibleName == "Hotkey input")!;
            Assert.Contains("profile.meeting", actionCombo.Items.Cast<string>());

            hotkeyInput.Text = "Ctrl+Alt+F9";
            actionCombo.SelectedItem = "profile.meeting";
            FindButton(page, "Add trigger").PerformClick();

            Assert.Empty(page.ValidatePage());
            var applied = page.ApplyToConfig(doc);
            var trigger = Assert.Single(applied.Triggers);
            Assert.Equal("profile.meeting", trigger.Action);
            Assert.Single(applied.GetProfiles());

            // Custom actions cannot hijack an existing profile ID.
            var actionIdBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action id")!;
            var actionPathBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action path")!;
            actionIdBox.Text = "profile.meeting";
            actionPathBox.Text = @"C:\Windows\System32\notepad.exe";
            FindButton(page, "Add custom action").PerformClick();

            var errors = page.ValidatePage();
            Assert.Contains(errors, e => e.Message.Contains("duplicate action id 'profile.meeting'", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void PanicActionIds_DisplayFriendlyLockdownLabelsWhileSavingCanonicalIds()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new ShortcutsPage(services, _ => null);

            page.LoadFromConfig(new ConfigDocument
            {
                Actions = new[]
                {
                    new ConfigAction { Id = "panic.all", Type = ConfigActionType.Panic },
                    new ConfigAction { Id = "panic.restore", Type = ConfigActionType.Panic },
                },
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+P", Action = "panic.all" },
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+R", Action = "panic.restore" },
                },
            });

            var triggersList = FindControl<ListView>(page, c => c.AccessibleName == "Triggers list")!;
            var actionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;

            Assert.Equal("Lockdown All", triggersList.Items[0].SubItems[1].Text);
            Assert.Equal("End Lockdown / Restore All", triggersList.Items[1].SubItems[1].Text);
            Assert.Equal("Lockdown All", actionCombo.GetItemText("panic.all"));
            Assert.Equal("End Lockdown / Restore All", actionCombo.GetItemText("panic.restore"));

            var saved = page.ApplyToConfig(new ConfigDocument());
            Assert.Equal("panic.all", saved.Triggers[0].Action);
            Assert.Equal("panic.restore", saved.Triggers[1].Action);
        });
    }

    [Fact]
    public void DuplicateActionAssignment_ShowsNonBlockingWarningAndAllowsSavingBothTriggers()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new ShortcutsPage(services, _ => null);

            page.LoadFromConfig(new ConfigDocument
            {
                Actions = new[]
                {
                    new ConfigAction { Id = "mic.toggle", Type = ConfigActionType.Device, Device = "auto" },
                },
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.toggle" },
                },
            });

            var triggersList = FindControl<ListView>(page, c => c.AccessibleName == "Triggers list")!;
            var clearButton = FindButton(page, "Clear trigger inputs");
            var addButton = FindButton(page, "Add trigger");
            var hotkeyInput = FindControl<TextBox>(page, c => c.AccessibleName == "Hotkey input")!;
            var actionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;
            var modeCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action mode")!;
            var validationLabel = FindControl<Label>(page, c => c.AccessibleName == "Trigger validation status")!;

            clearButton.PerformClick();
            hotkeyInput.Text = "F14";
            actionCombo.SelectedItem = "mic";
            modeCombo.SelectedItem = ConfigActionVerb.Off;
            Assert.DoesNotContain("Warning:", validationLabel.Text, StringComparison.Ordinal);

            modeCombo.SelectedItem = ConfigActionVerb.Toggle;

            Assert.Contains("Warning:", validationLabel.Text, StringComparison.Ordinal);
            Assert.Contains("Microphone \u2014 Toggle", validationLabel.Text, StringComparison.Ordinal);
            Assert.Contains("Ctrl+Alt+M", validationLabel.Text, StringComparison.Ordinal);
            Assert.True(addButton.Enabled);
            Assert.Empty(page.ValidatePage());

            addButton.PerformClick();

            Assert.Equal(2, triggersList.Items.Count);
            Assert.Equal("Valid \u2014 duplicate action", triggersList.Items[0].SubItems[2].Text);
            Assert.Equal("Valid \u2014 duplicate action", triggersList.Items[1].SubItems[2].Text);

            var saved = page.ApplyToConfig(new ConfigDocument());
            Assert.Equal(2, saved.Triggers.Count);
            Assert.All(saved.Triggers, trigger => Assert.Equal("mic.toggle", trigger.Action));
        });
    }

    [Fact]
    public void ActionAndModeSelectors_ComposeAndDecomposeCanonicalIdsAcrossBuiltInTargets()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new ShortcutsPage(services, _ => null);

            page.LoadFromConfig(new ConfigDocument
            {
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.off" },
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+C", Action = "camera.on" },
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+S", Action = "screen.toggle" },
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+W", Action = "wifi.off" },
                },
            });

            var triggersList = FindControl<ListView>(page, c => c.AccessibleName == "Triggers list")!;
            var actionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;
            var modeCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action mode")!;
            var hotkeyInput = FindControl<TextBox>(page, c => c.AccessibleName == "Hotkey input")!;
            var addButton = FindButton(page, "Add trigger");
            var updateButton = FindButton(page, "Update trigger");

            Assert.Equal("Microphone \u2014 Off", triggersList.Items[0].SubItems[1].Text);
            Assert.Equal("Camera \u2014 On", triggersList.Items[1].SubItems[1].Text);
            Assert.Equal("Privacy Curtain \u2014 Toggle", triggersList.Items[2].SubItems[1].Text);
            Assert.Equal("WiFi \u2014 Off", triggersList.Items[3].SubItems[1].Text);

            page.SelectTrigger(1);
            Assert.Equal("camera", actionCombo.SelectedItem);
            Assert.Equal(ConfigActionVerb.On, modeCombo.SelectedItem);

            page.SelectTrigger(2);
            Assert.Equal("screen", actionCombo.SelectedItem);
            Assert.Equal(ConfigActionVerb.Toggle, modeCombo.SelectedItem);

            page.SelectTrigger(3);
            Assert.Equal("wifi", actionCombo.SelectedItem);
            Assert.Equal(ConfigActionVerb.Off, modeCombo.SelectedItem);

            modeCombo.SelectedItem = ConfigActionVerb.Toggle;
            updateButton.PerformClick();

            FindButton(page, "Clear trigger inputs").PerformClick();
            hotkeyInput.Text = "Ctrl+Alt+B";
            actionCombo.SelectedItem = "bluetooth";
            modeCombo.SelectedItem = ConfigActionVerb.Off;
            addButton.PerformClick();

            var saved = page.ApplyToConfig(new ConfigDocument());
            Assert.Equal(
                new[] { "mic.off", "camera.on", "screen.toggle", "wifi.toggle", "bluetooth.off" },
                saved.Triggers.Select(static t => t.Action).ToArray());
        });
    }

    [Fact]
    public void ActionModeSelector_EnablesOnlyForToggleableBuiltInTargets()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new ShortcutsPage(services, _ => null);

            page.LoadFromConfig(new ConfigDocument
            {
                Actions = new[]
                {
                    new ConfigAction
                    {
                        Id = "launch.notes",
                        Type = ConfigActionType.Launch,
                        Executable = @"C:\Windows\System32\notepad.exe",
                    },
                },
                Profiles = new[]
                {
                    new ConfigProfile
                    {
                        Id = "profile.meeting",
                        Name = "Meeting",
                        Includes = new[] { ConfigProfileTarget.Mic, ConfigProfileTarget.Screen },
                    },
                },
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+U", Action = "unknown.action" },
                },
            });

            var actionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;
            var modeCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action mode")!;

            // Unknown action selected -> ComboBox has no match and Mode is disabled.
            Assert.Equal(-1, actionCombo.SelectedIndex);
            Assert.False(modeCombo.Enabled);

            foreach (var toggleable in new[] { "mic", "camera", "bluetooth", "wifi", "ethernet", "screen" })
            {
                actionCombo.SelectedItem = toggleable;
                Assert.True(modeCombo.Enabled, $"Expected Mode enabled for {toggleable}");
            }

            foreach (var standalone in new[] { ConfigActionCatalog.PanicAll, ConfigActionCatalog.PanicRestore, "profile.meeting", "launch.notes" })
            {
                actionCombo.SelectedItem = standalone;
                Assert.False(modeCombo.Enabled, $"Expected Mode disabled for {standalone}");
            }
        });
    }

    [Fact]
    public void PerActionDevicePicker_SavesAndReloadsSpecificDeviceTargetPerActionId()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices
            {
                HardwareSnapshotToReturn = new HardwareInventorySnapshot(
                    new Dictionary<ConfigDeviceKind, HardwareFamilyInventory>
                    {
                        [ConfigDeviceKind.Wifi] = new HardwareFamilyInventory(
                            ConfigDeviceKind.Wifi,
                            new[]
                            {
                                new HardwareDeviceEntry("Wi-Fi", "Intel Wi-Fi 6", "Connected"),
                            }),
                    },
                    DateTimeOffset.UtcNow),
            };
            using var page = new ShortcutsPage(services, _ => null);

            page.LoadFromConfig(new ConfigDocument
            {
                Actions = new[]
                {
                    new ConfigAction
                    {
                        Id = "camera.off",
                        Type = ConfigActionType.Device,
                        Device = @"USB\VID_046D\CAM_1",
                    },
                },
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+C", Action = "camera.off" },
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+L", Action = ConfigActionCatalog.PanicAll },
                },
            });
            page.OnNavigatedTo();

            var actionCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action")!;
            var modeCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger action mode")!;
            var deviceCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Trigger target device")!;
            var triggersList = FindControl<ListView>(page, c => c.AccessibleName == "Triggers list")!;

            // First trigger is camera.off -> device picker is enabled and displays saved ID.
            Assert.True(deviceCombo.Enabled);
            Assert.Contains(@"USB\VID_046D\CAM_1", deviceCombo.SelectedItem?.ToString(), StringComparison.Ordinal);

            // Second trigger is Lockdown All -> device picker disables cleanly.
            page.SelectTrigger(1);
            Assert.False(deviceCombo.Enabled);

            // Select wifi + Toggle -> Wi-Fi device choice appears and persists to ConfigAction.Device.
            actionCombo.SelectedItem = "wifi";
            modeCombo.SelectedItem = ConfigActionVerb.Toggle;
            Assert.True(deviceCombo.Enabled);
            Assert.True(deviceCombo.Items.Count >= 2);
            deviceCombo.SelectedIndex = 1;

            var applied = page.ApplyToConfig(new ConfigDocument());
            var wifiAction = Assert.Single(applied.Actions, a => a.Id == "wifi.toggle");
            Assert.Equal("Wi-Fi", wifiAction.Device);
            var camAction = Assert.Single(applied.Actions, a => a.Id == "camera.off");
            Assert.Equal(@"USB\VID_046D\CAM_1", camAction.Device);
        });
    }

    [Fact]
    public void LaunchActionWithDocumentOrFolderTargetAndArguments_FailsValidationAndClearsWhenArgumentsCleared()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new ShortcutsPage(services, _ => null);

            page.LoadFromConfig(new ConfigDocument());

            var actionIdBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action id")!;
            var actionTypeCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Custom action type")!;
            var actionPathBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action path")!;
            var actionArgsBox = FindControl<TextBox>(page, c => c.AccessibleName == "Custom action arguments")!;
            var addActionButton = FindButton(page, "Add custom action");
            var updateActionButton = FindButton(page, "Update custom action");
            var customActionsList = FindControl<ListView>(page, c => c.AccessibleName == "Custom actions list")!;

            actionIdBox.Text = "launch.notes";
            actionTypeCombo.SelectedItem = ConfigActionType.Launch;
            actionPathBox.Text = @"C:\Docs\notes.txt";
            actionArgsBox.Text = "--line 5";
            addActionButton.PerformClick();

            var errors = page.ValidatePage();
            Assert.Contains(errors, e =>
                e.Path == "$.actions[0].arguments"
                && e.Message.Contains(".exe and .ps1", StringComparison.Ordinal));

            customActionsList.Items[0].Selected = true;
            actionArgsBox.Text = string.Empty;
            updateActionButton.PerformClick();

            Assert.Empty(page.ValidatePage());

            var folderDraft = new[]
            {
                new ShortcutsValidation.CustomActionDraft(
                    new ConfigAction
                    {
                        Id = "launch.dir",
                        Type = ConfigActionType.Launch,
                        Executable = @"C:\Tools\Scripts",
                        Arguments = new[] { "--bad" },
                    },
                    ArgumentsParseError: null),
            };
            var directErrors = ShortcutsValidation.ValidateAll(folderDraft, Array.Empty<ConfigAction>(), Array.Empty<ConfigTrigger>());
            Assert.Contains(directErrors, e => e.Path == "$.actions[0].arguments");
        });
    }

    private static Task RunOnStaAsync(Func<Task> action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            var syncContext = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(syncContext);
            try
            {
                var task = action();
                while (!task.IsCompleted)
                {
                    Application.DoEvents();
                    Thread.Sleep(5);
                }

                task.GetAwaiter().GetResult();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
            finally
            {
                syncContext.Dispose();
            }
        })
        {
            IsBackground = true,
            Name = "DeviceControl.ShortcutsAsyncTests.STA",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private static Button FindButton(Control root, string accessibleName)
    {
        var button = FindControl<Button>(root, c => c.AccessibleName == accessibleName);
        Assert.NotNull(button);
        return button!;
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

    private sealed class StubConflictChecker : IHotkeyConflictChecker
    {
        private readonly Func<HotkeyCombo, HotkeyConflict?> selector;
        private int checkCallCount;

        public StubConflictChecker(Func<HotkeyCombo, HotkeyConflict?> selector)
        {
            this.selector = selector;
        }

        public int CheckCallCount => Volatile.Read(ref checkCallCount);

        public HotkeyConflictReport Check(IEnumerable<HotkeyCombo> combos)
        {
            Interlocked.Increment(ref checkCallCount);
            var conflicts = new List<HotkeyConflict>();
            foreach (var combo in combos)
            {
                if (selector(combo) is { } conflict)
                {
                    conflicts.Add(conflict);
                }
            }

            return conflicts.Count == 0
                ? HotkeyConflictReport.Clean
                : new HotkeyConflictReport(conflicts);
        }
    }

    private sealed class ThrowingConflictChecker : IHotkeyConflictChecker
    {
        public HotkeyConflictReport Check(IEnumerable<HotkeyCombo> combos) =>
            throw new InvalidOperationException("probe thread timed out");
    }

    private sealed class FakePreviewServices : ISettingsHostServices
    {
        private readonly Func<string, string, CancellationToken, Task<ActionResult>> runHandler;

        public FakePreviewServices(Func<string, string, CancellationToken, Task<ActionResult>> runHandler)
        {
            this.runHandler = runHandler;
        }

        public string ConfigPath => @"C:\temp\config.json";
        public string AppLogDirectory => @"C:\temp\applogs";
        public string ServiceLogDirectory => @"C:\temp\servicelogs";
        public DeviceControl.Core.Status.ActionStatusTracker StatusTracker { get; } = new();
        public IHotkeyConflictChecker ConflictChecker { get; } = new CleanConflictChecker();

        public ConfigLoadResult LoadConfig() => ConfigLoader.Parse("{\"schemaVersion\":1}");
        public ConfigLoadResult ValidateConfig(ConfigDocument draft) => SettingsDocumentValidation.Validate(draft);
        public SettingsSaveOutcome SaveAndReload(ConfigDocument draft) =>
            throw new NotSupportedException();
        public Task<ActionResult> RunActionAsync(string actionId, string trigger, CancellationToken cancellationToken) =>
            runHandler(actionId, trigger, cancellationToken);
        public ValueTask<DeviceControl.App.Windows.Recovery.RecoveryRestoreOutcome> RestoreAllAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(DeviceControl.App.Windows.Recovery.RecoveryRestoreOutcome.FromCounts(0, 0, 0, 0, null));

        private sealed class CleanConflictChecker : IHotkeyConflictChecker
        {
            public HotkeyConflictReport Check(IEnumerable<HotkeyCombo> combos) => HotkeyConflictReport.Clean;
        }
    }
}
