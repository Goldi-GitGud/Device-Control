using System.ComponentModel;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.FirstRun;

public sealed partial class ServiceSetupPage : SettingsPageBase
{
    public const string AdminInstallCommand =
        @"powershell -NoProfile -ExecutionPolicy Bypass -File tools\install\install-service.ps1";

    private readonly ISettingsHostServices services;
    private readonly IServiceStatusProbe statusProbe;
    private readonly IServiceSelfCheckRunner selfCheckRunner;
    private readonly IElevatedProcessLauncher launcher;
    private readonly ServiceScriptValidator scriptValidator;
    private readonly Func<string, string, bool> confirmUninstall;
    private readonly Action<string> copyToClipboard;

    private readonly StackPanel rootLayout;
    private readonly CheckBox autostartCheckBox;
    private readonly Label statusIndicatorLabel;
    private readonly Label statusDetailLabel;
    private readonly Button refreshButton;
    private readonly Button repairButton;
    private readonly Button uninstallButton;
    private readonly StackPanel firstRunPanel;
    private readonly TextBox installCommandTextBox;
    private readonly Button copyInstallCommandButton;
    private readonly Label actionFeedbackLabel;
    private readonly Button runSelfCheckButton;
    private readonly Button copySelfCheckButton;
    private readonly Label selfCheckSummaryLabel;
    private readonly TextBox selfCheckResultsTextBox;
    private readonly object refreshSync = new();
    private readonly object selfCheckSync = new();

    private ServiceStatusSnapshot currentSnapshot = new();
    private SelfCheckReport? currentSelfCheckReport;
    private CancellationTokenSource? refreshCts;
    private CancellationTokenSource? selfCheckCts;
    private long refreshGeneration;
    private long selfCheckGeneration;
    private bool disposed;

