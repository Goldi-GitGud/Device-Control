using System.Windows.Forms;
using DeviceControl.App.Windows.Ui;
using DeviceControl.App.Windows.Ui.FirstRun;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.FirstRun;

public sealed class ServiceSetupPageTests
{
    private const string DefaultTrustedDir = @"C:\Program Files\DeviceControl\install";

    [Theory]
    [InlineData(ServiceInstallState.Running, true, true, "Running", true, false)]
    [InlineData(ServiceInstallState.Stopped, true, true, "Stopped", true, false)]
    [InlineData(ServiceInstallState.NotInstalled, false, false, "Not installed", false, true)]
    [InlineData(ServiceInstallState.AccessDenied, false, false, "Access denied", false, true)]
    [InlineData(ServiceInstallState.AccessDenied, false, true, "Access denied", false, false)]
    public void ServiceSetupPage_RendersStatusSnapshotAndButtonStatesAcrossStates(
        ServiceInstallState state,
        bool canControl,
        bool scriptsStaged,
        string expectedBadge,
        bool expectedManageEnabled,
        bool expectedFirstRunVisible)
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new FakeStatusProbe(new ServiceStatusSnapshot
            {
                State = state,
                CanControl = canControl,
                ScriptsStaged = scriptsStaged,
                TrustedScriptsDirectory = DefaultTrustedDir,
                Detail = $"Snapshot detail for {state}",
            });

            using var page = new ServiceSetupPage(
                services,
                statusProbe: probe,
                launcher: new FakeElevatedLauncher(),
                securityChecker: new ServiceScriptValidatorTests.StubPathSecurityChecker(true),
                trustedScriptsDirectory: DefaultTrustedDir,
                confirmUninstall: (_, _) => true,
                copyToClipboard: _ => { });

            Assert.Equal("service", page.PageId);
            Assert.Equal("Service & Setup", page.Title);
            Assert.Equal(60, page.SortOrder);

            var badge = FindControl<Label>(page, c => c.AccessibleName == "Service status indicator")!;
            var detail = FindControl<Label>(page, c => c.AccessibleName == "Service status detail")!;
            var repairButton = FindButton(page, "Repair Service (Admin)");
            var uninstallButton = FindButton(page, "Uninstall Service (Admin)");
            var firstRunPanel = FindControl<Panel>(page, c => c.AccessibleName == "First-run install instructions")!;

