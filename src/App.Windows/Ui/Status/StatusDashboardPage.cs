using System.Globalization;
using System.Text;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui.Status;

public sealed class StatusDashboardPage : SettingsPageBase
{
    private readonly ISettingsHostServices services;
    private readonly CancellationTokenSource disposeCts = new();

    private readonly Dictionary<ConfigDeviceKind, FamilyRowControls> familyRows = new();
    private readonly List<Button> actionButtons = new();

    private readonly Button panicAllButton;
    private readonly Button restoreAllButton;
    private readonly Label lastPanicLabel;
    private readonly StatusStrip statusStrip;
    private readonly ToolStripStatusLabel statusStripLabel;
    private readonly Font titleFont;
    private readonly Font familyNameFont;
    private readonly Font badgeFont;

    private bool isBusy;
    private bool isDisposingPage;

    public StatusDashboardPage(ISettingsHostServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.services = services;

        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = SystemColors.Control;
        ForeColor = SystemColors.ControlText;

        titleFont = new Font(Font, FontStyle.Bold);
        familyNameFont = new Font(Font.FontFamily, Font.Size + 0.5F, FontStyle.Bold);
        badgeFont = new Font(Font, FontStyle.Bold);

        SuspendLayout();

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var headerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 4,
            Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(0),
        };
        headerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        headerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        headerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        headerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        headerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var titleLabel = new Label
        {
            Text = "Device Status",
            Font = titleFont,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2),
            AccessibleName = "Device Status",
        };

        var subtitleLabel = new Label
        {
            Text = "Displays verified device states from post-action readback. Families start as Unknown until an action runs in this session.",
            ForeColor = SystemColors.GrayText,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8),
        };

        var globalActionsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };

        var tabIndex = 0;

        panicAllButton = new Button
        {
            Name = "panicAllButton",
            Text = "Lockdown All",
            AccessibleName = "Lockdown All",
            AutoSize = true,
            MinimumSize = new Size(96, 28),
            TabIndex = tabIndex++,
            Margin = new Padding(0, 0, 8, 4),
            Tag = ConfigActionCatalog.PanicAll,
        };
        panicAllButton.Click += OnActionButtonClicked;
        actionButtons.Add(panicAllButton);

        restoreAllButton = new Button
        {
            Name = "restoreAllButton",
            Text = "End Lockdown / Restore All",
            AccessibleName = "End Lockdown / Restore All",
            AutoSize = true,
            MinimumSize = new Size(148, 28),
            TabIndex = tabIndex++,
            Margin = new Padding(0, 0, 12, 4),
        };
        restoreAllButton.Click += OnRestoreAllClicked;
        actionButtons.Add(restoreAllButton);

        lastPanicLabel = new Label
        {
            Name = "lastPanicLabel",
            AccessibleName = "Last lockdown summary",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 6, 0, 4),
            Visible = false,
        };

        globalActionsFlow.Controls.Add(panicAllButton);
        globalActionsFlow.Controls.Add(restoreAllButton);
        globalActionsFlow.Controls.Add(lastPanicLabel);

        var portableModeBanner = new Label
        {
            Name = "portableModeBanner",
            AccessibleName = "Portable mode notice",
            Text =
                "Portable mode is active (no Windows service). Settings, themes, and logs are saved in the data\\ folder beside the executable. " +
                "Microphone mute, Bluetooth toggle, Privacy Curtain, and local profiles work normally; cameras, WiFi, and Ethernet require the installed Windows service.",
            AutoSize = true,
            MaximumSize = new Size(620, 0),
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 6, 8, 6),
            Margin = new Padding(0, 6, 0, 2),
            Visible = services.IsPortableMode,
        };
        UiThemeApplier.UpdateSemanticColors(portableModeBanner, SystemColors.Info, SystemColors.InfoText);
        headerLayout.SizeChanged += (_, _) =>
        {
            var available = Math.Max(320, headerLayout.ClientSize.Width - portableModeBanner.Margin.Horizontal);
            portableModeBanner.MaximumSize = new Size(available, 0);
        };

        headerLayout.Controls.Add(titleLabel, 0, 0);
        headerLayout.Controls.Add(subtitleLabel, 0, 1);
        headerLayout.Controls.Add(globalActionsFlow, 0, 2);
        headerLayout.Controls.Add(portableModeBanner, 0, 3);

        var cardsScrollHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Margin = new Padding(0),
            Padding = new Padding(0),
            AccessibleName = "Device family status list",
        };

        var cardsTable = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = ActionStatusSnapshot.V1Families.Count,
            Margin = new Padding(0),
            Padding = new Padding(0, 0, 4, 0),
        };
        cardsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        for (var i = 0; i < ActionStatusSnapshot.V1Families.Count; i++)
        {
            var family = ActionStatusSnapshot.V1Families[i];
            cardsTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var rowControls = CreateFamilyRow(family, ref tabIndex);
            familyRows[family] = rowControls;
            cardsTable.Controls.Add(rowControls.CardPanel, 0, i);
        }

        cardsScrollHost.Controls.Add(cardsTable);

        statusStripLabel = new ToolStripStatusLabel
        {
            Name = "statusStripLabel",
            AccessibleName = "Status message",
            Spring = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "Ready.",
        };

        statusStrip = new StatusStrip
        {
            Name = "statusStrip",
            AccessibleName = "Status strip",
            Dock = DockStyle.Fill,
            SizingGrip = false,
            Margin = new Padding(0, 8, 0, 0),
        };
        statusStrip.Items.Add(statusStripLabel);

        rootLayout.Controls.Add(headerLayout, 0, 0);
        rootLayout.Controls.Add(cardsScrollHost, 0, 1);
        rootLayout.Controls.Add(statusStrip, 0, 2);

        Controls.Add(rootLayout);

        ResumeLayout(performLayout: true);

        this.services.StatusTracker.Changed += OnStatusTrackerChanged;
        RenderSnapshot(this.services.StatusTracker.GetSnapshot());
    }

    public override string PageId => "status";

    public override string Title => "Status";

    public override int SortOrder => 10;

    public string StatusMessage => statusStripLabel.Text ?? string.Empty;

    public override void LoadFromConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ExecuteLoad(() => RenderSnapshot(services.StatusTracker.GetSnapshot()));
    }

    public override ConfigDocument ApplyToConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document;
    }

    public async Task ExecuteActionAsync(string actionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        if (isBusy || IsPageUnavailable())
        {
            return;
        }

        CancellationTokenSource? linkedCts;
        try
        {
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(disposeCts.Token);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        using (linkedCts)
        {
            SetBusyState(true);
            SetStatusMessage($"Running {actionId}...");

            try
            {
                var result = await services.RunActionAsync(actionId, "ui", linkedCts.Token);
                await RunOnUiAsync(() => SetStatusMessage(FormatActionResultSummary(actionId, result)));
            }
            catch (OperationCanceledException) when (linkedCts.IsCancellationRequested || IsPageUnavailable())
            {
                await RunOnUiAsync(() => SetStatusMessage($"Action '{actionId}' cancelled."));
            }
            catch (Exception ex)
            {
                await RunOnUiAsync(() => SetStatusMessage($"Action '{actionId}' failed: {ex.Message}"));
            }
            finally
            {
                await RunOnUiAsync(() => SetBusyState(false));
            }
        }
    }

    public async Task ExecuteRestoreAllAsync()
    {
        if (isBusy || IsPageUnavailable())
        {
            return;
        }

        CancellationTokenSource? linkedCts;
        try
        {
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(disposeCts.Token);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        using (linkedCts)
        {
            SetBusyState(true);
            SetStatusMessage("Restoring all devices...");

            try
            {
                var outcome = await services.RestoreAllAsync(linkedCts.Token);
                await RunOnUiAsync(() => SetStatusMessage(outcome.Describe()));
            }
            catch (OperationCanceledException) when (linkedCts.IsCancellationRequested || IsPageUnavailable())
            {
                await RunOnUiAsync(() => SetStatusMessage("Restore cancelled."));
            }
            catch (Exception ex)
            {
                await RunOnUiAsync(() => SetStatusMessage($"Restore failed: {ex.Message}"));
            }
            finally
            {
                await RunOnUiAsync(() => SetBusyState(false));
            }
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        if (!IsPageUnavailable())
        {
            RenderSnapshot(services.StatusTracker.GetSnapshot());
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            isDisposingPage = true;
            services.StatusTracker.Changed -= OnStatusTrackerChanged;

            panicAllButton.Click -= OnActionButtonClicked;
            restoreAllButton.Click -= OnRestoreAllClicked;
            foreach (var row in familyRows.Values)
            {
                row.OffButton.Click -= OnActionButtonClicked;
                row.OnButton.Click -= OnActionButtonClicked;
                row.ToggleButton.Click -= OnActionButtonClicked;
            }

            try
            {
                disposeCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            disposeCts.Dispose();
        }

        base.Dispose(disposing);

        if (disposing)
        {
            titleFont.Dispose();
            familyNameFont.Dispose();
            badgeFont.Dispose();
        }
    }

    private FamilyRowControls CreateFamilyRow(ConfigDeviceKind family, ref int tabIndex)
    {
        var cardPanel = new Panel
        {
            Name = $"familyCard_{family}",
            AccessibleName = $"{FormatFamilyDisplayName(family)} status",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            Padding = new Padding(10, 8, 10, 8),
            Margin = new Padding(0, 0, 0, 8),
        };

        var rowLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0),
            BackColor = SystemColors.Window,
        };
        rowLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        rowLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        rowLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var infoLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0),
            Padding = new Padding(0),
            BackColor = SystemColors.Window,
        };
        infoLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        infoLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        infoLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        infoLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var headerFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4),
            Padding = new Padding(0),
            BackColor = SystemColors.Window,
        };

        var familyLabel = new Label
        {
            Name = $"familyLabel_{family}",
            Text = FormatFamilyDisplayName(family),
            Font = familyNameFont,
            AutoSize = true,
            Margin = new Padding(0, 2, 8, 0),
        };

        var stateBadge = new Label
        {
            Name = $"stateBadge_{family}",
            AccessibleName = $"{family} verified state",
            Font = badgeFont,
            AutoSize = true,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(6, 2, 6, 2),
            Margin = new Padding(0, 0, 8, 0),
            TextAlign = ContentAlignment.MiddleCenter,
        };

        var mechanismLabel = new Label
        {
            Name = $"mechanismLabel_{family}",
            AccessibleName = $"{family} mechanism",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 3, 0, 0),
        };

        headerFlow.Controls.Add(familyLabel);
        headerFlow.Controls.Add(stateBadge);
        headerFlow.Controls.Add(mechanismLabel);

        var resultLabel = new Label
        {
            Name = $"resultLabel_{family}",
            AccessibleName = $"{family} last result",
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 2),
        };

        var metaFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0),
            Padding = new Padding(0),
            BackColor = SystemColors.Window,
        };

        var updatedAtLabel = new Label
        {
            Name = $"updatedAtLabel_{family}",
            AccessibleName = $"{family} updated at",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 0, 14, 0),
        };

        var durationLabel = new Label
        {
            Name = $"durationLabel_{family}",
            AccessibleName = $"{family} duration",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0),
        };

        metaFlow.Controls.Add(updatedAtLabel);
        metaFlow.Controls.Add(durationLabel);

        infoLayout.Controls.Add(headerFlow, 0, 0);
        infoLayout.Controls.Add(resultLabel, 0, 1);
        infoLayout.Controls.Add(metaFlow, 0, 2);

        var buttonFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Margin = new Padding(8, 0, 0, 0),
            Padding = new Padding(0),
            BackColor = SystemColors.Window,
        };

        var offButton = CreateDeviceActionButton(family, ConfigActionVerb.Off, "Off", ref tabIndex, new Padding(0, 0, 6, 0));
        var onButton = CreateDeviceActionButton(family, ConfigActionVerb.On, "On", ref tabIndex, new Padding(0, 0, 6, 0));
        var toggleButton = CreateDeviceActionButton(family, ConfigActionVerb.Toggle, "Toggle", ref tabIndex, new Padding(0));

        buttonFlow.Controls.Add(offButton);
        buttonFlow.Controls.Add(onButton);
        buttonFlow.Controls.Add(toggleButton);

        rowLayout.Controls.Add(infoLayout, 0, 0);
        rowLayout.Controls.Add(buttonFlow, 1, 0);
        cardPanel.Controls.Add(rowLayout);

        return new FamilyRowControls(
            cardPanel,
            stateBadge,
            mechanismLabel,
            resultLabel,
            updatedAtLabel,
            durationLabel,
            offButton,
            onButton,
            toggleButton);
    }

    private Button CreateDeviceActionButton(
        ConfigDeviceKind family,
        ConfigActionVerb verb,
        string text,
        ref int tabIndex,
        Padding margin)
    {
        var button = new Button
        {
            Name = $"{verb.ToString().ToLowerInvariant()}Button_{family}",
            Text = text,
            AccessibleName = $"{family} {text}",
            AutoSize = true,
            MinimumSize = new Size(58, 26),
            TabIndex = tabIndex++,
            Margin = margin,
            Tag = ConfigActionCatalog.DeviceActionId(family, verb),
        };
        button.Click += OnActionButtonClicked;
        actionButtons.Add(button);
        return button;
    }

    private async void OnActionButtonClicked(object? sender, EventArgs e)
    {
        if (sender is Button { Tag: string actionId })
        {
            try
            {
                await ExecuteActionAsync(actionId);
            }
            catch (Exception)
            {
            }
        }
    }

    private async void OnRestoreAllClicked(object? sender, EventArgs e)
    {
        try
        {
            await ExecuteRestoreAllAsync();
        }
        catch (Exception)
        {
        }
    }

    private void OnStatusTrackerChanged(ActionStatusSnapshot snapshot) =>
        PostToUi(() => ApplySnapshotIfAlive(snapshot), IsPageUnavailable);

    private void ApplySnapshotIfAlive(ActionStatusSnapshot snapshot)
    {
        if (IsPageUnavailable())
        {
            return;
        }

        RenderSnapshot(snapshot);
    }

    private void RenderSnapshot(ActionStatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        SuspendLayout();
        try
        {
            foreach (var family in ActionStatusSnapshot.V1Families)
            {
                if (!familyRows.TryGetValue(family, out var row))
                {
                    continue;
                }

                var status = snapshot.Families.TryGetValue(family, out var found)
                    ? found
                    : DeviceFamilyStatus.Unknown(family);

                ApplyFamilyStatus(row, status);
            }

            if (snapshot.LastPanic is { } lastPanic)
            {
                lastPanicLabel.Text = $"Last lockdown: {FormatActionResultSummary(lastPanic.ActionId, lastPanic.Result)}";
                lastPanicLabel.Visible = true;
            }
            else
            {
                lastPanicLabel.Text = string.Empty;
                lastPanicLabel.Visible = false;
            }
        }
        finally
        {
            ResumeLayout(performLayout: true);
        }
    }

    private static void ApplyFamilyStatus(FamilyRowControls row, DeviceFamilyStatus status)
    {
        var (stateText, backColor, foreColor) = status.State switch
        {
            VerifiedActionState.Off => ("Off", SystemColors.Highlight, SystemColors.HighlightText),
            VerifiedActionState.On => ("On", SystemColors.ControlLight, SystemColors.ControlText),
            _ => ("Unknown", SystemColors.Info, SystemColors.InfoText),
        };

        row.StateBadge.Text = stateText;
        UiThemeApplier.UpdateSemanticColors(row.StateBadge, backColor, foreColor);

        row.MechanismLabel.Text = !string.IsNullOrWhiteSpace(status.Mechanism)
            ? $"Mechanism: {status.Mechanism.Trim()}"
            : "Mechanism: \u2014";

        row.ResultLabel.Text = FormatLastOperation(status);

        row.UpdatedAtLabel.Text = status.UpdatedAt.HasValue
            ? $"Updated: {status.UpdatedAt.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)}"
            : "Updated: \u2014";

        row.DurationLabel.Text = status.LastDuration.HasValue
            ? $"Duration: {FormatDuration(status.LastDuration.Value)}"
            : "Duration: \u2014";
    }

    private void SetBusyState(bool busy)
    {
        if (IsPageUnavailable())
        {
            return;
        }

        isBusy = busy;
        foreach (var button in actionButtons)
        {
            button.Enabled = !busy;
        }
    }

    private void SetStatusMessage(string message)
    {
        if (IsPageUnavailable())
        {
            return;
        }

        statusStripLabel.Text = message;
        statusStripLabel.ToolTipText = message;
    }

    private bool IsPageUnavailable() => isDisposingPage || IsDisposed || Disposing;

    private async Task RunOnUiAsync(Action action)
    {
        if (IsPageUnavailable())
        {
            return;
        }

        if (!InvokeRequired)
        {
            if (IsUiThread)
            {
                action();
            }

            return;
        }

        if (!IsHandleCreated)
        {
            return;
        }

        try
        {
            await InvokeAsync(action);
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static string FormatLastOperation(DeviceFamilyStatus status)
    {
        if (status.LastStatus is null)
        {
            return "Last result: No operations recorded yet.";
        }

        var builder = new StringBuilder();
        builder.Append("Last result: ");
        builder.Append(status.LastStatus.Value);

        if (!string.IsNullOrWhiteSpace(status.LastActionId))
        {
            builder.Append(" [");
            builder.Append(status.LastActionId.Trim());
            builder.Append(']');
        }

        AppendMessageAndDetail(builder, status.Message, status.Detail);
        return builder.ToString();
    }

    private static string FormatActionResultSummary(string actionId, ActionResult result)
    {
        var builder = new StringBuilder();
        builder.Append(actionId);
        builder.Append(": ");
        builder.Append(result.Status);

        if (result.Failure is not null)
        {
            builder.Append(" (");
            builder.Append(result.Failure.Value);
            builder.Append(')');
        }

        AppendMessageAndDetail(builder, result.Message, result.Detail);
        return builder.ToString();
    }

    private static void AppendMessageAndDetail(StringBuilder builder, string? message, string? detail)
    {
        var hasMessage = !string.IsNullOrWhiteSpace(message);
        var hasDetail = !string.IsNullOrWhiteSpace(detail);

        if (!hasMessage && !hasDetail)
        {
            return;
        }

        builder.Append(" \u2014 ");
        if (hasMessage)
        {
            var trimmedMessage = message!.Trim();
            builder.Append(trimmedMessage);

            if (hasDetail)
            {
                var trimmedDetail = detail!.Trim();
                if (!trimmedMessage.Contains(trimmedDetail, StringComparison.OrdinalIgnoreCase))
                {
                    builder.Append(" (");
                    builder.Append(trimmedDetail);
                    builder.Append(')');
                }
            }
        }
        else
        {
            builder.Append(detail!.Trim());
        }
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        if (duration.TotalSeconds >= 1.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{duration.TotalSeconds:0.##} s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(duration.TotalMilliseconds):0} ms");
    }

    private sealed record FamilyRowControls(
        Panel CardPanel,
        Label StateBadge,
        Label MechanismLabel,
        Label ResultLabel,
        Label UpdatedAtLabel,
        Label DurationLabel,
        Button OffButton,
        Button OnButton,
        Button ToggleButton);
}