    public override void LoadFromConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ExecuteLoad(() => autostartCheckBox.Checked = document.Settings.Autostart);
    }

    public override ConfigDocument ApplyToConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return document with
        {
            Settings = document.Settings with
            {
                Autostart = autostartCheckBox.Checked,
            },
        };
    }

    public override void OnNavigatedTo()
    {
        base.OnNavigatedTo();
        _ = RefreshStatusAsync();
    }

    public override void OnNavigatedFrom()
    {
        CancelActiveRefresh();
        CancelActiveSelfCheck();
        base.OnNavigatedFrom();
    }

    public void RefreshStatus()
    {
        currentSnapshot = statusProbe.Probe();
        ApplyStatusSnapshot(currentSnapshot);
    }

    public Task RefreshStatusAsync(CancellationToken cancellationToken = default) =>
        RefreshStatusCoreAsync(cancellationToken);

    public Task<SelfCheckReport?> RunSelfCheckAsync(CancellationToken cancellationToken = default) =>
        RunSelfCheckCoreAsync(cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            CancellationTokenSource? ctsToDispose;
            lock (refreshSync)
            {
                disposed = true;
                refreshGeneration++;
                ctsToDispose = refreshCts;
                refreshCts = null;
            }

            CancellationTokenSource? selfCheckToDispose;
            lock (selfCheckSync)
            {
                selfCheckGeneration++;
                selfCheckToDispose = selfCheckCts;
                selfCheckCts = null;
            }

            if (ctsToDispose is not null)
            {
                try
                {
                    ctsToDispose.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                ctsToDispose.Dispose();
            }

            if (selfCheckToDispose is not null)
            {
                try
                {
                    selfCheckToDispose.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                selfCheckToDispose.Dispose();
            }

            autostartCheckBox.CheckedChanged -= OnAutostartCheckedChanged;
            refreshButton.Click -= OnRefreshClicked;
            repairButton.Click -= OnRepairClicked;
            uninstallButton.Click -= OnUninstallClicked;
            copyInstallCommandButton.Click -= OnCopyInstallCommandClicked;
            runSelfCheckButton.Click -= OnRunSelfCheckClicked;
            copySelfCheckButton.Click -= OnCopySelfCheckClicked;
        }

        base.Dispose(disposing);
    }

    private async Task<bool> RefreshStatusCoreAsync(CancellationToken cancellationToken)
    {
        var (localCts, token, generation) = BeginNewRefresh(cancellationToken);
        if (localCts is null)
        {
            return false;
        }

        try
        {
            var snapshot = await Task.Run(() => statusProbe.Probe(), token);
            if (IsRefreshInvalidated(token, generation))
            {
                return false;
            }

            var applied = false;
            await MarshalToUiAsync(() =>
            {
                if (IsRefreshInvalidated(token, generation))
                {
                    return;
                }

                currentSnapshot = snapshot;
                ApplyStatusSnapshot(snapshot);
                applied = true;
            });

            return applied;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            await MarshalToUiAsync(() =>
            {
                if (IsRefreshInvalidated(token, generation))
                {
                    return;
                }

                SetActionFeedback($"Failed to refresh service status: {ex.Message}", isError: true);
            });
            return false;
        }
        finally
        {
            lock (refreshSync)
            {
                if (ReferenceEquals(refreshCts, localCts))
                {
                    refreshCts = null;
                }
            }

            localCts.Dispose();
        }
    }

    private (CancellationTokenSource? Cts, CancellationToken Token, long Generation) BeginNewRefresh(
        CancellationToken cancellationToken)
    {
        CancellationTokenSource? previous;
        CancellationTokenSource next;
        CancellationToken token;
        long generation;

        lock (refreshSync)
        {
            if (disposed || IsDisposed || Disposing)
            {
                return (null, CancellationToken.None, 0);
            }

            refreshGeneration++;
            generation = refreshGeneration;
            previous = refreshCts;
            next = cancellationToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                : new CancellationTokenSource();
            token = next.Token;
            refreshCts = next;
        }

        CancelSafely(previous);
        return (next, token, generation);
    }

    private void CancelActiveRefresh()
    {
        CancellationTokenSource? existing;
        lock (refreshSync)
        {
            refreshGeneration++;
            existing = refreshCts;
            refreshCts = null;
        }

        CancelSafely(existing);
    }

    private static void CancelSafely(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private bool IsRefreshInvalidated(CancellationToken token, long generation)
    {
        lock (refreshSync)
        {
            return disposed || IsDisposed || Disposing || token.IsCancellationRequested || generation != refreshGeneration;
        }
    }

    private Task MarshalToUiAsync(Action uiAction) => InvokeOnUiAsync(uiAction, () => disposed);

    private void ApplyStatusSnapshot(ServiceStatusSnapshot snapshot)
    {
        var (badgeText, backColor, foreColor) = GetStatusAppearance(snapshot.State);
        statusIndicatorLabel.Text = badgeText;
        UiThemeApplier.UpdateSemanticColors(statusIndicatorLabel, backColor, foreColor);

        statusDetailLabel.Text = string.IsNullOrWhiteSpace(snapshot.Detail)
            ? $"State: {badgeText}"
            : snapshot.Detail;

        var canManageStaged = snapshot.ScriptsStaged && snapshot.CanControl;
        repairButton.Enabled = canManageStaged;
        uninstallButton.Enabled = canManageStaged;

        if (firstRunPanel.Visible != !snapshot.ScriptsStaged)
        {
            firstRunPanel.Visible = !snapshot.ScriptsStaged;
            if (IsHandleCreated)
            {
                UiFactory.PerformLayoutRecursive(rootLayout);
            }
        }
    }

    private static (string Label, Color BackColor, Color ForeColor) GetStatusAppearance(ServiceInstallState state) =>
        state switch
        {
            ServiceInstallState.Running => ("Running", SystemColors.Info, SystemColors.InfoText),
            ServiceInstallState.Stopped => ("Stopped", SystemColors.Control, SystemColors.ControlText),
            ServiceInstallState.StartPending => ("Starting...", SystemColors.Info, SystemColors.InfoText),
            ServiceInstallState.StopPending => ("Stopping...", SystemColors.Info, SystemColors.InfoText),
            ServiceInstallState.Paused => ("Paused", SystemColors.Control, SystemColors.ControlText),
            ServiceInstallState.NotInstalled => ("Not installed", SystemColors.Control, SystemColors.ControlText),
            ServiceInstallState.AccessDenied => ("Access denied", SystemColors.Highlight, SystemColors.HighlightText),
            ServiceInstallState.Error => ("Error", SystemColors.Highlight, SystemColors.HighlightText),
            _ => ("Unknown", SystemColors.Control, SystemColors.ControlText),
        };

    private void OnAutostartCheckedChanged(object? sender, EventArgs e)
    {
        _ = services;
        SetDirty(true);
    }

    private async void OnRefreshClicked(object? sender, EventArgs e)
    {
        try
        {
            var refreshed = await RefreshStatusCoreAsync(CancellationToken.None);
            if (refreshed && !disposed && !IsDisposed && !Disposing)
            {
                SetActionFeedback("Service status refreshed.", isError: false);
            }
        }
        catch (Exception)
        {
            // RefreshStatusCoreAsync guards against exceptions; avoid crashing the UI thread from async void.
        }
    }

    private void OnRepairClicked(object? sender, EventArgs e)
    {
        ExecuteElevatedOperation(
            ServiceManagementOperation.Repair,
            "Elevated service repair started. Complete the Administrator PowerShell window, then click Refresh Status.");
    }

    private void OnUninstallClicked(object? sender, EventArgs e)
    {
        var confirmed = confirmUninstall(
            "Uninstall Device Control Service?",
            "This will launch an elevated PowerShell prompt to stop and remove DeviceControlService and its Program Files binaries. " +
            "Your %ProgramData%\\DeviceControl\\state\\state.json restore guard remains active and data is kept unless manually removed. Continue?");

        if (!confirmed)
        {
            SetActionFeedback("Service uninstall cancelled.", isError: false);
            return;
        }

        ExecuteElevatedOperation(
            ServiceManagementOperation.Uninstall,
            "Elevated service uninstall started. Complete the Administrator PowerShell window, then click Refresh Status.");
    }

    private void OnCopyInstallCommandClicked(object? sender, EventArgs e)
    {
        try
        {
            copyToClipboard(AdminInstallCommand);
            SetActionFeedback("Copied administrator install command to the clipboard.", isError: false);
        }
        catch (Exception ex)
        {
            SetActionFeedback($"Could not copy install command: {ex.Message}", isError: true);
        }
    }

    private async void OnRunSelfCheckClicked(object? sender, EventArgs e)
    {
        try
        {
            await RunSelfCheckCoreAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // RunSelfCheckCoreAsync handles errors onto the UI safely.
        }
    }

    private void OnCopySelfCheckClicked(object? sender, EventArgs e)
    {
        if (currentSelfCheckReport is null)
        {
            return;
        }

        try
        {
            copyToClipboard(currentSelfCheckReport.FormatSummaryText());
            SetActionFeedback("Copied self-check report to the clipboard.", isError: false);
        }
        catch (Exception ex)
        {
            SetActionFeedback($"Could not copy self-check report: {ex.Message}", isError: true);
        }
    }

    private async Task<SelfCheckReport?> RunSelfCheckCoreAsync(CancellationToken cancellationToken)
    {
        var (localCts, token, generation) = BeginNewSelfCheck(cancellationToken);
        if (localCts is null)
        {
            return null;
        }

        await MarshalToUiAsync(() =>
        {
            if (IsSelfCheckInvalidated(token, generation))
            {
                return;
            }

            runSelfCheckButton.Enabled = false;
            selfCheckSummaryLabel.Text = "Running...";
            UiThemeApplier.UpdateSemanticColors(selfCheckSummaryLabel, SystemColors.Control, SystemColors.ControlText);
        });

        try
        {
            var report = await Task.Run(() => selfCheckRunner.RunAsync(token), token);
            if (IsSelfCheckInvalidated(token, generation))
            {
                return null;
            }

            SelfCheckReport? applied = null;
            await MarshalToUiAsync(() =>
            {
                if (IsSelfCheckInvalidated(token, generation))
                {
                    return;
                }

                currentSelfCheckReport = report;
                ApplySelfCheckReport(report);
                applied = report;
            });

            return applied;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            await MarshalToUiAsync(() =>
            {
                if (IsSelfCheckInvalidated(token, generation))
                {
                    return;
                }

                selfCheckSummaryLabel.Text = "Error";
                UiThemeApplier.UpdateSemanticColors(selfCheckSummaryLabel, SystemColors.Highlight, SystemColors.HighlightText);
                selfCheckResultsTextBox.Text = $"Self-check failed unexpectedly: {ex.Message}";
                runSelfCheckButton.Enabled = true;
            });

            return null;
        }
        finally
        {
            await MarshalToUiAsync(() =>
            {
                if (!disposed && !IsDisposed && !Disposing)
                {
                    runSelfCheckButton.Enabled = true;
                }
            });

            lock (selfCheckSync)
            {
                if (ReferenceEquals(selfCheckCts, localCts))
                {
                    selfCheckCts = null;
                }
            }

            localCts.Dispose();
        }
    }

    private (CancellationTokenSource? Cts, CancellationToken Token, long Generation) BeginNewSelfCheck(
        CancellationToken cancellationToken)
    {
        CancellationTokenSource? previous;
        CancellationTokenSource next;
        CancellationToken token;
        long generation;

        lock (selfCheckSync)
        {
            if (disposed || IsDisposed || Disposing)
            {
                return (null, CancellationToken.None, 0);
            }

            selfCheckGeneration++;
            generation = selfCheckGeneration;
            previous = selfCheckCts;
            next = cancellationToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                : new CancellationTokenSource();
            token = next.Token;
            selfCheckCts = next;
        }

        CancelSafely(previous);
        return (next, token, generation);
    }

    private void CancelActiveSelfCheck()
    {
        CancellationTokenSource? existing;
        lock (selfCheckSync)
        {
            selfCheckGeneration++;
            existing = selfCheckCts;
            selfCheckCts = null;
        }

        CancelSafely(existing);
    }

    private bool IsSelfCheckInvalidated(CancellationToken token, long generation)
    {
        lock (selfCheckSync)
        {
            return disposed || IsDisposed || Disposing || token.IsCancellationRequested || generation != selfCheckGeneration;
        }
    }

    private void ApplySelfCheckReport(SelfCheckReport report)
    {
        var (badgeText, backColor, foreColor) = report.OverallSeverity switch
        {
            SelfCheckSeverity.Pass => ($"{report.PassCount}/{report.Items.Count} Passed", SystemColors.Info, SystemColors.InfoText),
            SelfCheckSeverity.Warning => ($"{report.WarningCount} Warning(s)", SystemColors.Info, UiThemeApplier.WarningSemanticColor),
            _ => ($"{report.FailCount} Failed", SystemColors.Highlight, SystemColors.HighlightText),
        };

        selfCheckSummaryLabel.Text = badgeText;
        UiThemeApplier.UpdateSemanticColors(selfCheckSummaryLabel, backColor, foreColor);
        selfCheckResultsTextBox.Text = report.FormatSummaryText();
        copySelfCheckButton.Enabled = true;
    }

    private void ExecuteElevatedOperation(ServiceManagementOperation operation, string startedMessage)
    {
        if (!scriptValidator.TryBuildSpec(operation, out var spec, out var reason) || spec is null)
        {
            SetActionFeedback($"Launch rejected: {reason}", isError: true);
            return;
        }

        var result = launcher.Launch(spec, out var errorMessage);
        switch (result)
        {
            case ElevatedLaunchResult.Started:
                SetActionFeedback(startedMessage, isError: false);
                break;

            case ElevatedLaunchResult.CancelledByUser:
                SetActionFeedback(
                    "Administrator elevation was cancelled by the user. No changes were made.",
                    isError: false);
                break;

            case ElevatedLaunchResult.Rejected:
                SetActionFeedback(
                    $"Launch rejected: {errorMessage ?? "security validation failed."}",
                    isError: true);
                break;

            case ElevatedLaunchResult.Failed:
            default:
                SetActionFeedback(
                    $"Failed to start elevated script: {errorMessage ?? "unexpected error."}",
                    isError: true);
                break;
        }
    }

    private void SetActionFeedback(string message, bool isError)
    {
        actionFeedbackLabel.Text = message;
        UiThemeApplier.UpdateSemanticColors(
            actionFeedbackLabel,
            isError ? SystemColors.Highlight : SystemColors.Info,
            isError ? SystemColors.HighlightText : SystemColors.InfoText);
        actionFeedbackLabel.Visible = !string.IsNullOrWhiteSpace(message);
        if (IsHandleCreated)
        {
            UiFactory.PerformLayoutRecursive(rootLayout);
        }
    }

    private bool DefaultConfirmUninstall(string title, string message) =>
        MessageBox.Show(
            this,
            message,
            title,
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
}