            Assert.Equal(expectedBadge, badge.Text);
            Assert.Equal($"Snapshot detail for {state}", detail.Text);
            Assert.Equal(expectedManageEnabled, repairButton.Enabled);
            Assert.Equal(expectedManageEnabled, uninstallButton.Enabled);
            Assert.Equal(expectedFirstRunVisible, firstRunPanel.Visible);
        });
    }

    [Fact]
    public void RunSelfCheckButton_PopulatesReportBadgeAndEnablesCopyReport()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new FakeStatusProbe(new ServiceStatusSnapshot
            {
                State = ServiceInstallState.Running,
                CanControl = true,
                ScriptsStaged = true,
                TrustedScriptsDirectory = DefaultTrustedDir,
                Detail = "Service running.",
            });
            var copiedText = string.Empty;
            var stubRunner = new FakeSelfCheckRunner(new SelfCheckReport(
                DateTimeOffset.UtcNow,
                new[]
                {
                    new SelfCheckItem("Configuration", SelfCheckSeverity.Pass, "Valid (1 trigger(s))."),
                    new SelfCheckItem("Service IPC & Protocol", SelfCheckSeverity.Pass, "Connected (IPC v4, PID 77)."),
                }));

            using var page = new ServiceSetupPage(
                services,
                statusProbe: probe,
                launcher: new FakeElevatedLauncher(),
                securityChecker: new ServiceScriptValidatorTests.StubPathSecurityChecker(true),
                trustedScriptsDirectory: DefaultTrustedDir,
                confirmUninstall: (_, _) => true,
                copyToClipboard: text => copiedText = text,
                selfCheckRunner: stubRunner);

            var runButton = FindButton(page, "Run Self-Check");
            var copyButton = FindButton(page, "Copy Self-Check Report");
            var summaryBadge = FindControl<Label>(page, c => c.AccessibleName == "Self-check summary")!;
            var resultsBox = FindControl<TextBox>(page, c => c.AccessibleName == "Self-check results")!;

            Assert.Equal(0, stubRunner.Calls);
            Assert.False(copyButton.Enabled);
            Assert.Equal("Not run", summaryBadge.Text);

            runButton.PerformClick();
            PumpUntil(() => stubRunner.Calls == 1 && copyButton.Enabled);

            Assert.Equal("2/2 Passed", summaryBadge.Text);
            Assert.Contains("Connected (IPC v4, PID 77).", resultsBox.Text, StringComparison.Ordinal);

            copyButton.PerformClick();
            Assert.Contains("Connected (IPC v4, PID 77).", copiedText, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void RefreshStatus_UpdatesUiWhenServiceTransitionsFromNotInstalledToRunning()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new FakeStatusProbe(new ServiceStatusSnapshot
            {
                State = ServiceInstallState.NotInstalled,
                CanControl = false,
                ScriptsStaged = false,
                TrustedScriptsDirectory = DefaultTrustedDir,
                Detail = "Not installed yet.",
            });

            using var page = new ServiceSetupPage(
                services,
                statusProbe: probe,
                launcher: new FakeElevatedLauncher(),
                securityChecker: new ServiceScriptValidatorTests.StubPathSecurityChecker(true),
                trustedScriptsDirectory: DefaultTrustedDir,
                confirmUninstall: (_, _) => true,
                copyToClipboard: _ => { });

            var refreshButton = FindButton(page, "Refresh Status");
            var repairButton = FindButton(page, "Repair Service (Admin)");
            var uninstallButton = FindButton(page, "Uninstall Service (Admin)");
            var badge = FindControl<Label>(page, c => c.AccessibleName == "Service status indicator")!;
            var firstRunPanel = FindControl<Panel>(page, c => c.AccessibleName == "First-run install instructions")!;

            Assert.False(repairButton.Enabled);
            Assert.True(firstRunPanel.Visible);

            probe.Snapshot = new ServiceStatusSnapshot
            {
                State = ServiceInstallState.Running,
                CanControl = true,
                ScriptsStaged = true,
                TrustedScriptsDirectory = DefaultTrustedDir,
                Detail = "Service is running.",
            };

            refreshButton.PerformClick();
            PumpUntil(() => badge.Text == "Running");

            Assert.Equal("Running", badge.Text);
            Assert.True(repairButton.Enabled);
            Assert.True(uninstallButton.Enabled);
            Assert.False(firstRunPanel.Visible);
        });
    }

    [Fact]
    public void RefreshStatusAsync_UpdatesStatusWithoutBlockingUiThreadAndDisposesCleanly()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var initialSnapshot = new ServiceStatusSnapshot
            {
                State = ServiceInstallState.NotInstalled,
                CanControl = false,
                ScriptsStaged = false,
                TrustedScriptsDirectory = DefaultTrustedDir,
                Detail = "Initial state.",
            };
            var gatedProbe = new GatedStatusProbe(initialSnapshot);

            using var form = new Form { Width = 840, Height = 640 };
            using var page = new ServiceSetupPage(
                services,
                statusProbe: gatedProbe,
                launcher: new FakeElevatedLauncher(),
                securityChecker: new ServiceScriptValidatorTests.StubPathSecurityChecker(true),
                trustedScriptsDirectory: DefaultTrustedDir,
                confirmUninstall: (_, _) => true,
                copyToClipboard: _ => { });
            form.Controls.Add(page);
            form.Show();

            var badge = FindControl<Label>(page, c => c.AccessibleName == "Service status indicator")!;
            var repairButton = FindButton(page, "Repair Service (Admin)");
            Assert.Equal("Not installed", badge.Text);

            // Gate async probe on a background thread and prove UI thread does not block.
            gatedProbe.ArmGate();
            gatedProbe.NextSnapshot = new ServiceStatusSnapshot
            {
                State = ServiceInstallState.Running,
                CanControl = true,
                ScriptsStaged = true,
                TrustedScriptsDirectory = DefaultTrustedDir,
                Detail = "Service running asynchronously.",
            };

            var refreshTask = page.RefreshStatusAsync();
            Assert.True(gatedProbe.WaitForProbeEntered(TimeSpan.FromSeconds(5)));
            Assert.False(refreshTask.IsCompleted);

            // UI thread remains responsive while Probe() is blocked.
            Application.DoEvents();
            Assert.Equal("Not installed", badge.Text);

            gatedProbe.ReleaseGate();
            PumpUntil(() => refreshTask.IsCompleted);
            refreshTask.GetAwaiter().GetResult();

            Assert.Equal("Running", badge.Text);
            Assert.True(repairButton.Enabled);

            // Now start another gated refresh (via OnNavigatedTo) and Dispose() while still in flight.
            gatedProbe.ArmGate();
            gatedProbe.NextSnapshot = new ServiceStatusSnapshot
            {
                State = ServiceInstallState.Stopped,
                CanControl = true,
                ScriptsStaged = true,
                TrustedScriptsDirectory = DefaultTrustedDir,
                Detail = "Should be ignored after Dispose.",
            };

            page.OnNavigatedTo();
            Assert.True(gatedProbe.WaitForProbeEntered(TimeSpan.FromSeconds(5)));

            page.Dispose();
            Assert.True(page.IsDisposed);

            gatedProbe.ReleaseGate();
            Application.DoEvents();
        });
    }

    [Fact]
    public void RepairAndUacCancellation_LaunchValidatedSpecAndHandleCancelCleanly()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new FakeStatusProbe(new ServiceStatusSnapshot
            {
                State = ServiceInstallState.Stopped,
                CanControl = true,
                ScriptsStaged = true,
                TrustedScriptsDirectory = DefaultTrustedDir,
                Detail = "Service is stopped.",
            });
            var launcher = new FakeElevatedLauncher
            {
                ResultToReturn = ElevatedLaunchResult.Started,
            };

            using var page = new ServiceSetupPage(
                services,
                statusProbe: probe,
                launcher: launcher,
                securityChecker: new ServiceScriptValidatorTests.StubPathSecurityChecker(true),
                trustedScriptsDirectory: DefaultTrustedDir,
                confirmUninstall: (_, _) => true,
                copyToClipboard: _ => { });

            var repairButton = FindButton(page, "Repair Service (Admin)");
            var feedbackLabel = FindControl<Label>(page, c => c.AccessibleName == "Service action feedback")!;

            repairButton.PerformClick();

            Assert.Single(launcher.LaunchedSpecs);
            var spec = launcher.LaunchedSpecs[0];
            Assert.Equal(ServiceManagementOperation.Repair, spec.Operation);
            Assert.Equal(Path.Combine(DefaultTrustedDir, "install-service.ps1"), spec.ScriptPath);
            Assert.Contains("-RepairInstalled", spec.Arguments, StringComparison.Ordinal);
            Assert.Equal("runas", spec.Verb);
            Assert.True(spec.UseShellExecute);
            Assert.True(feedbackLabel.Visible);
            Assert.Contains("started", feedbackLabel.Text, StringComparison.OrdinalIgnoreCase);

            launcher.ResultToReturn = ElevatedLaunchResult.CancelledByUser;
            repairButton.PerformClick();

            Assert.Equal(2, launcher.LaunchedSpecs.Count);
            Assert.Contains("cancelled by the user", feedbackLabel.Text, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Uninstall_RespectsConfirmationCancelAndProceedsWithoutForceOrRemoveData()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new FakeStatusProbe(new ServiceStatusSnapshot
            {
                State = ServiceInstallState.Running,
                CanControl = true,
                ScriptsStaged = true,
                TrustedScriptsDirectory = DefaultTrustedDir,
                Detail = "Service is running.",
            });
            var launcher = new FakeElevatedLauncher
            {
                ResultToReturn = ElevatedLaunchResult.Started,
            };

            var confirmResult = false;
            var confirmCalls = 0;

            using var page = new ServiceSetupPage(
                services,
                statusProbe: probe,
                launcher: launcher,
                securityChecker: new ServiceScriptValidatorTests.StubPathSecurityChecker(true),
                trustedScriptsDirectory: DefaultTrustedDir,
                confirmUninstall: (_, _) =>
                {
                    confirmCalls++;
                    return confirmResult;
                },
                copyToClipboard: _ => { });

            var uninstallButton = FindButton(page, "Uninstall Service (Admin)");
            var feedbackLabel = FindControl<Label>(page, c => c.AccessibleName == "Service action feedback")!;

            // Cancel confirmation -> launcher must NOT be invoked.
            uninstallButton.PerformClick();
            Assert.Equal(1, confirmCalls);
            Assert.Empty(launcher.LaunchedSpecs);
            Assert.Contains("cancelled", feedbackLabel.Text, StringComparison.OrdinalIgnoreCase);

            // Proceed -> launcher receives exact uninstall spec without -Force or -RemoveData.
            confirmResult = true;
            uninstallButton.PerformClick();
            Assert.Equal(2, confirmCalls);
            Assert.Single(launcher.LaunchedSpecs);

            var spec = launcher.LaunchedSpecs[0];
            Assert.Equal(ServiceManagementOperation.Uninstall, spec.Operation);
            Assert.Equal(Path.Combine(DefaultTrustedDir, "uninstall-service.ps1"), spec.ScriptPath);
            Assert.DoesNotContain("-Force", spec.Arguments, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("-RemoveData", spec.Arguments, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void CopyAdminInstallCommand_InvokesClipboardCallbackWhenScriptsNotStaged()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var probe = new FakeStatusProbe(new ServiceStatusSnapshot
            {
                State = ServiceInstallState.NotInstalled,
                CanControl = false,
                ScriptsStaged = false,
                TrustedScriptsDirectory = DefaultTrustedDir,
                Detail = "Service not installed.",
            });

            string? copiedText = null;
            using var page = new ServiceSetupPage(
                services,
                statusProbe: probe,
                launcher: new FakeElevatedLauncher(),
                securityChecker: new ServiceScriptValidatorTests.StubPathSecurityChecker(true),
                trustedScriptsDirectory: DefaultTrustedDir,
                confirmUninstall: (_, _) => true,
                copyToClipboard: text => copiedText = text);

            var copyButton = FindButton(page, "Copy Admin Install Command");
            copyButton.PerformClick();

            Assert.Equal(ServiceSetupPage.AdminInstallCommand, copiedText);
        });
    }

    [Fact]
    public void Autostart_RoundTripsThroughSettingsSessionController()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices
            {
                LoadResultToReturn = ConfigLoader.Parse("{\"schemaVersion\":1,\"settings\":{\"autostart\":false}}"),
            };

            using var page = new ServiceSetupPage(
                services,
                statusProbe: new FakeStatusProbe(new ServiceStatusSnapshot
                {
                    State = ServiceInstallState.NotInstalled,
                    CanControl = false,
                    ScriptsStaged = false,
                    TrustedScriptsDirectory = DefaultTrustedDir,
                }),
                launcher: new FakeElevatedLauncher(),
                securityChecker: new ServiceScriptValidatorTests.StubPathSecurityChecker(true),
                trustedScriptsDirectory: DefaultTrustedDir,
                confirmUninstall: (_, _) => true,
                copyToClipboard: _ => { });

            using var controller = new SettingsSessionController(services, [page]);
            controller.Load();

            var autostartCheckBox = FindControl<CheckBox>(
                page,
                c => c.AccessibleName == "Start Device Control automatically when I sign in")!;

            Assert.False(autostartCheckBox.Checked);
            Assert.False(controller.HasUnsavedChanges);

            autostartCheckBox.Checked = true;
            Assert.True(controller.HasUnsavedChanges);

            var saveOutcome = controller.Apply();
            Assert.True(saveOutcome.IsSuccess);
            Assert.NotNull(services.LastSavedDraft);
            Assert.True(services.LastSavedDraft!.Settings.Autostart);
            Assert.False(controller.HasUnsavedChanges);

            autostartCheckBox.Checked = false;
            Assert.True(controller.HasUnsavedChanges);

            controller.DiscardChanges();
            Assert.True(autostartCheckBox.Checked);
            Assert.False(controller.HasUnsavedChanges);
        });
    }

    private static Button FindButton(Control root, string accessibleName) =>
        FindControl<Button>(root, button => button.AccessibleName == accessibleName)
        ?? throw new InvalidOperationException($"Button '{accessibleName}' was not found.");

    private static T? FindControl<T>(Control root, Func<T, bool> predicate)
        where T : Control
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

    private static void PumpUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }

        Assert.True(condition(), "Timed out waiting for WinForms UI condition.");
    }

    private sealed class FakeStatusProbe : IServiceStatusProbe
    {
        public FakeStatusProbe(ServiceStatusSnapshot initial)
        {
            Snapshot = initial;
        }

        public ServiceStatusSnapshot Snapshot { get; set; }

        public ServiceStatusSnapshot Probe() => Snapshot;
    }

    private sealed class GatedStatusProbe : IServiceStatusProbe
    {
        private readonly ManualResetEventSlim gate = new(initialState: true);
        private readonly ManualResetEventSlim entered = new(initialState: false);
        private bool gateNext;

        public GatedStatusProbe(ServiceStatusSnapshot initial)
        {
            NextSnapshot = initial;
        }

        public ServiceStatusSnapshot NextSnapshot { get; set; }

        public void ArmGate()
        {
            entered.Reset();
            gate.Reset();
            Volatile.Write(ref gateNext, true);
        }

        public bool WaitForProbeEntered(TimeSpan timeout) => entered.Wait(timeout);

        public void ReleaseGate() => gate.Set();

        public ServiceStatusSnapshot Probe()
        {
            if (Volatile.Read(ref gateNext))
            {
                Volatile.Write(ref gateNext, false);
                entered.Set();
                gate.Wait(TimeSpan.FromSeconds(5));
            }

            return NextSnapshot;
        }
    }

    private sealed class FakeElevatedLauncher : IElevatedProcessLauncher
    {
        public List<ElevatedScriptLaunchSpec> LaunchedSpecs { get; } = new();

        public ElevatedLaunchResult ResultToReturn { get; set; } = ElevatedLaunchResult.Started;

        public string? ErrorMessageToReturn { get; set; }

        public ElevatedLaunchResult Launch(ElevatedScriptLaunchSpec spec, out string? errorMessage)
        {
            LaunchedSpecs.Add(spec);
            errorMessage = ResultToReturn switch
            {
                ElevatedLaunchResult.CancelledByUser => "User cancelled UAC.",
                ElevatedLaunchResult.Rejected => ErrorMessageToReturn ?? "Rejected.",
                ElevatedLaunchResult.Failed => ErrorMessageToReturn ?? "Failed.",
                _ => null,
            };
            return ResultToReturn;
        }
    }

    private sealed class FakeSelfCheckRunner(SelfCheckReport report) : IServiceSelfCheckRunner
    {
        private int calls;

        public int Calls => Volatile.Read(ref calls);

        public Task<SelfCheckReport> RunAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref calls);
            return Task.FromResult(report);
        }
    }
}
