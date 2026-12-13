using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui;

public sealed class QuickToggleOverlayForm : Form
{
    private readonly ActionStatusTracker statusTracker;
    private readonly Func<string, Task<ActionResult>> runActionAsync;
    private readonly Func<Task> restoreAllAsync;
    private readonly Func<bool>? isPrivacyCurtainActive;

    private readonly FlowLayoutPanel barPanel;
    private readonly Label dragGripLabel;
    private readonly Button micButton;
    private readonly Button cameraButton;
    private readonly Button bluetoothButton;
    private readonly Button curtainButton;
    private readonly Button restoreButton;
    private readonly Button closeButton;

    private bool dragging;
    private Point dragCursorOrigin;
    private Point dragFormOrigin;
    private int busy;
    private bool unsubscribed;

    public QuickToggleOverlayForm(
        ActionStatusTracker statusTracker,
        Func<string, Task<ActionResult>> runActionAsync,
        Func<Task> restoreAllAsync,
        Func<bool>? isPrivacyCurtainActive = null,
        UiTheme? theme = null,
        Point? initialLocation = null)
    {
        this.statusTracker = statusTracker ?? throw new ArgumentNullException(nameof(statusTracker));
        this.runActionAsync = runActionAsync ?? throw new ArgumentNullException(nameof(runActionAsync));
        this.restoreAllAsync = restoreAllAsync ?? throw new ArgumentNullException(nameof(restoreAllAsync));
        this.isPrivacyCurtainActive = isPrivacyCurtainActive;

        Text = "Device Control — Quick Bar";
        Name = "QuickToggleOverlayForm";
        AccessibleName = "Device Control Quick Bar";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(1);

        barPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(6, 4, 6, 4),
            Margin = new Padding(0),
        };

        dragGripLabel = new Label
        {
            Text = "::",
            AutoSize = true,
            AccessibleName = "Drag Quick Bar",
            Cursor = Cursors.SizeAll,
            Margin = new Padding(0, 5, 6, 5),
        };

        micButton = CreateActionButton("quickBarMicButton", "Toggle Mic", "Mic", "mic.toggle");
        cameraButton = CreateActionButton("quickBarCameraButton", "Toggle Camera", "Cam", "camera.toggle");
        bluetoothButton = CreateActionButton("quickBarBluetoothButton", "Toggle Bluetooth", "BT", "bluetooth.toggle");
        curtainButton = CreateActionButton("quickBarCurtainButton", "Toggle Privacy Curtain", "Curtain", "screen.toggle");

        restoreButton = new Button
        {
            Name = "quickBarRestoreButton",
            AccessibleName = "End Lockdown / Restore All",
            Text = "Restore",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(6, 2, 6, 2),
            Margin = new Padding(4, 0, 2, 0),
        };
        restoreButton.Click += OnRestoreClicked;

        closeButton = new Button
        {
            Name = "quickBarCloseButton",
            AccessibleName = "Close Quick Bar",
            Text = "×",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(5, 2, 5, 2),
            Margin = new Padding(2, 0, 0, 0),
        };
        closeButton.Click += OnCloseButtonClicked;

        barPanel.Controls.AddRange(new Control[]
        {
            dragGripLabel,
            micButton,
            cameraButton,
            bluetoothButton,
            curtainButton,
            restoreButton,
            closeButton,
        });

        Controls.Add(barPanel);

        AttachDragHandlers(this);
        AttachDragHandlers(barPanel);
        AttachDragHandlers(dragGripLabel);

        KeyDown += OnOverlayKeyDown;
        Paint += OnOverlayPaint;

        Location = initialLocation ?? ResolveDefaultLocation();

        if (theme is not null)
        {
            UiThemeApplier.Apply(this, theme);
        }

