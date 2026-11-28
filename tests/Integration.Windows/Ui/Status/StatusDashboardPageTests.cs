using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Ui;
using DeviceControl.App.Windows.Ui.Status;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.Status;

public sealed class StatusDashboardPageTests
{
    [Fact]
    public void PageMetadataAndConfigLifecycle_AreReadOnlyAndNeverDirty()
    {
        StaTestRunner.Run(() =>
        {
            var services = new RecordingStatusHostServices();
            using var page = new StatusDashboardPage(services);

            Assert.Equal("status", page.PageId);
            Assert.Equal("Status", page.Title);
            Assert.Equal(10, page.SortOrder);
            Assert.Equal(AutoScaleMode.Dpi, page.AutoScaleMode);
            Assert.False(page.IsDirty);

            var dirtyChangedCount = 0;
            page.DirtyChanged += (_, _) => dirtyChangedCount++;

            var doc = new ConfigDocument
            {
                Settings = new ConfigSettings { Autostart = true },
            };

            page.LoadFromConfig(doc);
            var applied = page.ApplyToConfig(doc);

            Assert.Same(doc, applied);
            Assert.Empty(page.ValidatePage());
            Assert.False(page.IsDirty);
            Assert.Equal(0, dirtyChangedCount);
        });
    }

    [Fact]
    public void InitialRender_DisplaysUnknownForAllFiveV1Families()
    {
        StaTestRunner.Run(() =>
        {
            var services = new RecordingStatusHostServices();
            using var page = new StatusDashboardPage(services);

            foreach (var family in ActionStatusSnapshot.V1Families)
            {
                Assert.Equal("Unknown", FindLabel(page, $"stateBadge_{family}").Text);
                Assert.Equal("Mechanism: \u2014", FindLabel(page, $"mechanismLabel_{family}").Text);
                Assert.Equal("Updated: \u2014", FindLabel(page, $"updatedAtLabel_{family}").Text);
                Assert.Equal("Duration: \u2014", FindLabel(page, $"durationLabel_{family}").Text);
                Assert.Contains("No operations recorded yet", FindLabel(page, $"resultLabel_{family}").Text, StringComparison.Ordinal);
            }
        });
    }

    [Fact]
    public void TrackerCompletions_RenderVerifiedOnOffUnknownStateMechanismTimestampAndDuration()
    {
        StaTestRunner.Run(() =>
        {
            var services = new RecordingStatusHostServices();
            using var page = new StatusDashboardPage(services);

            var micTime = new DateTimeOffset(2026, 11, 24, 14, 5, 9, TimeSpan.Zero);
            services.StatusTracker.OnCompleted(new ActionCompleted
            {
                Timestamp = micTime,
                ActionId = "mic.off",
                DeviceKey = "mic",
                Trigger = "ui",
                Layer = ActionLayer.UserSession,
                Duration = TimeSpan.FromMilliseconds(42),
                Result = new ActionResult
                {
                    ActionId = "mic.off",
                    DeviceKey = "mic",
                    Layer = ActionLayer.UserSession,
                    Status = ActionStatus.Ok,
                    Mechanism = "coreaudio-endpoint",
                    Duration = TimeSpan.FromMilliseconds(42),
                    VerifiedState = "muted",
                    Message = "Microphone muted",
                    Detail = "Default capture endpoint",
                },
            });

            var camTime = new DateTimeOffset(2026, 11, 24, 14, 6, 30, TimeSpan.Zero);
            services.StatusTracker.OnCompleted(new ActionCompleted
            {
                Timestamp = camTime,
                ActionId = "camera.on",
                DeviceKey = "camera",
                Trigger = "hotkey",
                Layer = ActionLayer.L2Device,
                Duration = TimeSpan.FromSeconds(1.25),
                Result = new ActionResult
                {
                    ActionId = "camera.on",
                    DeviceKey = "camera",
                    Layer = ActionLayer.L2Device,
                    Status = ActionStatus.Ok,
                    Mechanism = "pnp-disable",
                    Duration = TimeSpan.FromSeconds(1.25),
                    VerifiedState = "enabled",
                    Message = "Camera enabled",
                },
            });

            Assert.Equal("Off", FindLabel(page, "stateBadge_Microphone").Text);
            Assert.Equal("Mechanism: coreaudio-endpoint", FindLabel(page, "mechanismLabel_Microphone").Text);
            Assert.Equal("Updated: 2026-11-24 14:05:09 UTC", FindLabel(page, "updatedAtLabel_Microphone").Text);
            Assert.Equal("Duration: 42 ms", FindLabel(page, "durationLabel_Microphone").Text);
            var micResultText = FindLabel(page, "resultLabel_Microphone").Text;
            Assert.Contains("Ok", micResultText, StringComparison.Ordinal);
            Assert.Contains("Microphone muted", micResultText, StringComparison.Ordinal);
            Assert.Contains("Default capture endpoint", micResultText, StringComparison.Ordinal);

            Assert.Equal("On", FindLabel(page, "stateBadge_Camera").Text);
            Assert.Equal("Mechanism: pnp-disable", FindLabel(page, "mechanismLabel_Camera").Text);
            Assert.Equal("Updated: 2026-11-24 14:06:30 UTC", FindLabel(page, "updatedAtLabel_Camera").Text);
            Assert.Equal("Duration: 1.25 s", FindLabel(page, "durationLabel_Camera").Text);

            Assert.Equal("Unknown", FindLabel(page, "stateBadge_Bluetooth").Text);
            Assert.Equal("Unknown", FindLabel(page, "stateBadge_Wifi").Text);
            Assert.Equal("Unknown", FindLabel(page, "stateBadge_Ethernet").Text);
        });
    }

