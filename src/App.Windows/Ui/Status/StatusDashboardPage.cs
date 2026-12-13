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
        UiFactory.EnableDoubleBuffering(this);

        titleFont = new Font(Font, FontStyle.Bold);
        familyNameFont = new Font(Font.FontFamily, Font.Size + 0.5F, FontStyle.Bold);
        badgeFont = new Font(Font, FontStyle.Bold);

        SuspendLayout();

        var rootLayout = new StackPanel
        {
            Dock = DockStyle.Fill,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        rootLayout.SuspendLayout();

        var headerLayout = new StackPanel
        {
            Spacing = 4,
            Margin = new Padding(0, 0, 0, 2),
            Padding = new Padding(0),
        };
        headerLayout.SuspendLayout();

        var titleLabel = UiFactory.Label(
            "Device Status",
            font: titleFont,
            margin: new Padding(0, 0, 0, 2),
            accessibleName: "Device Status");

        var subtitleLabel = UiFactory.Label(
            "Displays verified device states from post-action readback. Families start as Unknown until an action runs in this session.",
            foreColor: SystemColors.GrayText,
            margin: new Padding(0, 0, 0, 4));

        var globalActionsRow = new RowPanel
        {
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        globalActionsRow.SuspendLayout();

        var tabIndex = 0;

        panicAllButton = UiFactory.Button(
            "Lockdown All",
            "Lockdown All",
            OnActionButtonClicked,
            new Size(96, 28),
            new Padding(0),
            tabIndex: tabIndex++,
            name: "panicAllButton");
        panicAllButton.Tag = ConfigActionCatalog.PanicAll;
        actionButtons.Add(panicAllButton);

        restoreAllButton = UiFactory.Button(
            "End Lockdown / Restore All",
            "End Lockdown / Restore All",
            OnRestoreAllClicked,
            new Size(148, 28),
            new Padding(0),
            tabIndex: tabIndex++,
            name: "restoreAllButton");
        actionButtons.Add(restoreAllButton);

        lastPanicLabel = UiFactory.Label(
            string.Empty,
            foreColor: SystemColors.GrayText,
            margin: new Padding(4, 0, 0, 0),
            accessibleName: "Last lockdown summary");
        lastPanicLabel.Name = "lastPanicLabel";
        lastPanicLabel.Visible = false;

        globalActionsRow.Controls.Add(panicAllButton);
        globalActionsRow.Controls.Add(restoreAllButton);
        globalActionsRow.Controls.Add(lastPanicLabel);
        globalActionsRow.SetFillWeight(lastPanicLabel, 1f);

        var portableModeBanner = new Label
        {
            Name = "portableModeBanner",
            AccessibleName = "Portable mode notice",
            Text =
                "Portable mode is active (no Windows service). Settings, themes, and logs are saved in the data\\ folder beside the executable. " +
                "Microphone mute, Bluetooth toggle, Privacy Curtain, and local profiles work normally; cameras, WiFi, and Ethernet require the installed Windows service.",
            AutoSize = true,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 6, 8, 6),
            Margin = new Padding(0, 4, 0, 2),
            Visible = services.IsPortableMode,
        };
        UiThemeApplier.UpdateSemanticColors(portableModeBanner, SystemColors.Info, SystemColors.InfoText);

        headerLayout.Controls.Add(titleLabel);
        headerLayout.Controls.Add(subtitleLabel);
        headerLayout.Controls.Add(globalActionsRow);
        headerLayout.Controls.Add(portableModeBanner);

        var cardsScrollHost = new StackPanel
        {
            AutoScroll = true,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0, 0, 4, 0),
            AccessibleName = "Device family status list",
        };
        cardsScrollHost.SuspendLayout();

        foreach (var family in ActionStatusSnapshot.V1Families)
        {
            var rowControls = CreateFamilyRow(family, ref tabIndex);
            familyRows[family] = rowControls;
            cardsScrollHost.Controls.Add(rowControls.CardPanel);
        }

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
            SizingGrip = false,
            Margin = new Padding(0, 2, 0, 0),
        };
        statusStrip.Items.Add(statusStripLabel);

        rootLayout.Controls.Add(headerLayout);
        rootLayout.Controls.Add(cardsScrollHost);
        rootLayout.Controls.Add(statusStrip);
        rootLayout.FillChild = cardsScrollHost;

        Controls.Add(rootLayout);

        UiFactory.ResumeLayoutRecursive(this, performLayout: false);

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
        var cardPanel = new RowPanel
        {
            Name = $"familyCard_{family}",
            AccessibleName = $"{FormatFamilyDisplayName(family)} status",
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            Padding = new Padding(12, 8, 12, 8),
            Spacing = 12,
            Margin = new Padding(0),
        };
        cardPanel.SuspendLayout();

        var leftStack = new StackPanel
        {
            BackColor = SystemColors.Window,
            Spacing = 3,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        leftStack.SuspendLayout();

        var headerRow = new RowPanel
        {
            BackColor = SystemColors.Window,
            Wrap = true,
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        headerRow.SuspendLayout();

        var familyLabel = UiFactory.Label(
            FormatFamilyDisplayName(family),
            font: familyNameFont);
        familyLabel.Name = $"familyLabel_{family}";

        var stateBadge = UiFactory.Label(
            string.Empty,
            font: badgeFont,
            accessibleName: $"{family} verified state");
        stateBadge.Name = $"stateBadge_{family}";
        stateBadge.BorderStyle = BorderStyle.FixedSingle;
        stateBadge.Padding = new Padding(6, 2, 6, 2);
        stateBadge.TextAlign = ContentAlignment.MiddleCenter;

        var mechanismLabel = UiFactory.Label(
            string.Empty,
            foreColor: SystemColors.GrayText,
            accessibleName: $"{family} mechanism");
        mechanismLabel.Name = $"mechanismLabel_{family}";

        headerRow.Controls.Add(familyLabel);
        headerRow.Controls.Add(stateBadge);
        headerRow.Controls.Add(mechanismLabel);

        var resultLabel = UiFactory.Label(
            string.Empty,
            accessibleName: $"{family} last result");
        resultLabel.Name = $"resultLabel_{family}";

        var metaRow = new RowPanel
        {
            BackColor = SystemColors.Window,
            Wrap = true,
            Spacing = 14,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        metaRow.SuspendLayout();

        var updatedAtLabel = UiFactory.Label(
            string.Empty,
            foreColor: SystemColors.GrayText,
            accessibleName: $"{family} updated at");
        updatedAtLabel.Name = $"updatedAtLabel_{family}";

        var durationLabel = UiFactory.Label(
            string.Empty,
            foreColor: SystemColors.GrayText,
            accessibleName: $"{family} duration");
        durationLabel.Name = $"durationLabel_{family}";

        metaRow.Controls.Add(updatedAtLabel);
        metaRow.Controls.Add(durationLabel);

        leftStack.Controls.Add(headerRow);
        leftStack.Controls.Add(resultLabel);
        leftStack.Controls.Add(metaRow);

        var buttonRow = new RowPanel
        {
            BackColor = SystemColors.Window,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        buttonRow.SuspendLayout();

        var offButton = CreateDeviceActionButton(family, ConfigActionVerb.Off, "Off", ref tabIndex, Padding.Empty);
        var onButton = CreateDeviceActionButton(family, ConfigActionVerb.On, "On", ref tabIndex, Padding.Empty);
        var toggleButton = CreateDeviceActionButton(family, ConfigActionVerb.Toggle, "Toggle", ref tabIndex, Padding.Empty);

        buttonRow.Controls.Add(offButton);
        buttonRow.Controls.Add(onButton);
        buttonRow.Controls.Add(toggleButton);

        cardPanel.Controls.Add(leftStack);
        cardPanel.Controls.Add(buttonRow);
        cardPanel.SetFillWeight(leftStack, 1f);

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
            ResumeLayout(performLayout: false);
            if (Parent is not null)
            {
                UiFactory.PerformLayoutRecursive(this);
            }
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
