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

        UiFactory.EnableDoubleBuffering(this);

        rootLayout = new StackPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Spacing = 10,
            Margin = new Padding(0),
            Padding = new Padding(0, 0, 4, 0),
        };
        rootLayout.SuspendLayout();

        var portableModeBanner = CreateLabel(
            "Portable mode is active: Device Control is running without the Windows service and stores settings, themes, and logs in the local data\\ folder. " +
            "Cameras, WiFi, and Ethernet require installing the Windows service; logon autostart is disabled in portable mode so no registry startup entries are written.");
        portableModeBanner.Name = "portableModeBanner";
        portableModeBanner.AccessibleName = "Portable mode notice";
        portableModeBanner.BorderStyle = BorderStyle.FixedSingle;
        portableModeBanner.Padding = new Padding(10, 8, 10, 8);
        portableModeBanner.Margin = new Padding(0, 0, 0, 2);
        portableModeBanner.Visible = services.IsPortableMode;
        UiThemeApplier.UpdateSemanticColors(portableModeBanner, SystemColors.Info, SystemColors.InfoText);

        // 1. Startup section
        autostartCheckBox = new CheckBox
        {
            Text = "Start Device Control automatically when I sign in",
            AccessibleName = "Start Device Control automatically when I sign in",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2),
            TabIndex = 0,
            Enabled = !services.IsPortableMode,
        };
        autostartCheckBox.CheckedChanged += OnAutostartCheckedChanged;

        var startupNote = CreateLabel(
            services.IsPortableMode
                ? "Logon autostart is disabled in portable mode so no Windows registry startup entry is created."
                : "Starts the tray icon and global hotkeys in your user session at sign-in without requiring administrator rights. " +
                    "The Windows service starts automatically at system boot.",
            isSecondary: true);

        var startupGroup = CreateSectionGroup("Startup", [autostartCheckBox, startupNote]);

        // 2. Why the LocalSystem Service Is Needed
        var serviceRationaleLabel = CreateLabel(
            "Disabling and restoring cameras or network adapters via Windows device APIs requires elevated Session 0 LocalSystem privileges " +
            "so your hotkeys and tray actions work cleanly from a standard user session." +
            Environment.NewLine + Environment.NewLine +
            "The service also maintains %ProgramData%\\DeviceControl\\state\\state.json so any device disabled by Device Control can be " +
            "safely restored on service startup, crash recovery, or system reboot.");
        var rationaleGroup = CreateSectionGroup("Why the LocalSystem Service Is Needed", [serviceRationaleLabel]);

        // 3. SmartScreen, Antivirus & Trust Limits
        var trustLabel = CreateLabel(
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
            Margin = new Padding(0),
        };

        statusDetailLabel = CreateLabel(string.Empty);
        statusDetailLabel.AccessibleName = "Service status detail";

        var statusRow = new RowPanel
        {
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        statusRow.SuspendLayout();
        statusRow.Controls.Add(statusIndicatorLabel);

        refreshButton = UiFactory.Button("Refresh Status", "Refresh Status", OnRefreshClicked, new Size(105, 28), Padding.Empty, tabIndex: 1);
        repairButton = UiFactory.Button("Repair Service (Admin)", "Repair Service (Admin)", OnRepairClicked, new Size(145, 28), Padding.Empty, tabIndex: 2);
        uninstallButton = UiFactory.Button("Uninstall Service (Admin)", "Uninstall Service (Admin)", OnUninstallClicked, new Size(155, 28), Padding.Empty, tabIndex: 3);

        var actionButtonsRow = new RowPanel
        {
            Wrap = true,
            Spacing = 8,
            Margin = new Padding(0, 2, 0, 2),
            Padding = new Padding(0),
        };
        actionButtonsRow.SuspendLayout();
        actionButtonsRow.Controls.Add(refreshButton);
        actionButtonsRow.Controls.Add(repairButton);
        actionButtonsRow.Controls.Add(uninstallButton);

        actionFeedbackLabel = CreateLabel(string.Empty);
        actionFeedbackLabel.AccessibleName = "Service action feedback";
        actionFeedbackLabel.Visible = false;
        actionFeedbackLabel.Padding = new Padding(8, 6, 8, 6);
        actionFeedbackLabel.BorderStyle = BorderStyle.FixedSingle;

        var firstRunTitleLabel = CreateLabel(
            "First-run installation required: staged admin scripts were not found in %ProgramFiles%\\DeviceControl\\install\\. " +
            "Open an elevated 64-bit PowerShell prompt in the repository root and run:");

        installCommandTextBox = new TextBox
        {
            AccessibleName = "Admin install command",
            Text = AdminInstallCommand,
            ReadOnly = true,
            BackColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            Margin = new Padding(0),
            TabIndex = 4,
        };

        copyInstallCommandButton = UiFactory.Button(
            "Copy Admin Install Command",
            "Copy Admin Install Command",
            OnCopyInstallCommandClicked,
            new Size(190, 28),
            Padding.Empty,
            tabIndex: 5);

        firstRunPanel = new StackPanel
        {
            AccessibleName = "First-run install instructions",
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            Padding = new Padding(10, 8, 10, 8),
            Spacing = 6,
            Margin = new Padding(0, 4, 0, 0),
            Visible = false,
        };
        firstRunPanel.SuspendLayout();
        firstRunPanel.Controls.Add(firstRunTitleLabel);
        firstRunPanel.Controls.Add(installCommandTextBox);
        firstRunPanel.Controls.Add(copyInstallCommandButton);

        var managementGroup = CreateSectionGroup(
            "Service Status & Management",
            [statusRow, statusDetailLabel, actionButtonsRow, actionFeedbackLabel, firstRunPanel]);

        // 5. Read-only Diagnostics & Self-Check
        runSelfCheckButton = UiFactory.Button("Run Self-Check", "Run Self-Check", OnRunSelfCheckClicked, new Size(125, 28), Padding.Empty, tabIndex: 6);
        copySelfCheckButton = UiFactory.Button("Copy Report", "Copy Self-Check Report", OnCopySelfCheckClicked, new Size(105, 28), Padding.Empty, tabIndex: 7);
        copySelfCheckButton.Enabled = false;

        selfCheckSummaryLabel = new Label
        {
            Text = "Not run",
            AccessibleName = "Self-check summary",
            AutoSize = true,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(4, 0, 0, 0),
        };

        var selfCheckRow = new RowPanel
        {
            Wrap = true,
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        selfCheckRow.SuspendLayout();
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
            Height = 138,
            Margin = new Padding(0),
            TabIndex = 8,
            Text = "Click Run Self-Check to verify configuration, service health, IPC protocol, script security, and hardware visibility (read-only).",
        };

        var selfCheckGroup = CreateSectionGroup(
            "Diagnostics & Self-Check",
            [selfCheckRow, selfCheckResultsTextBox]);

        rootLayout.Controls.Add(portableModeBanner);
        rootLayout.Controls.Add(startupGroup);
        rootLayout.Controls.Add(rationaleGroup);
        rootLayout.Controls.Add(trustGroup);
        rootLayout.Controls.Add(managementGroup);
        rootLayout.Controls.Add(selfCheckGroup);

        Controls.Add(rootLayout);

        UiFactory.ResumeLayoutRecursive(this, performLayout: false);

        RefreshStatus();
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

    private static Label CreateLabel(string text, bool isSecondary = false) =>
        UiFactory.Label(
            text,
            foreColor: isSecondary ? SystemColors.GrayText : SystemColors.ControlText,
            margin: new Padding(0, 1, 0, 2));

    private static SectionGroupBox CreateSectionGroup(string title, IReadOnlyList<Control> children)
    {
        var group = new SectionGroupBox
        {
            Text = title,
            Padding = new Padding(12, 8, 12, 10),
            Margin = new Padding(0),
        };
        group.SuspendLayout();

        var stack = new StackPanel
        {
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        stack.SuspendLayout();

        for (var i = 0; i < children.Count; i++)
        {
            stack.Controls.Add(children[i]);
        }

        group.Controls.Add(stack);
        return group;
    }
}
