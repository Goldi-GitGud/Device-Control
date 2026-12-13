using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;
using DeviceControl.App.Windows.Ui.Devices;
using DeviceControl.App.Windows.Ui.FirstRun;
using DeviceControl.App.Windows.Ui.Logs;
using DeviceControl.App.Windows.Ui.Panic;
using DeviceControl.App.Windows.Ui.Shortcuts;
using DeviceControl.App.Windows.Ui.Status;
using DeviceControl.App.Windows.Ui.Theme;

namespace DeviceControl.App.Windows.Ui;

public sealed class SettingsForm : Form
{
    private const string BaseTitle = "Device Control — Settings";

    private readonly SettingsSessionController controller;
    private AppearancePage? appearancePage;
    private readonly Func<string, string, bool> confirmDiscard;
    private readonly bool ownsPages;

    private readonly ListBox navigationList;
    private readonly Panel bannerPanel;
    private readonly Label bannerLabel;
    private readonly Panel pageHostPanel;
    private readonly Label dirtyStatusLabel;
    private readonly Button saveButton;
    private readonly Button applyButton;
    private readonly Button cancelButton;

    private UiTheme activeTheme = UiTheme.SystemDefault;
    private string? themeSaveError;
    private bool themeApplied;
    private bool updatingNavigation;
    private bool closeConfirmed;
    private Icon? windowIcon;
    private Control? currentVisibleView;
    private readonly Dictionary<Control, Size> pageLayoutSizes = new();

    public SettingsForm(
        ISettingsHostServices services,
        IReadOnlyList<ISettingsPage> pages,
        Func<string, string, bool>? confirmDiscard = null,
        bool ownsPages = true)
        : this(
            services,
            new SettingsSessionController(
                services ?? throw new ArgumentNullException(nameof(services)),
                pages ?? throw new ArgumentNullException(nameof(pages))),
            confirmDiscard,
            ownsPages,
            initialTheme: null)
    {
    }

    public SettingsForm(
        ISettingsHostServices services,
        IReadOnlyList<SettingsPageRegistration> pageRegistrations,
        Func<string, string, bool>? confirmDiscard = null,
        bool ownsPages = true,
        UiTheme? initialTheme = null)
        : this(
            services,
            new SettingsSessionController(
                services ?? throw new ArgumentNullException(nameof(services)),
                pageRegistrations ?? throw new ArgumentNullException(nameof(pageRegistrations))),
            confirmDiscard,
            ownsPages,
            initialTheme)
    {
    }

    private SettingsForm(
        ISettingsHostServices services,
        SettingsSessionController controller,
        Func<string, string, bool>? confirmDiscard,
        bool ownsPages,
        UiTheme? initialTheme)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.controller = controller;
        appearancePage = controller.MaterializedPages.OfType<AppearancePage>().FirstOrDefault();
        activeTheme = initialTheme ?? appearancePage?.CurrentTheme ?? UiTheme.SystemDefault;
        this.confirmDiscard = confirmDiscard ?? DefaultConfirmDiscard;
        this.ownsPages = ownsPages;

        SuspendLayout();