    [Theory]
    [InlineData(ActionStatus.Failed, null, null, "Operation failed")]
    [InlineData(ActionStatus.Failed, ActionFailureKind.HandlerError, "off", "Handler threw")]
    [InlineData(ActionStatus.Failed, ActionFailureKind.ContractViolation, "muted", "Refused by policy")]
    [InlineData(ActionStatus.Failed, ActionFailureKind.TimedOut, null, "Timed out")]
    [InlineData(ActionStatus.Partial, null, "1 disabled, 1 failed", "Partial failure")]
    [InlineData(ActionStatus.Ok, null, null, "No readback returned")]
    [InlineData(ActionStatus.Ok, null, "   ", "Blank readback")]
    public void FailedRefusedPartialAndUnverifiedCompletions_NeverDisplayOff(
        ActionStatus status,
        ActionFailureKind? failure,
        string? verifiedState,
        string message)
    {
        StaTestRunner.Run(() =>
        {
            var services = new RecordingStatusHostServices();
            using var page = new StatusDashboardPage(services);

            services.StatusTracker.OnCompleted(new ActionCompleted
            {
                Timestamp = DateTimeOffset.UtcNow,
                ActionId = "mic.off",
                DeviceKey = "mic",
                Trigger = "ui",
                Layer = ActionLayer.UserSession,
                Duration = TimeSpan.FromMilliseconds(15),
                Result = new ActionResult
                {
                    ActionId = "mic.off",
                    DeviceKey = "mic",
                    Layer = ActionLayer.UserSession,
                    Status = status,
                    Mechanism = "coreaudio-endpoint",
                    Duration = TimeSpan.FromMilliseconds(15),
                    VerifiedState = verifiedState,
                    Message = message,
                    Failure = failure,
                },
            });

            var badge = FindLabel(page, "stateBadge_Microphone");
            Assert.NotEqual("Off", badge.Text);
            Assert.Equal("Unknown", badge.Text);

            var resultLabel = FindLabel(page, "resultLabel_Microphone");
            Assert.Contains(status.ToString(), resultLabel.Text, StringComparison.Ordinal);
            Assert.Contains(message, resultLabel.Text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ManualFamilyButtons_InvokeExpectedRunActionCallbacksAndDoNotInferStateLocally()
    {
        StaTestRunner.Run(() =>
        {
            var services = new RecordingStatusHostServices();
            using var page = new StatusDashboardPage(services);

            foreach (var family in ActionStatusSnapshot.V1Families)
            {
                foreach (var verb in new[] { ConfigActionVerb.Off, ConfigActionVerb.On, ConfigActionVerb.Toggle })
                {
                    var buttonName = $"{verb.ToString().ToLowerInvariant()}Button_{family}";
                    var button = FindButton(page, buttonName);
                    button.PerformClick();
                }
            }

            Assert.Equal(ActionStatusSnapshot.V1Families.Count * 3, services.RecordedActions.Count);

            var index = 0;
            foreach (var family in ActionStatusSnapshot.V1Families)
            {
                foreach (var verb in new[] { ConfigActionVerb.Off, ConfigActionVerb.On, ConfigActionVerb.Toggle })
                {
                    var expectedActionId = ConfigActionCatalog.DeviceActionId(family, verb);
                    Assert.Equal(expectedActionId, services.RecordedActions[index].ActionId);
                    Assert.Equal("ui", services.RecordedActions[index].Trigger);
                    index++;
                }

                // RunActionAsync did not publish to StatusTracker, so badge must remain Unknown.
                Assert.Equal("Unknown", FindLabel(page, $"stateBadge_{family}").Text);
            }
        });
    }

    [Fact]
    public void PanicAllAndRestoreAllButtons_InvokeCallbacksAndDisplayOutcomeInStatusStrip()
    {
        StaTestRunner.Run(() =>
        {
            var expectedOutcome = RecoveryRestoreOutcome.FromCounts(
                restored: 2,
                skipped: 1,
                failed: 0,
                remaining: 0,
                refusal: null);

            var services = new RecordingStatusHostServices
            {
                RestoreAllHandler = _ => ValueTask.FromResult(expectedOutcome),
            };
            using var page = new StatusDashboardPage(services);

            var panicButton = FindButton(page, "panicAllButton");
            panicButton.PerformClick();

            Assert.Single(services.RecordedActions);
            Assert.Equal(ConfigActionCatalog.PanicAll, services.RecordedActions[0].ActionId);
            Assert.Equal("ui", services.RecordedActions[0].Trigger);
            Assert.Contains(ConfigActionCatalog.PanicAll, page.StatusMessage, StringComparison.Ordinal);

            var restoreButton = FindButton(page, "restoreAllButton");
            restoreButton.PerformClick();

            Assert.Equal(1, services.RestoreAllCount);
            Assert.Equal(expectedOutcome.Describe(), page.StatusMessage);

            var statusStrip = FindControl<StatusStrip>(page, c => c.Name == "statusStrip");
            Assert.NotNull(statusStrip);
            Assert.Equal(expectedOutcome.Describe(), statusStrip!.Items[0]!.Text);
        });
    }

    [Fact]
    public void AsyncAction_DisablesButtonsWhileBusyAndSurfacesExceptionsHonestly()
    {
        StaTestRunner.Run(() =>
        {
            var pending = new TaskCompletionSource<ActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var services = new RecordingStatusHostServices
            {
                RunActionHandler = (_, _, _) => pending.Task,
                RestoreAllHandler = _ => ValueTask.FromException<RecoveryRestoreOutcome>(
                    new InvalidOperationException("Service pipe unavailable.")),
            };

            using var hostForm = new Form { Size = new System.Drawing.Size(800, 600) };
            using var page = new StatusDashboardPage(services);
            hostForm.Controls.Add(page);
            hostForm.Show();

            var micOffButton = FindButton(page, "offButton_Microphone");
            var panicButton = FindButton(page, "panicAllButton");
            var restoreButton = FindButton(page, "restoreAllButton");

            micOffButton.PerformClick();

            Assert.False(micOffButton.Enabled);
            Assert.False(panicButton.Enabled);
            Assert.False(restoreButton.Enabled);
            Assert.Contains("Running mic.off", page.StatusMessage, StringComparison.Ordinal);

            pending.SetException(new InvalidOperationException("Audio endpoint locked."));
            PumpUntil(() => micOffButton.Enabled);

            Assert.True(micOffButton.Enabled);
            Assert.True(panicButton.Enabled);
            Assert.True(restoreButton.Enabled);
            Assert.Contains("mic.off", page.StatusMessage, StringComparison.Ordinal);
            Assert.Contains("Audio endpoint locked.", page.StatusMessage, StringComparison.Ordinal);
            Assert.Equal("Unknown", FindLabel(page, "stateBadge_Microphone").Text);

            restoreButton.PerformClick();
            PumpUntil(() => restoreButton.Enabled && page.StatusMessage.Contains("Service pipe unavailable.", StringComparison.Ordinal));

            Assert.True(restoreButton.Enabled);
            Assert.Contains("Service pipe unavailable.", page.StatusMessage, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void BackgroundThreadStatusTrackerChanged_MarshalsToUiAndUnsubscribesOnDispose()
    {
        StaTestRunner.Run(() =>
        {
            var services = new RecordingStatusHostServices();
            using var hostForm = new Form { Size = new System.Drawing.Size(800, 600) };
            var page = new StatusDashboardPage(services);
            hostForm.Controls.Add(page);
            hostForm.Show();

            var wifiBadge = FindLabel(page, "stateBadge_Wifi");
            Assert.Equal("Unknown", wifiBadge.Text);

            var backgroundTask = Task.Run(() =>
            {
                services.StatusTracker.OnCompleted(new ActionCompleted
                {
                    Timestamp = new DateTimeOffset(2026, 11, 24, 18, 0, 0, TimeSpan.Zero),
                    ActionId = "wifi.off",
                    DeviceKey = "wifi",
                    Trigger = "hotkey",
                    Layer = ActionLayer.L2Device,
                    Duration = TimeSpan.FromMilliseconds(120),
                    Result = new ActionResult
                    {
                        ActionId = "wifi.off",
                        DeviceKey = "wifi",
                        Layer = ActionLayer.L2Device,
                        Status = ActionStatus.Ok,
                        Mechanism = "wlanapi",
                        Duration = TimeSpan.FromMilliseconds(120),
                        VerifiedState = "disabled",
                        Message = "WiFi disabled",
                    },
                });
            });
            backgroundTask.GetAwaiter().GetResult();

            PumpUntil(() => wifiBadge.Text == "Off");

            Assert.Equal("Off", wifiBadge.Text);
            Assert.Equal("Mechanism: wlanapi", FindLabel(page, "mechanismLabel_Wifi").Text);

            hostForm.Controls.Remove(page);
            page.Dispose();

            // Must not throw or update disposed controls after Dispose.
            var postDisposeTask = Task.Run(() =>
            {
                services.StatusTracker.OnCompleted(new ActionCompleted
                {
                    Timestamp = DateTimeOffset.UtcNow,
                    ActionId = "wifi.on",
                    DeviceKey = "wifi",
                    Trigger = "ui",
                    Layer = ActionLayer.L2Device,
                    Duration = TimeSpan.FromMilliseconds(50),
                    Result = new ActionResult
                    {
                        ActionId = "wifi.on",
                        DeviceKey = "wifi",
                        Layer = ActionLayer.L2Device,
                        Status = ActionStatus.Ok,
                        Mechanism = "wlanapi",
                        Duration = TimeSpan.FromMilliseconds(50),
                        VerifiedState = "enabled",
                    },
                });
            });
            postDisposeTask.GetAwaiter().GetResult();
            Application.DoEvents();
        });
    }

    [Fact]
    public void Dispose_CancelsInFlightOperationCancellationToken()
    {
        StaTestRunner.Run(() =>
        {
            CancellationToken observedToken = default;
            var started = new ManualResetEventSlim(false);
            var cancelled = new ManualResetEventSlim(false);
            var pending = new TaskCompletionSource<ActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);

            var services = new RecordingStatusHostServices
            {
                RunActionHandler = (_, _, ct) =>
                {
                    observedToken = ct;
                    ct.Register(() =>
                    {
                        cancelled.Set();
                        pending.TrySetCanceled(ct);
                    });
                    started.Set();
                    return pending.Task;
                },
            };

            using var hostForm = new Form { Size = new System.Drawing.Size(800, 600) };
            var page = new StatusDashboardPage(services);
            hostForm.Controls.Add(page);
            hostForm.Show();

            FindButton(page, "panicAllButton").PerformClick();
            Assert.True(started.Wait(TimeSpan.FromSeconds(2)));
            Assert.False(observedToken.IsCancellationRequested);

            hostForm.Controls.Remove(page);
            page.Dispose();

            Assert.True(cancelled.Wait(TimeSpan.FromSeconds(2)));
            Assert.True(observedToken.IsCancellationRequested);
            Application.DoEvents();
        });
    }

    [Fact]
    public void DarkTheme_PreservesBadgePaletteAcrossTrackerUpdatesAndRestoresUpdatedSystemColors()
    {
        StaTestRunner.Run(() =>
        {
            var services = new RecordingStatusHostServices();
            using var hostForm = new Form { Size = new Size(800, 600) };
            using var page = new StatusDashboardPage(services);
            hostForm.Controls.Add(page);
            hostForm.Show();

            var darkAccent = ColorTranslator.FromHtml(UiTheme.Dark.Accent);
            var darkAccentText = ColorTranslator.FromHtml(UiTheme.Dark.AccentText);
            var darkCard = ColorTranslator.FromHtml(UiTheme.Dark.Card);
            var darkText = ColorTranslator.FromHtml(UiTheme.Dark.Text);
            var darkWarningBg = ColorTranslator.FromHtml(UiTheme.Dark.WarningBackground);
            var darkWarningText = ColorTranslator.FromHtml(UiTheme.Dark.WarningText);

            UiThemeApplier.Apply(hostForm, UiTheme.Dark);

            var micBadge = FindLabel(page, "stateBadge_Microphone");
            var camBadge = FindLabel(page, "stateBadge_Camera");
            var btBadge = FindLabel(page, "stateBadge_Bluetooth");

            Assert.Equal(darkWarningBg.ToArgb(), micBadge.BackColor.ToArgb());
            Assert.Equal(darkWarningText.ToArgb(), micBadge.ForeColor.ToArgb());

            // Push verified Off ("1 disabled") and verified On ("1 enabled") completions while Dark theme is active.
            services.StatusTracker.OnCompleted(new ActionCompleted
            {
                Timestamp = DateTimeOffset.UtcNow,
                ActionId = "mic.off",
                DeviceKey = "mic",
                Trigger = "ui",
                Layer = ActionLayer.UserSession,
                Duration = TimeSpan.FromMilliseconds(20),
                Result = new ActionResult
                {
                    ActionId = "mic.off",
                    DeviceKey = "mic",
                    Layer = ActionLayer.UserSession,
                    Status = ActionStatus.Ok,
                    Mechanism = "coreaudio-endpoint",
                    Duration = TimeSpan.FromMilliseconds(20),
                    VerifiedState = "1 disabled",
                    Message = "Microphone muted",
                },
            });

            services.StatusTracker.OnCompleted(new ActionCompleted
            {
                Timestamp = DateTimeOffset.UtcNow,
                ActionId = "camera.on",
                DeviceKey = "camera",
                Trigger = "ui",
                Layer = ActionLayer.L2Device,
                Duration = TimeSpan.FromMilliseconds(35),
                Result = new ActionResult
                {
                    ActionId = "camera.on",
                    DeviceKey = "camera",
                    Layer = ActionLayer.L2Device,
                    Status = ActionStatus.Ok,
                    Mechanism = "pnp-disable",
                    Duration = TimeSpan.FromMilliseconds(35),
                    VerifiedState = "1 enabled",
                    Message = "Camera enabled",
                },
            });

            Assert.Equal("Off", micBadge.Text);
            Assert.Equal(darkAccent.ToArgb(), micBadge.BackColor.ToArgb());
            Assert.Equal(darkAccentText.ToArgb(), micBadge.ForeColor.ToArgb());

            Assert.Equal("On", camBadge.Text);
            Assert.Equal(darkCard.ToArgb(), camBadge.BackColor.ToArgb());
            Assert.Equal(darkText.ToArgb(), camBadge.ForeColor.ToArgb());

            // Transition Microphone from Off -> On while still in Dark mode to verify latest semantic state tracking.
            services.StatusTracker.OnCompleted(new ActionCompleted
            {
                Timestamp = DateTimeOffset.UtcNow,
                ActionId = "mic.on",
                DeviceKey = "mic",
                Trigger = "ui",
                Layer = ActionLayer.UserSession,
                Duration = TimeSpan.FromMilliseconds(18),
                Result = new ActionResult
                {
                    ActionId = "mic.on",
                    DeviceKey = "mic",
                    Layer = ActionLayer.UserSession,
                    Status = ActionStatus.Ok,
                    Mechanism = "coreaudio-endpoint",
                    Duration = TimeSpan.FromMilliseconds(18),
                    VerifiedState = "1 enabled",
                    Message = "Microphone unmuted",
                },
            });

            Assert.Equal("On", micBadge.Text);
            Assert.Equal(darkCard.ToArgb(), micBadge.BackColor.ToArgb());
            Assert.Equal(darkText.ToArgb(), micBadge.ForeColor.ToArgb());

            // Reverting to SystemDefault must restore the latest SystemColors for every badge cleanly.
            UiThemeApplier.Apply(hostForm, UiTheme.SystemDefault);

            Assert.Equal(SystemColors.ControlLight.ToArgb(), micBadge.BackColor.ToArgb());
            Assert.Equal(SystemColors.ControlText.ToArgb(), micBadge.ForeColor.ToArgb());
            Assert.Equal(SystemColors.ControlLight.ToArgb(), camBadge.BackColor.ToArgb());
            Assert.Equal(SystemColors.ControlText.ToArgb(), camBadge.ForeColor.ToArgb());
            Assert.Equal(SystemColors.Info.ToArgb(), btBadge.BackColor.ToArgb());
            Assert.Equal(SystemColors.InfoText.ToArgb(), btBadge.ForeColor.ToArgb());
        });
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(5))
            {
                throw new TimeoutException("Timed out waiting for UI condition.");
            }

            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    private static Label FindLabel(Control root, string name)
    {
        var label = FindControl<Label>(root, c => c.Name == name);
        Assert.NotNull(label);
        return label!;
    }

    private static Button FindButton(Control root, string name)
    {
        var button = FindControl<Button>(root, c => c.Name == name);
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

    private sealed class RecordingStatusHostServices : ISettingsHostServices
    {
        private readonly FakeSettingsHostServices inner = new();

        public string ConfigPath => inner.ConfigPath;

        public string AppLogDirectory => inner.AppLogDirectory;

        public string ServiceLogDirectory => inner.ServiceLogDirectory;

        public ActionStatusTracker StatusTracker => inner.StatusTracker;

        public IHotkeyConflictChecker ConflictChecker => inner.ConflictChecker;

        public List<(string ActionId, string Trigger)> RecordedActions { get; } = new();

        public int RestoreAllCount { get; private set; }

        public Func<string, string, CancellationToken, Task<ActionResult>>? RunActionHandler { get; set; }

        public Func<CancellationToken, ValueTask<RecoveryRestoreOutcome>>? RestoreAllHandler { get; set; }

        public ConfigLoadResult LoadConfig() => inner.LoadConfig();

        public ConfigLoadResult ValidateConfig(ConfigDocument draft) => inner.ValidateConfig(draft);

        public SettingsSaveOutcome SaveAndReload(ConfigDocument draft) => inner.SaveAndReload(draft);

        public Task<ActionResult> RunActionAsync(string actionId, string trigger, CancellationToken cancellationToken)
        {
            RecordedActions.Add((actionId, trigger));
            return RunActionHandler is not null
                ? RunActionHandler(actionId, trigger, cancellationToken)
                : inner.RunActionAsync(actionId, trigger, cancellationToken);
        }

        public ValueTask<RecoveryRestoreOutcome> RestoreAllAsync(CancellationToken cancellationToken)
        {
            RestoreAllCount++;
            return RestoreAllHandler is not null
                ? RestoreAllHandler(cancellationToken)
                : inner.RestoreAllAsync(cancellationToken);
        }
    }
}
