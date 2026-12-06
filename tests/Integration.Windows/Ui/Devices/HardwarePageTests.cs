using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using DeviceControl.App.Windows.Ui;
using DeviceControl.App.Windows.Ui.Devices;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.Devices;

public sealed class HardwarePageTests
{
    [Fact]
    public void PageMetadata_BannerAndFamilySections_AreConfiguredForReadOnlyAutoTargeting()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new GatedFakeProbe();

            using var page = new HardwarePage(services, probe);

            Assert.Equal("hardware", page.PageId);
            Assert.Equal("Hardware", page.Title);
            Assert.Equal(40, page.SortOrder);
            Assert.Equal(AutoScaleMode.Dpi, page.AutoScaleMode);
            Assert.False(page.IsDirty);

            var noticeLabel = FindControl<Label>(page, c => c.AccessibleName == "Hardware targeting notice");
            Assert.NotNull(noticeLabel);
            Assert.Contains("auto", noticeLabel!.Text, StringComparison.OrdinalIgnoreCase);

            foreach (var displayName in new[] { "Microphone", "Camera", "Bluetooth", "WiFi", "Ethernet" })
            {
                Assert.NotNull(FindControl<Control>(page, c => c.AccessibleName == $"{displayName} hardware section"));
                Assert.NotNull(FindControl<Label>(page, c => c.AccessibleName == $"Verified status for {displayName}"));
                Assert.NotNull(FindControl<ComboBox>(page, c => c.AccessibleName == $"Target device for {displayName}"));
                Assert.NotNull(FindControl<CheckBox>(page, c => c.AccessibleName == $"Keep {displayName} off on clean exit"));
                Assert.NotNull(FindControl<CheckBox>(page, c => c.AccessibleName == $"Keep {displayName} off after crash or reboot"));
            }
        });
    }

    [Fact]
    public void OnNavigatedTo_ProbesAsynchronouslyWithoutBlockingUiThreadAndRendersWarningsAndDevices()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new GatedFakeProbe();

            using var form = new Form { Width = 840, Height = 640 };
            using var page = new HardwarePage(services, probe);
            form.Controls.Add(page);
            form.Show();

            page.OnNavigatedTo();
            Assert.Equal(1, probe.CallCount);
            Assert.True(page.IsRefreshing);

            // Prove UI thread responds to messages and other UI interactions while probe is gated.
            var scanStatus = FindControl<Label>(page, c => c.AccessibleName == "Hardware scan status")!;
            Assert.Equal("Scanning hardware...", scanStatus.Text);
            Application.DoEvents();
            Assert.True(page.IsRefreshing);

            var snapshot = CreateSnapshot(
                mic: new HardwareFamilyInventory(
                    ConfigDeviceKind.Microphone,
                    new[] { new HardwareDeviceEntry("mic-1", "Studio USB Mic", "Unmuted") }),
                cam: new HardwareFamilyInventory(
                    ConfigDeviceKind.Camera,
                    new[] { new HardwareDeviceEntry("cam-1", "Integrated Webcam", "Hardware-disabled", IsDisabledByHardware: true) },
                    Warning: "One or more camera devices are disabled by hardware."),
                bt: HardwareFamilyInventory.Empty(ConfigDeviceKind.Bluetooth, "No Bluetooth radio detected."),
                wifi: new HardwareFamilyInventory(
                    ConfigDeviceKind.Wifi,
                    new[] { new HardwareDeviceEntry("wifi-1", "Wi-Fi (Intel AX211)", "Up") }),
                eth: HardwareFamilyInventory.Empty(ConfigDeviceKind.Ethernet, "No Ethernet adapters detected."));

            probe.CompleteCall(0, snapshot);
            PumpUntil(() => !page.IsRefreshing);

            Assert.False(page.IsRefreshing);
            Assert.Contains("Last scanned:", scanStatus.Text, StringComparison.Ordinal);

            var micDevices = FindControl<Control>(page, c => c.AccessibleName == "Detected devices for Microphone")!;
            Assert.Contains("Studio USB Mic", CollectLabelText(micDevices), StringComparison.Ordinal);
            Assert.False(FindControl<Control>(page, c => c.AccessibleName == "Warning banner for Microphone")!.Visible);

            var camWarning = FindControl<Label>(page, c => c.AccessibleName == "Warning for Camera")!;
            Assert.True(FindControl<Control>(page, c => c.AccessibleName == "Warning banner for Camera")!.Visible);
            Assert.Contains("disabled by hardware", camWarning.Text, StringComparison.OrdinalIgnoreCase);

            var btWarning = FindControl<Label>(page, c => c.AccessibleName == "Warning for Bluetooth")!;
            Assert.Contains("No Bluetooth radio detected.", btWarning.Text, StringComparison.Ordinal);
            var btDevices = FindControl<Control>(page, c => c.AccessibleName == "Detected devices for Bluetooth")!;
            Assert.Contains("No devices detected.", CollectLabelText(btDevices), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void RapidReRefresh_AndOnNavigatedFrom_CancelPriorProbeAndIgnoreStaleResults()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new GatedFakeProbe();

            using var form = new Form { Width = 840, Height = 640 };
            using var page = new HardwarePage(services, probe);
            form.Controls.Add(page);
            form.Show();

            var refreshButton = FindControl<Button>(page, c => c.AccessibleName == "Refresh hardware")!;
            refreshButton.PerformClick();
            Assert.Equal(1, probe.CallCount);
            var firstToken = probe.GetToken(0);
            Assert.False(firstToken.IsCancellationRequested);

            // Second rapid refresh cancels the first in-flight probe.
            refreshButton.PerformClick();
            Assert.Equal(2, probe.CallCount);
            Assert.True(firstToken.IsCancellationRequested);
            var secondToken = probe.GetToken(1);
            Assert.False(secondToken.IsCancellationRequested);

            // Complete second probe with newer data, then resolve stale first probe out of order.
            var newerSnapshot = CreateSnapshot(
                mic: new HardwareFamilyInventory(
                    ConfigDeviceKind.Microphone,
                    new[] { new HardwareDeviceEntry("mic-new", "Newer Microphone", "Muted") }));
            var staleSnapshot = CreateSnapshot(
                mic: new HardwareFamilyInventory(
                    ConfigDeviceKind.Microphone,
                    new[] { new HardwareDeviceEntry("mic-old", "Stale Microphone", "Unmuted") }));

            probe.CompleteCall(1, newerSnapshot);
            PumpUntil(() => !page.IsRefreshing);

            probe.CompleteCall(0, staleSnapshot);
            Application.DoEvents();

            var micText = CollectLabelText(
                FindControl<Control>(page, c => c.AccessibleName == "Detected devices for Microphone")!);
            Assert.Contains("Newer Microphone", micText, StringComparison.Ordinal);
            Assert.DoesNotContain("Stale Microphone", micText, StringComparison.Ordinal);

            // Navigating away cancels an in-flight probe.
            var thirdTask = page.RefreshAsync();
            Assert.Equal(3, probe.CallCount);
            var thirdToken = probe.GetToken(2);
            page.OnNavigatedFrom();
            Assert.True(thirdToken.IsCancellationRequested);
            probe.CancelCall(2);
            PumpUntil(() => thirdTask.IsCompleted);
        });
    }

    [Fact]
    public void Dispose_CancelsInFlightProbeAndUnsubscribesStatusTrackerWithoutTouchingDisposedControls()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new GatedFakeProbe();

            using var form = new Form { Width = 840, Height = 640 };
            var page = new HardwarePage(services, probe);
            form.Controls.Add(page);
            form.Show();

            var refreshTask = page.RefreshAsync();
            Assert.Equal(1, probe.CallCount);
            var token = probe.GetToken(0);

            page.Dispose();

            Assert.True(page.IsDisposed);
            Assert.True(token.IsCancellationRequested);

            // Even if a stubborn probe resolves with a result instead of throwing, Dispose is safe.
            probe.CompleteCall(0, CreateSnapshot());
            PumpUntil(() => refreshTask.IsCompleted);

            // Background status updates after Dispose must not throw or touch disposed controls.
            services.StatusTracker.OnCompleted(new ActionCompleted
            {
                ActionId = "mic.off",
                DeviceKey = "mic",
                Trigger = "hotkey",
                Layer = ActionLayer.UserSession,
                Timestamp = DateTimeOffset.UtcNow,
                Duration = TimeSpan.FromMilliseconds(5),
                Result = new ActionResult
                {
                    ActionId = "mic.off",
                    DeviceKey = "mic",
                    Layer = ActionLayer.UserSession,
                    Status = ActionStatus.Ok,
                    Mechanism = "coreaudio",
                    Duration = TimeSpan.FromMilliseconds(5),
                    VerifiedState = "muted",
                },
            });
        });
    }

    [Fact]
    public async Task StatusTrackerUpdates_MarshalCrossThreadAndRenderAlongsideInventory()
    {
        Exception? failure = null;
        var finished = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            try
            {
                var services = new FakeSettingsHostServices();
                var probe = new GatedFakeProbe();

                using var form = new Form { Width = 840, Height = 640 };
                using var page = new HardwarePage(services, probe);
                form.Controls.Add(page);
                form.Show();

                var micVerified = FindControl<Label>(page, c => c.AccessibleName == "Verified status for Microphone")!;
                Assert.Equal("Verified: Unknown", micVerified.Text);

                // Fire StatusTracker update from a background thread pool worker.
                var backgroundUpdate = Task.Run(() =>
                {
                    services.StatusTracker.OnCompleted(new ActionCompleted
                    {
                        ActionId = "mic.off",
                        DeviceKey = "mic",
                        Trigger = "hotkey",
                        Layer = ActionLayer.UserSession,
                        Timestamp = DateTimeOffset.UtcNow,
                        Duration = TimeSpan.FromMilliseconds(12),
                        Result = new ActionResult
                        {
                            ActionId = "mic.off",
                            DeviceKey = "mic",
                            Layer = ActionLayer.UserSession,
                            Status = ActionStatus.Ok,
                            Mechanism = "coreaudio",
                            Duration = TimeSpan.FromMilliseconds(12),
                            VerifiedState = "muted",
                            Message = "Microphone muted.",
                        },
                    });
                });

                PumpUntil(() => backgroundUpdate.IsCompleted && micVerified.Text.Contains("Off", StringComparison.Ordinal));
                Assert.Contains("Off", micVerified.Text, StringComparison.Ordinal);
                Assert.Contains("mic.off", micVerified.Text, StringComparison.Ordinal);
                Assert.Contains("muted", micVerified.Text, StringComparison.Ordinal);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                finished.Set();
            }
        })
        {
            IsBackground = true,
            Name = "HardwarePage.CrossThreadTest",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await Task.Run(() => finished.Wait(TimeSpan.FromSeconds(10)));
        thread.Join();

        if (failure is not null)
        {
            throw failure;
        }
    }

    [Fact]
    public void LoadAndApplyToConfig_LeaveAutoDevicePickerUntouchedAndNeverMarkDirty()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new GatedFakeProbe();

            using var page = new HardwarePage(services, probe);

            var document = new ConfigDocument
            {
                Actions = new[]
                {
                    new ConfigAction { Id = "mic.off", Type = ConfigActionType.Device, Device = "auto" },
                    new ConfigAction { Id = "camera.off", Type = ConfigActionType.Device, Device = "auto" },
                    new ConfigAction { Id = "bluetooth.off", Type = ConfigDeviceActionType(), Device = "auto" },
                    new ConfigAction { Id = "wifi.off", Type = ConfigActionType.Device, Device = "auto" },
                    new ConfigAction { Id = "ethernet.off", Type = ConfigActionType.Device, Device = "auto" },
                },
            };

            page.LoadFromConfig(document);
            Assert.False(page.IsDirty);

            var applied = page.ApplyToConfig(document);
            Assert.Same(document, applied);
            Assert.All(applied.Actions, action => Assert.Equal("auto", action.Device));
            Assert.False(page.IsDirty);

            // Also verify hosting inside SettingsForm preserves SortOrder 40 and never dirties shell.
            using var stubGeneral = new StubSettingsPage("general", "General", sortOrder: 10);
            using var form = new SettingsForm(
                services,
                new ISettingsPage[] { page, stubGeneral },
                confirmDiscard: (_, _) => true,
                ownsPages: false);

            form.Show();
            Assert.True(form.SelectPage("hardware"));
            Assert.False(form.Controller.HasUnsavedChanges);
            probe.CompleteCall(0, CreateSnapshot());
            PumpUntil(() => !page.IsRefreshing);
            Assert.False(form.Controller.HasUnsavedChanges);
        });
    }

    [Fact]
    public void DarkTheme_RefreshAsyncRebuiltDeviceCardsAndLabelsInheritDarkPaletteAndRestoreSystemColors()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new GatedFakeProbe();

            using var form = new Form { Width = 840, Height = 640 };
            using var page = new HardwarePage(services, probe);
            form.Controls.Add(page);
            form.Show();

            var darkSurface = ColorTranslator.FromHtml(UiTheme.Dark.Surface);
            var darkText = ColorTranslator.FromHtml(UiTheme.Dark.Text);
            var darkMutedText = ColorTranslator.FromHtml(UiTheme.Dark.MutedText);
            var darkWarningBg = ColorTranslator.FromHtml(UiTheme.Dark.WarningBackground);
            var darkWarningText = ColorTranslator.FromHtml(UiTheme.Dark.WarningText);

            UiThemeApplier.Apply(form, UiTheme.Dark);

            var refreshTask = page.RefreshAsync();
            Assert.Equal(1, probe.CallCount);

            var snapshot = CreateSnapshot(
                mic: new HardwareFamilyInventory(
                    ConfigDeviceKind.Microphone,
                    new[] { new HardwareDeviceEntry("mic-1", "Studio USB Mic", "Unmuted") }),
                cam: new HardwareFamilyInventory(
                    ConfigDeviceKind.Camera,
                    new[] { new HardwareDeviceEntry("cam-1", "Integrated Webcam", "Hardware-disabled", IsDisabledByHardware: true) },
                    Warning: "Camera hardware switch is off."),
                bt: HardwareFamilyInventory.Empty(ConfigDeviceKind.Bluetooth, "No Bluetooth radio detected."));

            probe.CompleteCall(0, snapshot);
            PumpUntil(() => !page.IsRefreshing && refreshTask.IsCompleted);

            var micCard = FindControl<TableLayoutPanel>(page, c => c.AccessibleName == "Microphone hardware section")!;
            var micDevices = FindControl<TableLayoutPanel>(page, c => c.AccessibleName == "Detected devices for Microphone")!;
            var micDeviceLabel = FindControl<Label>(micDevices, l => l.Text.Contains("Studio USB Mic", StringComparison.Ordinal))!;

            var camCard = FindControl<TableLayoutPanel>(page, c => c.AccessibleName == "Camera hardware section")!;
            var camDevices = FindControl<TableLayoutPanel>(page, c => c.AccessibleName == "Detected devices for Camera")!;
            var camDeviceLabel = FindControl<Label>(camDevices, l => l.Text.Contains("Integrated Webcam", StringComparison.Ordinal))!;
            var camWarningPanel = FindControl<Panel>(page, c => c.AccessibleName == "Warning banner for Camera")!;
            var camWarningLabel = FindControl<Label>(page, c => c.AccessibleName == "Warning for Camera")!;

            var btDevices = FindControl<TableLayoutPanel>(page, c => c.AccessibleName == "Detected devices for Bluetooth")!;
            var btEmptyLabel = FindControl<Label>(btDevices, l => l.Text == "No devices detected.")!;

            Assert.Equal(darkSurface.ToArgb(), micCard.BackColor.ToArgb());
            Assert.Equal(darkSurface.ToArgb(), micDevices.BackColor.ToArgb());
            Assert.Equal(darkSurface.ToArgb(), micDeviceLabel.BackColor.ToArgb());
            Assert.Equal(darkText.ToArgb(), micDeviceLabel.ForeColor.ToArgb());

            Assert.Equal(darkSurface.ToArgb(), camCard.BackColor.ToArgb());
            Assert.Equal(darkSurface.ToArgb(), camDevices.BackColor.ToArgb());
            Assert.Equal(darkSurface.ToArgb(), camDeviceLabel.BackColor.ToArgb());
            Assert.Equal(darkText.ToArgb(), camDeviceLabel.ForeColor.ToArgb());
            Assert.Equal(darkWarningBg.ToArgb(), camWarningPanel.BackColor.ToArgb());
            Assert.Equal(darkWarningText.ToArgb(), camWarningLabel.ForeColor.ToArgb());

            Assert.Equal(darkSurface.ToArgb(), btDevices.BackColor.ToArgb());
            Assert.Equal(darkSurface.ToArgb(), btEmptyLabel.BackColor.ToArgb());
            Assert.Equal(darkMutedText.ToArgb(), btEmptyLabel.ForeColor.ToArgb());

            // Reverting to SystemDefault must restore SystemColors cleanly on both existing and rebuilt controls.
            UiThemeApplier.Apply(form, UiTheme.SystemDefault);

            Assert.Equal(SystemColors.Window.ToArgb(), micCard.BackColor.ToArgb());
            Assert.Equal(SystemColors.Window.ToArgb(), micDevices.BackColor.ToArgb());
            Assert.Equal(SystemColors.Window.ToArgb(), micDeviceLabel.BackColor.ToArgb());
            Assert.Equal(SystemColors.ControlText.ToArgb(), micDeviceLabel.ForeColor.ToArgb());

            Assert.Equal(SystemColors.Window.ToArgb(), camDeviceLabel.BackColor.ToArgb());
            Assert.Equal(SystemColors.Highlight.ToArgb(), camDeviceLabel.ForeColor.ToArgb());

            Assert.Equal(SystemColors.Window.ToArgb(), btEmptyLabel.BackColor.ToArgb());
            Assert.Equal(SystemColors.GrayText.ToArgb(), btEmptyLabel.ForeColor.ToArgb());
        });
    }

    [Fact]
    public void TargetPickerAndPersistenceFlags_LoadApplyPreserveOfflineTargetsAndShowNetworkWarning()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new GatedFakeProbe();

            using var form = new Form { Width = 840, Height = 640 };
            using var page = new HardwarePage(services, probe);
            form.Controls.Add(page);
            form.Show();

            var initial = new ConfigDocument
            {
                Settings = new ConfigSettings
                {
                    DeviceTargets = new ConfigDeviceTargets
                    {
                        Camera = @"USB\VID_0001\OFFLINE_CAM",
                    },
                    Persistence = new ConfigPersistence
                    {
                        Camera = new ConfigFamilyPersistence { StayOffOnCleanExit = true, StayOffAfterCrashOrReboot = true },
                    },
                },
            };

            page.LoadFromConfig(initial);
            Assert.False(page.IsDirty);

            var networkWarning = FindControl<Panel>(page, c => c.AccessibleName == "Network persistence warning banner")!;
            Assert.False(networkWarning.Visible);

            // Offline saved target survives probe completion without dirtying the page.
            page.OnNavigatedTo();
            probe.CompleteCall(0, CreateSnapshot(
                mic: new HardwareFamilyInventory(
                    ConfigDeviceKind.Microphone,
                    new[] { new HardwareDeviceEntry("mic-usb", "Desk USB Mic", "Unmuted") }),
                cam: new HardwareFamilyInventory(
                    ConfigDeviceKind.Camera,
                    new[] { new HardwareDeviceEntry(@"USB\VID_0002\ONLINE_CAM", "Built-in Cam", "Enabled") })));
            PumpUntil(() => !page.IsRefreshing);
            Assert.False(page.IsDirty);

            var micCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Target device for Microphone")!;
            Assert.Equal(2, micCombo.Items.Count);
            micCombo.SelectedIndex = 1;
            Assert.True(page.IsDirty);

            var camCombo = FindControl<ComboBox>(page, c => c.AccessibleName == "Target device for Camera")!;
            Assert.Contains("OFFLINE_CAM", camCombo.SelectedItem?.ToString(), StringComparison.Ordinal);

            var wifiCleanExit = FindControl<CheckBox>(page, c => c.AccessibleName == "Keep WiFi off on clean exit")!;
            wifiCleanExit.Checked = true;
            Assert.True(networkWarning.Visible);

            var applied = page.ApplyToConfig(initial);
            Assert.Equal("mic-usb", applied.Settings.EffectiveDeviceTargets().Mic);
            Assert.Equal(@"USB\VID_0001\OFFLINE_CAM", applied.Settings.EffectiveDeviceTargets().Camera);
            Assert.True(applied.Settings.EffectivePersistence().Camera.StayOffAfterCrashOrReboot);
            Assert.True(applied.Settings.EffectivePersistence().Wifi.StayOffOnCleanExit);
        });
    }

    private static ConfigActionType ConfigDeviceActionType() => ConfigActionType.Device;

    private static HardwareInventorySnapshot CreateSnapshot(
        HardwareFamilyInventory? mic = null,
        HardwareFamilyInventory? cam = null,
        HardwareFamilyInventory? bt = null,
        HardwareFamilyInventory? wifi = null,
        HardwareFamilyInventory? eth = null)
    {
        var map = new Dictionary<ConfigDeviceKind, HardwareFamilyInventory>
        {
            [ConfigDeviceKind.Microphone] = mic ?? HardwareFamilyInventory.Empty(ConfigDeviceKind.Microphone),
            [ConfigDeviceKind.Camera] = cam ?? HardwareFamilyInventory.Empty(ConfigDeviceKind.Camera),
            [ConfigDeviceKind.Bluetooth] = bt ?? HardwareFamilyInventory.Empty(ConfigDeviceKind.Bluetooth),
            [ConfigDeviceKind.Wifi] = wifi ?? HardwareFamilyInventory.Empty(ConfigDeviceKind.Wifi),
            [ConfigDeviceKind.Ethernet] = eth ?? HardwareFamilyInventory.Empty(ConfigDeviceKind.Ethernet),
        };

        return new HardwareInventorySnapshot(
            new ReadOnlyDictionary<ConfigDeviceKind, HardwareFamilyInventory>(map),
            DateTimeOffset.UtcNow);
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }

        Application.DoEvents();
        Assert.True(condition(), "Timed out waiting for async UI condition.");
    }

    private static string CollectLabelText(Control root)
    {
        var lines = new List<string>();
        Collect(root, lines);
        return string.Join(Environment.NewLine, lines);

        static void Collect(Control node, List<string> target)
        {
            if (node is Label label && !string.IsNullOrEmpty(label.Text))
            {
                target.Add(label.Text);
            }

            foreach (Control child in node.Controls)
            {
                Collect(child, target);
            }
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

    private sealed class GatedFakeProbe : IHardwareInventoryProbe
    {
        private readonly object gate = new();
        private readonly List<(TaskCompletionSource<HardwareInventorySnapshot> Tcs, CancellationToken Token)> calls = new();

        public int CallCount
        {
            get
            {
                lock (gate)
                {
                    return calls.Count;
                }
            }
        }

        public CancellationToken GetToken(int index)
        {
            lock (gate)
            {
                return calls[index].Token;
            }
        }

        public void CompleteCall(int index, HardwareInventorySnapshot snapshot)
        {
            TaskCompletionSource<HardwareInventorySnapshot> tcs;
            lock (gate)
            {
                tcs = calls[index].Tcs;
            }

            tcs.TrySetResult(snapshot);
        }

        public void CancelCall(int index)
        {
            TaskCompletionSource<HardwareInventorySnapshot> tcs;
            CancellationToken token;
            lock (gate)
            {
                (tcs, token) = calls[index];
            }

            tcs.TrySetCanceled(token);
        }

        public Task<HardwareInventorySnapshot> ProbeAsync(CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource<HardwareInventorySnapshot>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            lock (gate)
            {
                calls.Add((tcs, cancellationToken));
            }

            return tcs.Task;
        }
    }
}
