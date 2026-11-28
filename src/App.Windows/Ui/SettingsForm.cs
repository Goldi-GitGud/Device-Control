using DeviceControl.App.Windows.Ui.Devices;
using DeviceControl.App.Windows.Ui.FirstRun;
using DeviceControl.App.Windows.Ui.Logs;
using DeviceControl.App.Windows.Ui.Panic;
using DeviceControl.App.Windows.Ui.Shortcuts;
using DeviceControl.App.Windows.Ui.Status;
using DeviceControl.App.Windows.Ui.Theme;

namespace DeviceControl.App.Windows.Ui;

/// <summary>
/// Main WinForms settings shell hosting registered <see cref="ISettingsPage"/> views.
/// </summary>
public sealed class SettingsForm : Form
{
    private const string BaseTitle = "Device Control — Settings";

    private readonly SettingsSessionController controller;
    private readonly AppearancePage? appearancePage;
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
    private bool updatingNavigation;
    private bool closeConfirmed;

    /// <summary>
    /// Initializes the settings shell around <paramref name="services"/> and <paramref name="pages"/>
    /// and immediately loads the current configuration.
    /// </summary>
    public SettingsForm(
        ISettingsHostServices services,
        IReadOnlyList<ISettingsPage> pages,
        Func<string, string, bool>? confirmDiscard = null,
        bool ownsPages = true)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(pages);

        controller = new SettingsSessionController(services, pages);
        appearancePage = controller.Pages.OfType<AppearancePage>().FirstOrDefault();
        activeTheme = appearancePage?.CurrentTheme ?? UiTheme.SystemDefault;
        this.confirmDiscard = confirmDiscard ?? DefaultConfirmDiscard;
        this.ownsPages = ownsPages;

        SuspendLayout();

        Text = BaseTitle;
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

        contentLayout.Controls.Add(bannerPanel, 0, 0);
        contentLayout.Controls.Add(pageHostPanel, 0, 1);

        bodyLayout.Controls.Add(navigationList, 0, 0);
        bodyLayout.Controls.Add(contentLayout, 1, 0);

        var footerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(12, 8, 12, 12),
        };
        footerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        footerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        dirtyStatusLabel = new Label
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 4, 12, 4),
            AccessibleName = "Unsaved changes status",
        };

        saveButton = new Button
        {
            Text = "&Save",
            AccessibleName = "Save",
            AutoSize = true,
            MinimumSize = new Size(88, 28),
            TabIndex = 2,
            Margin = new Padding(0, 0, 8, 0),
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
            Margin = new Padding(0, 0, 8, 0),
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

        var buttonFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        buttonFlow.Controls.Add(saveButton);
        buttonFlow.Controls.Add(applyButton);
        buttonFlow.Controls.Add(cancelButton);

        footerLayout.Controls.Add(dirtyStatusLabel, 0, 0);
        footerLayout.Controls.Add(buttonFlow, 1, 0);

        rootLayout.Controls.Add(bodyLayout, 0, 0);
        rootLayout.Controls.Add(footerLayout, 0, 1);

        Controls.Add(rootLayout);

        AcceptButton = saveButton;
        CancelButton = cancelButton;

        PopulateNavigationList();

        controller.DirtyChanged += OnControllerStateUpdated;
        controller.StateChanged += OnControllerStateUpdated;
        controller.ActivePageChanged += OnControllerActivePageChanged;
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

    /// <summary>Session controller driving this settings shell.</summary>
    public SettingsSessionController Controller => controller;

    /// <summary>Switches the active settings section by <paramref name="pageId"/>.</summary>
    public bool SelectPage(string pageId) => controller.SelectPage(pageId);

    /// <summary>Reloads configuration from the host and refreshes all pages.</summary>
    public void ReloadFromHost() => controller.Load();

    /// <summary>Validates, saves, and reloads configuration without closing the window.</summary>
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

    /// <summary>
    /// Attempts to validate, save, and reload configuration, closing the form only on success.
    /// </summary>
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

    /// <summary>
    /// Prompts to discard if unsaved changes exist, discards them when confirmed, and closes.
    /// Returns false when the user cancels closing.
    /// </summary>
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

    /// <summary>
    /// Closes the form without showing an unsaved-changes discard prompt.
    /// </summary>
    public void ForceCloseWithoutPrompt()
    {
        closeConfirmed = true;
        if (!IsDisposed && !Disposing)
        {
            Close();
        }
    }

    /// <summary>
    /// Creates the default set of settings pages backed by <paramref name="services"/>.
    /// </summary>
    public static IReadOnlyList<ISettingsPage> CreateDefaultPages(
        ISettingsHostServices services,
        string? themePath = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        return new ISettingsPage[]
        {
            new StatusDashboardPage(services),
            new ShortcutsPage(services),
            new PanicPage(services),
            new HardwarePage(services),
            new LogsPage(services),
            new ServiceSetupPage(services),
            new AppearancePage(services, themePath),
        };
    }

    /// <summary>
    /// Creates the default settings shell hosting all standard settings pages.
    /// </summary>
    public static SettingsForm CreateDefault(
        ISettingsHostServices services,
        Func<string, string, bool>? confirmDiscard = null,
        string? themePath = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var form = new SettingsForm(
            services,
            CreateDefaultPages(services, themePath),
            confirmDiscard,
            ownsPages: true);
        form.SuspendLayout();
        form.MinimumSize = new Size(800, 540);
        form.ClientSize = new Size(1000, 680);
        form.ResumeLayout(performLayout: true);
        return form;
    }

    /// <inheritdoc />
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTheme(activeTheme);
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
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

            pageHostPanel.Controls.Clear();
            controller.Dispose();

            if (ownsPages)
            {
                foreach (var page in controller.Pages)
                {
                    page.Dispose();
                }
            }
        }

        base.Dispose(disposing);
    }

    private void PopulateNavigationList()
    {
        updatingNavigation = true;
        try
        {
            navigationList.Items.Clear();
            foreach (var page in controller.Pages)
            {
                navigationList.Items.Add(new NavigationItem(page.PageId, page.Title));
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
            pageHostPanel.Controls.Clear();
            return;
        }

        if (pageHostPanel.Controls.Count == 1 && ReferenceEquals(pageHostPanel.Controls[0], targetView))
        {
            return;
        }

        pageHostPanel.SuspendLayout();
        try
        {
            pageHostPanel.Controls.Clear();
            targetView.Dock = DockStyle.Fill;
            pageHostPanel.Controls.Add(targetView);
            UiThemeApplier.Apply(targetView, activeTheme);
        }
        finally
        {
            pageHostPanel.ResumeLayout(performLayout: true);
        }
    }

    private void ApplyTheme(UiTheme theme)
    {
        activeTheme = theme;
        if (IsDisposed || Disposing)
        {
            return;
        }

        UiThemeApplier.Apply(this, theme);
        foreach (var page in controller.Pages)
        {
            if (!ReferenceEquals(page.View.Parent, pageHostPanel))
            {
                UiThemeApplier.Apply(page.View, theme);
            }
        }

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
