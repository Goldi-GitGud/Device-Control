namespace DeviceControl.App.Windows.Tray;

public interface IBalloonSurface
{
    bool IsVisible { get; }

    void Show(string title, string message);
}

public sealed class NotifyIconBalloonSurface : IBalloonSurface
{
    private readonly System.Windows.Forms.NotifyIcon icon;

    public NotifyIconBalloonSurface(System.Windows.Forms.NotifyIcon icon)
    {
        ArgumentNullException.ThrowIfNull(icon);
        this.icon = icon;
    }

    public bool IsVisible
    {
        get
        {
            try
            {
                return icon.Visible;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    public void Show(string title, string message) =>
        icon.ShowBalloonTip(
            TrayNotifier.BalloonTimeoutMilliseconds,
            title,
            message,
            System.Windows.Forms.ToolTipIcon.Info);
}
