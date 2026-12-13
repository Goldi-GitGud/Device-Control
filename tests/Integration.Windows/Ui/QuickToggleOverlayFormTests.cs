using System.Drawing;
using System.Windows.Forms;
using DeviceControl.App.Windows.Ui;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui;

public sealed class QuickToggleOverlayFormTests
{
    [Fact]
    public void Overlay_ReflectsStatusUpdatesAndInvokesActionCallbacks()
    {
        StaTestRunner.Run(() =>
        {
            var tracker = new ActionStatusTracker();
            var actionsInvoked = new List<string>();
            var restoreCount = 0;
            var curtainActive = false;

            using var form = new QuickToggleOverlayForm(
                tracker,
                actionId =>
                {
                    actionsInvoked.Add(actionId);
                    return Task.FromResult(new ActionResult
                    {
                        ActionId = actionId,
                        DeviceKey = actionId,
                        Layer = ActionLayer.UserSession,
                        Status = ActionStatus.Ok,
                        Mechanism = "test",
                        Duration = TimeSpan.Zero,
                    });
                },
                () =>
                {
                    restoreCount++;
                    return Task.CompletedTask;
                },
                () => curtainActive,
                UiTheme.Dark,
                new Point(120, 140));

            form.Show();
            Assert.Equal(new Point(120, 140), form.Location);
            Assert.True(form.TopMost);
            Assert.False(form.ShowInTaskbar);

            var micButton = FindButton(form, "quickBarMicButton");
            var camButton = FindButton(form, "quickBarCameraButton");
            var btButton = FindButton(form, "quickBarBluetoothButton");
            var curtainButton = FindButton(form, "quickBarCurtainButton");
            var restoreButton = FindButton(form, "quickBarRestoreButton");

            Assert.Equal("Mic", micButton.Text);
            Assert.Equal("Cam", camButton.Text);
            Assert.Equal("BT", btButton.Text);
            Assert.Equal("Curtain", curtainButton.Text);

            tracker.OnCompleted(Completed("mic.off", ActionStatus.Ok, "muted"));
            curtainActive = true;
            tracker.OnCompleted(Completed("screen.on", ActionStatus.Ok, "active"));

            Assert.Equal("Mic: Off", micButton.Text);
            Assert.Equal("Curtain: On", curtainButton.Text);

            micButton.PerformClick();
            camButton.PerformClick();
            btButton.PerformClick();
            curtainButton.PerformClick();
            restoreButton.PerformClick();
            Application.DoEvents();

            Assert.Equal(new[] { "mic.toggle", "camera.toggle", "bluetooth.toggle", "screen.toggle" }, actionsInvoked);
            Assert.Equal(1, restoreCount);

            form.ApplyTheme(UiTheme.Light);
            Assert.Equal("Mic: Off", micButton.Text);
        });
    }

    [Fact]
    public void Overlay_EscapeClosesCleanly()
    {
        StaTestRunner.Run(() =>
        {
            var tracker = new ActionStatusTracker();
            var form = new QuickToggleOverlayForm(
                tracker,
                _ => Task.FromResult(new ActionResult
                {
                    ActionId = "mic.toggle",
                    DeviceKey = "mic",
                    Layer = ActionLayer.UserSession,
                    Status = ActionStatus.Ok,
                    Mechanism = "test",
                    Duration = TimeSpan.Zero,
                }),
                () => Task.CompletedTask);

            var closed = false;
            form.FormClosed += (_, _) => closed = true;
            form.Show();
            form.Close();
            form.Dispose();

            Assert.True(closed);

            // Status notifications after disposal must not throw.
            tracker.OnCompleted(Completed("mic.off", ActionStatus.Ok, "muted"));
        });
    }

    private static Button FindButton(Control root, string name)
    {
        foreach (Control child in root.Controls)
        {
            if (child is Button b && string.Equals(b.Name, name, StringComparison.Ordinal))
            {
                return b;
            }

            if (child.Controls.Count > 0)
            {
                try
                {
                    return FindButton(child, name);
                }
                catch (InvalidOperationException)
                {
                }
            }
        }

        throw new InvalidOperationException($"Button '{name}' not found.");
    }

    private static ActionCompleted Completed(string actionId, ActionStatus status, string verifiedState) =>
        new()
        {
            Timestamp = DateTimeOffset.UtcNow,
            ActionId = actionId,
            DeviceKey = "test",
            Trigger = "test",
            Layer = ActionLayer.UserSession,
            Duration = TimeSpan.Zero,
            Result = new ActionResult
            {
                ActionId = actionId,
                DeviceKey = "test",
                Layer = ActionLayer.UserSession,
                Status = status,
                Mechanism = "test",
                VerifiedState = verifiedState,
                Duration = TimeSpan.Zero,
            },
        };
}