        this.statusTracker.Changed += OnStatusTrackerChanged;
        RefreshStatus();
    }

    protected override bool ShowWithoutActivation => true;

    public void ApplyTheme(UiTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (IsDisposed || Disposing)
        {
            return;
        }

        UiThemeApplier.Apply(this, theme);
        RefreshStatus();
    }

    public void RefreshStatus()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        UpdateFamilyButton(micButton, "Mic", statusTracker.GetFamily(ConfigDeviceKind.Microphone).State == VerifiedActionState.Off, "Off");
        UpdateFamilyButton(cameraButton, "Cam", statusTracker.GetFamily(ConfigDeviceKind.Camera).State == VerifiedActionState.Off, "Off");
        UpdateFamilyButton(bluetoothButton, "BT", statusTracker.GetFamily(ConfigDeviceKind.Bluetooth).State == VerifiedActionState.Off, "Off");
        UpdateFamilyButton(curtainButton, "Curtain", isPrivacyCurtainActive?.Invoke() ?? false, "On");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Unsubscribe();
            KeyDown -= OnOverlayKeyDown;
            Paint -= OnOverlayPaint;
            DetachDragHandlers(this);
            DetachDragHandlers(barPanel);
            DetachDragHandlers(dragGripLabel);
            micButton.Click -= OnActionButtonClicked;
            cameraButton.Click -= OnActionButtonClicked;
            bluetoothButton.Click -= OnActionButtonClicked;
            curtainButton.Click -= OnActionButtonClicked;
            restoreButton.Click -= OnRestoreClicked;
            closeButton.Click -= OnCloseButtonClicked;
        }

        base.Dispose(disposing);
    }

    private Button CreateActionButton(string name, string accessibleName, string text, string actionId)
    {
        var button = new Button
        {
            Name = name,
            AccessibleName = accessibleName,
            Text = text,
            Tag = actionId,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(6, 2, 6, 2),
            Margin = new Padding(0, 0, 2, 0),
        };
        button.Click += OnActionButtonClicked;
        return button;
    }

    private static void UpdateFamilyButton(Button button, string title, bool activeCut, string cutSuffix)
    {
        var desiredText = activeCut ? $"{title}: {cutSuffix}" : title;
        if (!string.Equals(button.Text, desiredText, StringComparison.Ordinal))
        {
            button.Text = desiredText;
        }

        if (activeCut)
        {
            UiThemeApplier.UpdateSemanticColors(button, Color.FromArgb(175, 48, 48), Color.White);
        }
        else
        {
            UiThemeApplier.UpdateSemanticColors(button, SystemColors.Control, SystemColors.ControlText);
        }
    }

    private Point ResolveDefaultLocation()
    {
        var workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        var preferredSize = PreferredSize;
        var marginX = (int)Math.Round(18 * Math.Max(1F, DeviceDpi / 96F));
        var marginY = (int)Math.Round(18 * Math.Max(1F, DeviceDpi / 96F));
        var x = Math.Max(workArea.Left, workArea.Right - Math.Max(340, preferredSize.Width) - marginX);
        var y = Math.Max(workArea.Top, workArea.Bottom - Math.Max(40, preferredSize.Height) - marginY);
        return new Point(x, y);
    }

    private void OnStatusTrackerChanged(ActionStatusSnapshot _)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (IsHandleCreated && InvokeRequired)
        {
            try
            {
                BeginInvoke((MethodInvoker)RefreshStatus);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
            }

            return;
        }

        RefreshStatus();
    }

    private async void OnActionButtonClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { Tag: string actionId } || Interlocked.CompareExchange(ref busy, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await runActionAsync(actionId);
        }
        catch (Exception)
        {
        }
        finally
        {
            Interlocked.Exchange(ref busy, 0);
            if (!IsDisposed && !Disposing)
            {
                RefreshStatus();
            }
        }
    }

    private async void OnRestoreClicked(object? sender, EventArgs e)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await restoreAllAsync();
        }
        catch (Exception)
        {
        }
        finally
        {
            Interlocked.Exchange(ref busy, 0);
            if (!IsDisposed && !Disposing)
            {
                RefreshStatus();
            }
        }
    }

    private void OnCloseButtonClicked(object? sender, EventArgs e) => Close();

    private void OnOverlayKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnOverlayPaint(object? sender, PaintEventArgs e) =>
        ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Color.DimGray, ButtonBorderStyle.Solid);

    private void AttachDragHandlers(Control control)
    {
        control.MouseDown += OnDragMouseDown;
        control.MouseMove += OnDragMouseMove;
        control.MouseUp += OnDragMouseUp;
    }

    private void DetachDragHandlers(Control control)
    {
        control.MouseDown -= OnDragMouseDown;
        control.MouseMove -= OnDragMouseMove;
        control.MouseUp -= OnDragMouseUp;
    }

    private void OnDragMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        dragging = true;
        dragCursorOrigin = Cursor.Position;
        dragFormOrigin = Location;
    }

    private void OnDragMouseMove(object? sender, MouseEventArgs e)
    {
        if (!dragging)
        {
            return;
        }

        var cursor = Cursor.Position;
        Location = new Point(
            dragFormOrigin.X + (cursor.X - dragCursorOrigin.X),
            dragFormOrigin.Y + (cursor.Y - dragCursorOrigin.Y));
    }

    private void OnDragMouseUp(object? sender, MouseEventArgs e) => dragging = false;

    private void Unsubscribe()
    {
        if (unsubscribed)
        {
            return;
        }

        unsubscribed = true;
        statusTracker.Changed -= OnStatusTrackerChanged;
    }
}
