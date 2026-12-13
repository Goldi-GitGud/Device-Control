using System.ComponentModel;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.FirstRun;

public sealed partial class ServiceSetupPage
{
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
            "Portable mode is active: Device Control is running without the Windows service and stores settings, themes, and logs in the local data\\ folder. " +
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
}