        Text = BaseTitle;
        windowIcon = AppIcons.LoadWindowIcon();
        Icon = windowIcon;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(760, 520);
        ClientSize = new Size(920, 620);
        StartPosition = FormStartPosition.CenterScreen;

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var bodyLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        bodyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190F));
        bodyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        bodyLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        navigationList = new ListBox
        {
            AccessibleName = "Settings sections",
            TabIndex = 0,
            Dock = DockStyle.Fill,
            IntegralHeight = false,
            Margin = new Padding(12, 12, 6, 12),
        };
        navigationList.SelectedIndexChanged += OnNavigationSelectedIndexChanged;

        var contentLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(6, 12, 12, 12),
            Padding = new Padding(0),
        };
        contentLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        contentLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        contentLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        bannerLabel = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            AccessibleName = "Settings banner message",
        };

        bannerPanel = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(10, 8, 10, 8),
            Visible = false,
            AccessibleName = "Settings status banner",
        };
        bannerPanel.Controls.Add(bannerLabel);
        bannerPanel.SizeChanged += OnBannerPanelSizeChanged;
        UiThemeApplier.MarkColorUnmanaged(bannerPanel, includeChildren: true);

        pageHostPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Padding(0),
            TabIndex = 1,
            AccessibleName = "Settings page host",
        };
        UiFactory.EnableDoubleBuffering(this);
        UiFactory.EnableDoubleBuffering(pageHostPanel);

        contentLayout.Controls.Add(bannerPanel, 0, 0);
        contentLayout.Controls.Add(pageHostPanel, 0, 1);

        bodyLayout.Controls.Add(navigationList, 0, 0);
        bodyLayout.Controls.Add(contentLayout, 1, 0);

        var footerLayout = new RowPanel
        {
            Dock = DockStyle.Fill,
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(12, 8, 12, 12),
        };

        dirtyStatusLabel = new Label
        {
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 0, 4, 0),
            AccessibleName = "Unsaved changes status",
        };

        saveButton = new Button
        {
            Text = "&Save",
            AccessibleName = "Save",
            AutoSize = true,
            MinimumSize = new Size(88, 28),
            TabIndex = 2,
            Margin = new Padding(0),
        };
        saveButton.Click += OnSaveClicked;

        applyButton = new Button
        {
            Text = "&Apply",
            AccessibleName = "Apply",
            AutoSize = true,
            MinimumSize = new Size(88, 28),
            TabIndex = 3,
            Enabled = false,
            Margin = new Padding(0),
        };
        applyButton.Click += OnApplyClicked;

        cancelButton = new Button
        {
            Text = "Cancel",
            AccessibleName = "Cancel",
            AutoSize = true,
            MinimumSize = new Size(88, 28),
            TabIndex = 4,
            Margin = new Padding(0),
        };
        cancelButton.Click += OnCancelClicked;

        footerLayout.Controls.Add(dirtyStatusLabel);
        footerLayout.Controls.Add(saveButton);
        footerLayout.Controls.Add(applyButton);
        footerLayout.Controls.Add(cancelButton);
        footerLayout.SetFillWeight(dirtyStatusLabel, 1f);

        rootLayout.Controls.Add(bodyLayout, 0, 0);
        rootLayout.Controls.Add(footerLayout, 0, 1);

        Controls.Add(rootLayout);

        AcceptButton = saveButton;
        CancelButton = cancelButton;

        PopulateNavigationList();

        controller.DirtyChanged += OnControllerStateUpdated;
        controller.StateChanged += OnControllerStateUpdated;
        controller.ActivePageChanged += OnControllerActivePageChanged;
        controller.PageMaterialized += OnControllerPageMaterialized;
        if (appearancePage is not null)
        {
            appearancePage.ThemePreviewChanged += OnThemePreviewChanged;
        }

        ResumeLayout(performLayout: true);

        controller.Load();
        SyncActivePageView();
        UpdateShellState();
        ApplyTheme(activeTheme);
    }

    public SettingsSessionController Controller => controller;

    public bool SelectPage(string pageId) => controller.SelectPage(pageId);

    public void ReloadFromHost() => controller.Load();

    public SettingsSaveOutcome TryApply()
    {
        themeSaveError = null;
        var pendingTheme = appearancePage is { IsDirty: true } ? appearancePage.CurrentTheme : null;
        var outcome = controller.Apply();
        if (!outcome.IsSuccess || pendingTheme is null || appearancePage is null)
        {
            return outcome;
        }

        if (!appearancePage.CommitTheme(pendingTheme, out var themeError))
        {
            var message = string.IsNullOrWhiteSpace(themeError)
                ? "Failed to save theme.json."
                : themeError;
            themeSaveError = message;
            UpdateBanner();
            return SettingsSaveOutcome.SaveFailed(message);
        }

        return outcome;
    }

    public bool TrySaveAndClose()
    {
        var outcome = TryApply();
        if (!outcome.IsSuccess)
        {
            return false;
        }

        closeConfirmed = true;
        DialogResult = DialogResult.OK;
        if (!IsDisposed)
        {
            Close();
        }

        return true;
    }

    public bool TryCancelAndClose()
    {
        if (controller.HasUnsavedChanges)
        {
            var confirmed = confirmDiscard(
                "Discard unsaved changes?",
                "You have unsaved settings changes. Discard them and close?");
            if (!confirmed)
            {
                return false;
            }

            controller.DiscardChanges();
        }

        closeConfirmed = true;
        DialogResult = DialogResult.Cancel;
        if (!IsDisposed)
        {
            Close();
        }

        return true;
    }

    public void ForceCloseWithoutPrompt()
    {
        closeConfirmed = true;
        if (!IsDisposed && !Disposing)
        {
            Close();
        }
    }

    public static IReadOnlyList<SettingsPageRegistration> CreateDefaultPageRegistrations(
        ISettingsHostServices services,
        string? themePath = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        return new SettingsPageRegistration[]
        {
            new("status", "Status", 10, () => new StatusDashboardPage(services)),
            new("shortcuts", "Shortcuts", 20, () => new ShortcutsPage(services)),
            new("panic", "Lockdown", 30, () => new PanicPage(services)),
            new("hardware", "Hardware", 40, () => new HardwarePage(services)),
            new("logs", "Logs", 50, () => new LogsPage(services)),
            new("service", "Service & Setup", 60, () => new ServiceSetupPage(services)),
            new("appearance", "Appearance", 70, () => new AppearancePage(services, themePath)),
        };
    }

    public static IReadOnlyList<ISettingsPage> CreateDefaultPages(
        ISettingsHostServices services,
        string? themePath = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        return CreateDefaultPageRegistrations(services, themePath)
            .Select(registration => registration.Factory())
            .ToArray();
    }

    public static SettingsForm CreateDefault(
        ISettingsHostServices services,
        Func<string, string, bool>? confirmDiscard = null,
        string? themePath = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var effectiveThemePath = string.IsNullOrWhiteSpace(themePath)
            ? AppPaths.DefaultThemePath
            : themePath;
        var initialTheme = UiThemeStore.LoadOrDefault(effectiveThemePath).Theme;

        var form = new SettingsForm(
            services,
            CreateDefaultPageRegistrations(services, effectiveThemePath),
            confirmDiscard,
            ownsPages: true,
            initialTheme: initialTheme);
        form.SuspendLayout();
        form.MinimumSize = new Size(860, 580);
        form.ClientSize = new Size(1160, 760);
        form.ResumeLayout(performLayout: true);
        return form;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        var workArea = Screen.FromControl(this).WorkingArea;
        if (workArea.Width > 0 && workArea.Height > 0 && (Width > workArea.Width || Height > workArea.Height))
        {
            Size = new Size(
                Math.Min(Width, workArea.Width),
                Math.Min(Height, workArea.Height));
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTheme(activeTheme);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);

        if (e.Cancel)
        {
            closeConfirmed = false;
            return;
        }

        if (e.CloseReason == CloseReason.UserClosing && !closeConfirmed && controller.HasUnsavedChanges)
        {
            var confirmed = confirmDiscard(
                "Discard unsaved changes?",
                "You have unsaved settings changes. Discard them and close?");
            if (!confirmed)
            {
                e.Cancel = true;
                return;
            }

            controller.DiscardChanges();
            closeConfirmed = true;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (appearancePage is not null)
            {
                appearancePage.ThemePreviewChanged -= OnThemePreviewChanged;
            }

            navigationList.SelectedIndexChanged -= OnNavigationSelectedIndexChanged;
            bannerPanel.SizeChanged -= OnBannerPanelSizeChanged;
            saveButton.Click -= OnSaveClicked;
            applyButton.Click -= OnApplyClicked;
            cancelButton.Click -= OnCancelClicked;

            controller.DirtyChanged -= OnControllerStateUpdated;
            controller.StateChanged -= OnControllerStateUpdated;
            controller.ActivePageChanged -= OnControllerActivePageChanged;
            controller.PageMaterialized -= OnControllerPageMaterialized;

            currentVisibleView = null;
            pageLayoutSizes.Clear();
            pageHostPanel.Controls.Clear();
            controller.Dispose();

            if (ownsPages)
            {
                foreach (var page in controller.MaterializedPages)
                {
                    page.Dispose();
                }
            }

            Icon = null;
            windowIcon?.Dispose();
            windowIcon = null;
        }

        base.Dispose(disposing);
    }

    private void PopulateNavigationList()
    {
        updatingNavigation = true;
        try
        {
            navigationList.Items.Clear();
            foreach (var registration in controller.PageRegistrations)
            {
                navigationList.Items.Add(new NavigationItem(registration.PageId, registration.Title));
            }
        }
        finally
        {
            updatingNavigation = false;
        }
    }

    private void OnNavigationSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (updatingNavigation)
        {
            return;
        }

        if (navigationList.SelectedItem is NavigationItem item)
        {
            controller.SelectPage(item.PageId);
        }
    }

    private void OnSaveClicked(object? sender, EventArgs e) => TrySaveAndClose();

    private void OnApplyClicked(object? sender, EventArgs e) => TryApply();

    private void OnCancelClicked(object? sender, EventArgs e) => TryCancelAndClose();

    private void OnControllerStateUpdated(object? sender, EventArgs e)
    {
        themeSaveError = null;
        UpdateShellState();
    }

    private void OnControllerActivePageChanged(object? sender, EventArgs e) => SyncActivePageView();

    private void OnControllerPageMaterialized(ISettingsPage page)
    {
        if (page is AppearancePage ap && !ReferenceEquals(appearancePage, ap))
        {
            appearancePage = ap;
            appearancePage.ThemePreviewChanged += OnThemePreviewChanged;
        }
    }

    private void OnThemePreviewChanged(UiTheme theme) => ApplyTheme(theme);

    private void OnBannerPanelSizeChanged(object? sender, EventArgs e) => UpdateBannerWrapWidth();

    private void SyncActivePageView()
    {
        var active = controller.ActivePage;

        updatingNavigation = true;
        try
        {
            var selectedIndex = -1;
            if (active is not null)
            {
                for (var i = 0; i < navigationList.Items.Count; i++)
                {
                    if (navigationList.Items[i] is NavigationItem item &&
                        string.Equals(item.PageId, active.PageId, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedIndex = i;
                        break;
                    }
                }
            }

            if (navigationList.SelectedIndex != selectedIndex)
            {
                navigationList.SelectedIndex = selectedIndex;
            }
        }
        finally
        {
            updatingNavigation = false;
        }

        var targetView = active?.View;
        if (targetView is null)
        {
            if (currentVisibleView is not null)
            {
                currentVisibleView.Visible = false;
                currentVisibleView = null;
            }
            return;
        }

        if (ReferenceEquals(currentVisibleView, targetView)
            && ReferenceEquals(targetView.Parent, pageHostPanel))
        {
            return;
        }

        var previousView = currentVisibleView;
        var redrawPaused = pageHostPanel.IsHandleCreated && pageHostPanel.Visible;
        if (redrawPaused)
        {
            UiFactory.SetRedraw(pageHostPanel, false);
        }

        try
        {
            var isHosted = ReferenceEquals(targetView.Parent, pageHostPanel);
            var currentSize = pageHostPanel.ClientSize;
            var needsTheme = themeApplied && !UiThemeApplier.IsUpToDateWithRoot(this, targetView);
            var needsLayout = !isHosted
                || needsTheme
                || !pageLayoutSizes.TryGetValue(targetView, out var prevSize)
                || prevSize != currentSize;

            if (!isHosted)
            {
                var hostSuspended = false;
                UiFactory.SuspendLayoutRecursive(targetView);
                try
                {
                    targetView.Dock = DockStyle.Fill;
                    targetView.Visible = false;
                    pageHostPanel.Controls.Add(targetView);

                    if (needsTheme)
                    {
                        UiThemeApplier.RefreshDynamicSubtree(targetView, performLayout: false);
                    }

                    pageHostPanel.SuspendLayout();
                    hostSuspended = true;
                    targetView.Visible = true;
                    if (previousView is not null && !ReferenceEquals(previousView, targetView))
                    {
                        previousView.Visible = false;
                    }
                }
                finally
                {
                    UiFactory.ResumeLayoutRecursive(targetView, performLayout: false);
                    if (hostSuspended)
                    {
                        pageHostPanel.ResumeLayout(performLayout: true);
                    }

                    UiFactory.PerformLayoutRecursive(targetView);
                }

                pageLayoutSizes[targetView] = pageHostPanel.ClientSize;
            }
            else if (!needsLayout)
            {
                UiFactory.SuspendLayoutRecursive(targetView);
                pageHostPanel.SuspendLayout();
                try
                {
                    targetView.Visible = true;
                    if (previousView is not null && !ReferenceEquals(previousView, targetView))
                    {
                        previousView.Visible = false;
                    }
                }
                finally
                {
                    pageHostPanel.ResumeLayout(performLayout: false);
                    UiFactory.ResumeLayoutRecursive(targetView, performLayout: false);
                }
            }
            else
            {
                if (needsTheme)
                {
                    UiThemeApplier.RefreshDynamicSubtree(targetView, performLayout: false);
                }

                pageHostPanel.SuspendLayout();
                try
                {
                    targetView.Bounds = pageHostPanel.ClientRectangle;
                    targetView.Visible = true;
                    if (previousView is not null && !ReferenceEquals(previousView, targetView))
                    {
                        previousView.Visible = false;
                    }
                }
                finally
                {
                    pageHostPanel.ResumeLayout(performLayout: true);
                    UiFactory.PerformLayoutRecursive(targetView);
                }

                pageLayoutSizes[targetView] = pageHostPanel.ClientSize;
            }

            currentVisibleView = targetView;
        }
        finally
        {
            if (redrawPaused)
            {
                UiFactory.SetRedraw(pageHostPanel, true);
            }
        }
    }

    private void ApplyTheme(UiTheme theme)
    {
        activeTheme = theme;
        themeApplied = true;
        if (IsDisposed || Disposing)
        {
            return;
        }

        pageLayoutSizes.Clear();

        foreach (var page in controller.MaterializedPages)
        {
            if (!ReferenceEquals(page.View.Parent, pageHostPanel))
            {
                UiThemeApplier.Apply(page.View, theme);
            }
        }

        // Apply on the form last so SettingsForm owns the highest theme sequence for RefreshDynamicSubtree.
        UiThemeApplier.Apply(this, theme);

        UpdateBanner();
    }

    private void UpdateShellState()
    {
        var dirty = controller.HasUnsavedChanges;
        Text = dirty ? BaseTitle + " *" : BaseTitle;
        applyButton.Enabled = dirty;
        dirtyStatusLabel.Text = dirty ? "Unsaved changes" : string.Empty;

        UpdateBanner();
    }

    private void UpdateBanner()
    {
        if (!string.IsNullOrWhiteSpace(themeSaveError))
        {
            var (backColor, foreColor) = ResolveBannerColors(isError: true);
            ApplyBannerColors(backColor, foreColor);
            bannerLabel.Text = themeSaveError;
            bannerPanel.Visible = true;
            UpdateBannerWrapWidth();
            return;
        }

        var errors = controller.LastErrors;
        var warnings = controller.LastWarnings;
        var status = controller.LastStatusMessage;

        if (errors.Count > 0)
        {
            var (backColor, foreColor) = ResolveBannerColors(isError: true);
            ApplyBannerColors(backColor, foreColor);
            bannerLabel.Text = BuildBannerText(status, errors.Select(error => error.ToString()));
            bannerPanel.Visible = true;
            UpdateBannerWrapWidth();
            return;
        }

        if (warnings.Count > 0)
        {
            var (backColor, foreColor) = ResolveBannerColors(isError: false);
            ApplyBannerColors(backColor, foreColor);
            bannerLabel.Text = BuildBannerText(status, warnings);
            bannerPanel.Visible = true;
            UpdateBannerWrapWidth();
            return;
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var (backColor, foreColor) = ResolveBannerColors(isError: false);
            ApplyBannerColors(backColor, foreColor);
            bannerLabel.Text = status;
            bannerPanel.Visible = true;
            UpdateBannerWrapWidth();
            return;
        }

        bannerLabel.Text = string.Empty;
        bannerPanel.Visible = false;
    }

    private (Color BackColor, Color ForeColor) ResolveBannerColors(bool isError)
    {
        if (activeTheme.Preset == UiThemePreset.System)
        {
            return isError
                ? (SystemColors.Highlight, SystemColors.HighlightText)
                : (SystemColors.Info, SystemColors.InfoText);
        }

        if (isError)
        {
            var backColor = UiThemeColors.TryParseHex(activeTheme.ErrorBackground, out var parsedBack)
                ? parsedBack
                : SystemColors.Highlight;
            var foreColor = UiThemeColors.TryParseHex(activeTheme.ErrorText, out var parsedFore)
                ? parsedFore
                : SystemColors.HighlightText;
            return (backColor, foreColor);
        }

        var warningBack = UiThemeColors.TryParseHex(activeTheme.WarningBackground, out var parsedWarnBack)
            ? parsedWarnBack
            : SystemColors.Info;
        var warningFore = UiThemeColors.TryParseHex(activeTheme.WarningText, out var parsedWarnFore)
            ? parsedWarnFore
            : SystemColors.InfoText;
        return (warningBack, warningFore);
    }

    private void ApplyBannerColors(Color backColor, Color foreColor)
    {
        bannerPanel.BackColor = backColor;
        bannerPanel.ForeColor = foreColor;
        bannerLabel.BackColor = backColor;
        bannerLabel.ForeColor = foreColor;
    }

    private void UpdateBannerWrapWidth()
    {
        var availableWidth = bannerPanel.ClientSize.Width - bannerPanel.Padding.Horizontal;
        if (availableWidth > 40)
        {
            bannerLabel.MaximumSize = new Size(availableWidth, 0);
        }
    }

    private static string BuildBannerText(string? summary, IEnumerable<string> details)
    {
        var detailLines = details
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToArray();

        if (detailLines.Length == 0)
        {
            return summary ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(summary))
        {
            return string.Join(Environment.NewLine, detailLines);
        }

        var joinedDetails = string.Join(Environment.NewLine, detailLines);
        if (detailLines.Length == 1 && summary.Contains(detailLines[0], StringComparison.Ordinal))
        {
            return summary;
        }

        return summary + Environment.NewLine + joinedDetails;
    }

    private bool DefaultConfirmDiscard(string title, string message) =>
        MessageBox.Show(
            this,
            message,
            title,
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private sealed record NavigationItem(string PageId, string Title)
    {
        public override string ToString() => Title;
    }
}
