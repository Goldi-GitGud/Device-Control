using System.ComponentModel;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.FirstRun;

public sealed class ServiceSetupPage : SettingsPageBase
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

    private readonly TableLayoutPanel rootLayout;
    private readonly CheckBox autostartCheckBox;
    private readonly Label statusIndicatorLabel;
    private readonly Label statusDetailLabel;
    private readonly Button refreshButton;
    private readonly Button repairButton;
    private readonly Button uninstallButton;
    private readonly Panel firstRunPanel;
    private readonly TextBox installCommandTextBox;
    private readonly Button copyInstallCommandButton;
    private readonly Label actionFeedbackLabel;
    private readonly Button runSelfCheckButton;
    private readonly Button copySelfCheckButton;
    private readonly Label selfCheckSummaryLabel;
    private readonly TextBox selfCheckResultsTextBox;
    private readonly List<Label> wrappingLabels = new();
    private readonly object refreshSync = new();
    private readonly object selfCheckSync = new();

    private ServiceStatusSnapshot currentSnapshot = new();
    private SelfCheckReport? currentSelfCheckReport;
    private CancellationTokenSource? refreshCts;
    private CancellationTokenSource? selfCheckCts;
    private long refreshGeneration;
    private long selfCheckGeneration;
    private bool disposed;

    public ServiceSetupPage(
        ISettingsHostServices services,
        IServiceStatusProbe? statusProbe = null,
        IElevatedProcessLauncher? launcher = null,
        IPathSecurityChecker? securityChecker = null,
        string? trustedScriptsDirectory = null,
        Func<string, string, bool>? confirmUninstall = null,
        Action<string>? copyToClipboard = null,
        IServiceSelfCheckRunner? selfCheckRunner = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.services = services;
        var resolvedTrustedDirectory = string.IsNullOrWhiteSpace(trustedScriptsDirectory)
            ? ServiceScriptValidator.DefaultTrustedScriptsDirectory
            : trustedScriptsDirectory;
        var resolvedSecurityChecker = securityChecker ?? new WindowsPathSecurityChecker();

        scriptValidator = new ServiceScriptValidator(resolvedSecurityChecker, resolvedTrustedDirectory);
        this.statusProbe = statusProbe ?? new WindowsServiceStatusProbe(trustedScriptsDirectory: resolvedTrustedDirectory);
        this.selfCheckRunner = selfCheckRunner ?? new ServiceSelfCheckRunner(services, this.statusProbe, scriptValidator);
        this.launcher = launcher ?? new WindowsElevatedProcessLauncher(scriptValidator);
        this.confirmUninstall = confirmUninstall ?? DefaultConfirmUninstall;
        this.copyToClipboard = copyToClipboard ?? Clipboard.SetText;

        SuspendLayout();

        AutoScroll = true;

        rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var portableModeBanner = CreateWrappingLabel(
            "Portable mode is active: Device Control is running without the Windows service and stores settings, themes, OBS configuration, and logs in the local data\\ folder. " +
            "Cameras, WiFi, and Ethernet require installing the Windows service; logon autostart is disabled in portable mode so no registry startup entries are written.");
        portableModeBanner.Name = "portableModeBanner";
        portableModeBanner.AccessibleName = "Portable mode notice";
        portableModeBanner.BorderStyle = BorderStyle.FixedSingle;
        portableModeBanner.Padding = new Padding(10, 8, 10, 8);
        portableModeBanner.Margin = new Padding(0, 0, 0, 10);
        portableModeBanner.Visible = services.IsPortableMode;
        UiThemeApplier.UpdateSemanticColors(portableModeBanner, SystemColors.Info, SystemColors.InfoText);

        // 1. Startup section
        autostartCheckBox = new CheckBox
        {
            Text = "Start Device Control automatically when I sign in",
            AccessibleName = "Start Device Control automatically when I sign in",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4),
            TabIndex = 0,
            Enabled = !services.IsPortableMode,
        };
        autostartCheckBox.CheckedChanged += OnAutostartCheckedChanged;

        var startupNote = CreateWrappingLabel(
            services.IsPortableMode
                ? "Logon autostart is disabled in portable mode so no Windows registry startup entry is created."
                : "Starts the tray icon and global hotkeys in your user session at sign-in without requiring administrator rights. " +
                    "The Windows service starts automatically at system boot.",
            isSecondary: true);

        var startupGroup = CreateSectionGroup("Startup", [autostartCheckBox, startupNote]);

        // 2. Why the LocalSystem Service Is Needed
        var serviceRationaleLabel = CreateWrappingLabel(
            "Disabling and restoring cameras or network adapters via Windows device APIs requires elevated Session 0 LocalSystem privileges " +
            "so your hotkeys and tray actions work cleanly from a standard user session." +
            Environment.NewLine + Environment.NewLine +
            "The service also maintains %ProgramData%\\DeviceControl\\state\\state.json so any device disabled by Device Control can be " +
            "safely restored on service startup, crash recovery, or system reboot.");
        var rationaleGroup = CreateSectionGroup("Why the LocalSystem Service Is Needed", [serviceRationaleLabel]);

        // 3. SmartScreen, Antivirus & Trust Limits
        var trustLabel = CreateWrappingLabel(
            "• SmartScreen (unsigned local builds): Locally built executables are unsigned, so Windows SmartScreen may show " +
            "\"Windows protected your PC\". Verify the source before choosing More info → Run anyway." +
            Environment.NewLine +
            "• Antivirus & security tools: Hardware state tools may trigger heuristic alerts; inspect detections against your build output." +
            Environment.NewLine +
            "• Standard UAC consent: Repair and Uninstall always trigger a standard Windows UAC prompt and never bypass UAC." +
            Environment.NewLine +
            "• Admin-owned install boundary: Service binaries and staged management scripts live under %ProgramFiles%\\DeviceControl\\ " +
            "(SYSTEM and Administrators Full Control; standard users Read & Execute only).");
        var trustGroup = CreateSectionGroup("SmartScreen, Antivirus & Trust Limits", [trustLabel]);

        // 4. Service Status & Management
        statusIndicatorLabel = new Label
        {
            AccessibleName = "Service status indicator",
            AutoSize = true,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 0, 8, 6),
        };

        statusDetailLabel = CreateWrappingLabel(string.Empty);
        statusDetailLabel.AccessibleName = "Service status detail";

        var statusRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4),
            Padding = new Padding(0),
        };
        statusRow.Controls.Add(statusIndicatorLabel);

        refreshButton = new Button
        {
            Text = "Refresh Status",
            AccessibleName = "Refresh Status",
            AutoSize = true,
            MinimumSize = new Size(105, 28),
            Margin = new Padding(0, 0, 8, 6),
            TabIndex = 1,
        };
        refreshButton.Click += OnRefreshClicked;

        repairButton = new Button
        {
            Text = "Repair Service (Admin)",
            AccessibleName = "Repair Service (Admin)",
            AutoSize = true,
            MinimumSize = new Size(145, 28),
            Margin = new Padding(0, 0, 8, 6),
            TabIndex = 2,
        };
        repairButton.Click += OnRepairClicked;

        uninstallButton = new Button
        {
            Text = "Uninstall Service (Admin)",
            AccessibleName = "Uninstall Service (Admin)",
            AutoSize = true,
            MinimumSize = new Size(155, 28),
            Margin = new Padding(0, 0, 0, 6),
            TabIndex = 3,
        };
        uninstallButton.Click += OnUninstallClicked;

        var actionButtonsFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 4, 0, 4),
            Padding = new Padding(0),
        };
        actionButtonsFlow.Controls.Add(refreshButton);
        actionButtonsFlow.Controls.Add(repairButton);
        actionButtonsFlow.Controls.Add(uninstallButton);

        actionFeedbackLabel = CreateWrappingLabel(string.Empty);
        actionFeedbackLabel.AccessibleName = "Service action feedback";
        actionFeedbackLabel.Visible = false;
        actionFeedbackLabel.Padding = new Padding(8, 6, 8, 6);
        actionFeedbackLabel.BorderStyle = BorderStyle.FixedSingle;

        var firstRunTitleLabel = CreateWrappingLabel(
            "First-run installation required: staged admin scripts were not found in %ProgramFiles%\\DeviceControl\\install\\. " +
            "Open an elevated 64-bit PowerShell prompt in the repository root and run:");

        installCommandTextBox = new TextBox
        {
            AccessibleName = "Admin install command",
            Text = AdminInstallCommand,
            ReadOnly = true,
            Dock = DockStyle.Top,
            BackColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            Margin = new Padding(0, 4, 0, 6),
            TabIndex = 4,
        };

        copyInstallCommandButton = new Button
        {
            Text = "Copy Admin Install Command",
            AccessibleName = "Copy Admin Install Command",
            AutoSize = true,
            MinimumSize = new Size(190, 28),
            Margin = new Padding(0),
            TabIndex = 5,
        };
        copyInstallCommandButton.Click += OnCopyInstallCommandClicked;

        var firstRunLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        firstRunLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        firstRunLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        firstRunLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        firstRunLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        firstRunLayout.Controls.Add(firstRunTitleLabel, 0, 0);
        firstRunLayout.Controls.Add(installCommandTextBox, 0, 1);
        firstRunLayout.Controls.Add(copyInstallCommandButton, 0, 2);

        firstRunPanel = new Panel
        {
            AccessibleName = "First-run install instructions",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            Padding = new Padding(10, 8, 10, 8),
            Margin = new Padding(0, 6, 0, 4),
            Visible = false,
        };
        firstRunPanel.Controls.Add(firstRunLayout);

        var managementGroup = CreateSectionGroup(
            "Service Status & Management",
            [statusRow, statusDetailLabel, actionButtonsFlow, actionFeedbackLabel, firstRunPanel]);

        // 5. Read-only Diagnostics & Self-Check
        runSelfCheckButton = new Button
        {
            Text = "Run Self-Check",
            AccessibleName = "Run Self-Check",
            AutoSize = true,
            MinimumSize = new Size(125, 28),
            Margin = new Padding(0, 0, 8, 6),
            TabIndex = 6,
        };
        runSelfCheckButton.Click += OnRunSelfCheckClicked;

        copySelfCheckButton = new Button
        {
            Text = "Copy Report",
            AccessibleName = "Copy Self-Check Report",
            AutoSize = true,
            MinimumSize = new Size(105, 28),
            Margin = new Padding(0, 0, 10, 6),
            TabIndex = 7,
            Enabled = false,
        };
        copySelfCheckButton.Click += OnCopySelfCheckClicked;

        selfCheckSummaryLabel = new Label
        {
            Text = "Not run",
            AccessibleName = "Self-check summary",
            AutoSize = true,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 2, 0, 6),
        };

        var selfCheckRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4),
            Padding = new Padding(0),
        };
        selfCheckRow.Controls.Add(runSelfCheckButton);
        selfCheckRow.Controls.Add(copySelfCheckButton);
        selfCheckRow.Controls.Add(selfCheckSummaryLabel);

        selfCheckResultsTextBox = new TextBox
        {
            AccessibleName = "Self-check results",
            Multiline = true,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Top,
            Height = 138,
            Margin = new Padding(0),
            TabIndex = 8,
            Text = "Click Run Self-Check to verify configuration, service health, IPC protocol, script security, and hardware visibility (read-only).",
        };

        var selfCheckGroup = CreateSectionGroup(
            "Diagnostics & Self-Check",
            [selfCheckRow, selfCheckResultsTextBox]);

        rootLayout.Controls.Add(portableModeBanner, 0, 0);
        rootLayout.Controls.Add(startupGroup, 0, 1);
        rootLayout.Controls.Add(rationaleGroup, 0, 2);
        rootLayout.Controls.Add(trustGroup, 0, 3);
        rootLayout.Controls.Add(managementGroup, 0, 4);
        rootLayout.Controls.Add(selfCheckGroup, 0, 5);

        Controls.Add(rootLayout);

        SizeChanged += OnPageSizeChanged;

        ResumeLayout(performLayout: true);

        RefreshStatus();
        UpdateWrapWidths();
    }

    public override string PageId => "service";

    public override string Title => "Service & Setup";

    public override int SortOrder => 60;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ServiceStatusSnapshot CurrentStatus => currentSnapshot;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AutostartChecked
    {
        get => autostartCheckBox.Checked;
        set => autostartCheckBox.Checked = value;
    }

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

            SizeChanged -= OnPageSizeChanged;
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

        firstRunPanel.Visible = !snapshot.ScriptsStaged;
        UpdateWrapWidths();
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
        UpdateWrapWidths();
    }

    private void OnPageSizeChanged(object? sender, EventArgs e) => UpdateWrapWidths();

    private void UpdateWrapWidths()
    {
        var available = Math.Max(220, ClientSize.Width - Padding.Horizontal - 36);
        foreach (var label in wrappingLabels)
        {
            label.MaximumSize = new Size(available, 0);
        }
    }

    private Label CreateWrappingLabel(string text, bool isSecondary = false)
    {
        var label = new Label
        {
            Text = text,
            AutoSize = true,
            ForeColor = isSecondary ? SystemColors.GrayText : SystemColors.ControlText,
            Margin = new Padding(0, 2, 0, 4),
        };
        wrappingLabels.Add(label);
        return label;
    }

    private static GroupBox CreateSectionGroup(string title, IReadOnlyList<Control> children)
    {
        var group = new GroupBox
        {
            Text = title,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12, 8, 12, 10),
            Margin = new Padding(0, 0, 0, 10),
        };

        var stack = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = children.Count,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        for (var i = 0; i < children.Count; i++)
        {
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.Controls.Add(children[i], 0, i);
        }

        group.Controls.Add(stack);
        return group;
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
