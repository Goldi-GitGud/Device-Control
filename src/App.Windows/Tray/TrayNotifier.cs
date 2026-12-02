using System.ComponentModel;
using System.Windows.Forms;

namespace DeviceControl.App.Windows.Tray;

public sealed class TrayNotifier : INotificationSink
{
    public const int BalloonTimeoutMilliseconds = 5000;

    public const int MaxMessageLength = 255;

    public const int MaxTitleLength = 63;

    public const int MaxQueuedNotifications = 16;

    private readonly object gate = new();
    private readonly Action<string> fallback;
    private readonly Action<string> diagnostics;
    private readonly Queue<(string Title, string Message)> pending = new();
    private IBalloonSurface? surface;
    private ISynchronizeInvoke? uiDispatcher;
    private bool detached;

    public TrayNotifier(
        NotifyIcon? icon = null,
        ISynchronizeInvoke? uiDispatcher = null,
        Action<string>? fallback = null,
        IBalloonSurface? surface = null,
        Action<string>? diagnostics = null)
    {
        this.uiDispatcher = uiDispatcher;
        this.fallback = fallback ?? TrayDiagnostics.Write;
        this.diagnostics = diagnostics ?? TrayDiagnostics.Write;
        this.surface = surface ?? (icon is null ? null : new NotifyIconBalloonSurface(icon));
    }

    public bool IsIconVisible
    {
        get
        {
            lock (gate)
            {
                return surface is { IsVisible: true };
            }
        }
    }

    public void Attach(NotifyIcon notifyIcon, ISynchronizeInvoke? uiSynchronizer = null)
    {
        ArgumentNullException.ThrowIfNull(notifyIcon);
        Attach((IBalloonSurface)new NotifyIconBalloonSurface(notifyIcon), uiSynchronizer);
    }

    public void Attach(IBalloonSurface balloonSurface, ISynchronizeInvoke? uiSynchronizer = null)
    {
        ArgumentNullException.ThrowIfNull(balloonSurface);

        (string Title, string Message)[] queued;
        lock (gate)
        {
            surface = balloonSurface;
            uiDispatcher = uiSynchronizer;
            detached = false;
            queued = pending.ToArray();
            pending.Clear();
        }

        WriteDiagnostic("tray icon attached; flushing " + queued.Length + " queued notification(s)");

        foreach (var (title, message) in queued)
        {
            ShowOnCurrentThread(title, message);
        }

        WriteDiagnostic("queued notifications flushed: " + queued.Length);
    }

    public void Detach()
    {
        int dropped;
        lock (gate)
        {
            surface = null;
            uiDispatcher = null;
            detached = true;
            dropped = pending.Count;
            pending.Clear();
        }

        if (dropped > 0)
        {
            WriteDiagnostic("queued notifications dropped at detach: " + dropped);
        }
    }

    public void Show(string title, string message)
    {
        ArgumentNullException.ThrowIfNull(title);
        message ??= string.Empty;

        ISynchronizeInvoke? dispatcher;
        lock (gate)
        {
            dispatcher = uiDispatcher;
        }

        if (dispatcher is not null && TryMarshal(dispatcher, title, message))
        {
            return;
        }

        ShowOnCurrentThread(title, message);
    }

    private bool TryMarshal(ISynchronizeInvoke dispatcher, string title, string message)
    {
        try
        {
            if (!dispatcher.InvokeRequired)
            {
                return false;
            }

            dispatcher.BeginInvoke(
                (Action)(() => ShowOnCurrentThread(title, message)),
                Array.Empty<object?>());
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    private void ShowOnCurrentThread(string title, string message)
    {
        IBalloonSurface? target;
        bool isDetached;
        lock (gate)
        {
            target = surface;
            isDetached = detached;
        }

        if (target is null)
        {
            if (isDetached)
            {
                Fallback("tray notifier detached", title, message);
                return;
            }

            Queue(title, message);
            return;
        }

        if (!target.IsVisible)
        {
            Fallback("tray icon not visible", title, message);
            return;
        }

        try
        {
            target.Show(Truncate(title, MaxTitleLength), Truncate(message, MaxMessageLength));
            WriteDiagnostic("balloon issued: " + title + " / " + message);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException or ArgumentException)
        {
            Fallback("balloon failed (" + exception.GetType().Name + ")", title, message);
        }
    }

    private void Queue(string title, string message)
    {
        var dropped = false;
        lock (gate)
        {
            if (pending.Count >= MaxQueuedNotifications)
            {
                pending.Dequeue();
                dropped = true;
            }

            pending.Enqueue((title, message));
        }

        if (dropped)
        {
            WriteDiagnostic("oldest queued notification dropped to make room");
        }

        WriteDiagnostic("notification queued (no tray icon yet): " + title + " / " + message);
    }

    private void Fallback(string reason, string title, string message)
    {
        try
        {
            fallback($"{reason}: {title}: {message}");
        }
        catch (Exception)
        {
            // A broken fallback must not propagate to the caller.
        }
    }

    private void WriteDiagnostic(string message)
    {
        try
        {
            diagnostics(message);
        }
        catch (Exception)
        {
            // Diagnostics must never break notification.
        }
    }

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";
}
