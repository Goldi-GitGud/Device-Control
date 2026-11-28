namespace DeviceControl.App.Windows.Tray;

/// <summary>
/// Anything that can tell the user something. The tray implementation shows a balloon;
/// tests record the calls.
/// </summary>
public interface INotificationSink
{
    /// <summary>Shows a notification. Implementations must not throw.</summary>
    void Show(string title, string message);
}
