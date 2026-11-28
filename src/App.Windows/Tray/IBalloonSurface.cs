namespace DeviceControl.App.Windows.Tray;

/// <summary>
/// The surface a notification is shown on. <see cref="NotifyIconBalloonSurface"/> is the
/// production implementation; tests substitute a recording surface so the notifier's
/// decisions can be observed without a message loop or a real tray icon.
/// </summary>
public interface IBalloonSurface
{
    /// <summary>True when the surface can actually show a balloon right now.</summary>
    bool IsVisible { get; }

    /// <summary>Shows one balloon. Implementations may throw when the icon is gone.</summary>
    void Show(string title, string message);
}

/// <summary>Adapts a <see cref="System.Windows.Forms.NotifyIcon"/> to <see cref="IBalloonSurface"/>.</summary>
public sealed class NotifyIconBalloonSurface : IBalloonSurface
{
    private readonly System.Windows.Forms.NotifyIcon icon;

    /// <summary>Wraps the tray icon.</summary>
    public NotifyIconBalloonSurface(System.Windows.Forms.NotifyIcon icon)
    {
        ArgumentNullException.ThrowIfNull(icon);
        this.icon = icon;
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
    public void Show(string title, string message) =>
        icon.ShowBalloonTip(
            TrayNotifier.BalloonTimeoutMilliseconds,
            title,
            message,
            System.Windows.Forms.ToolTipIcon.Info);
}
