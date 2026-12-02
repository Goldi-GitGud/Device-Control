namespace DeviceControl.App.Windows.Tray;

public interface INotificationSink
{
    void Show(string title, string message);
}
