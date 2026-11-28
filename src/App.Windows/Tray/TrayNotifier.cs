using System.ComponentModel;
using System.Windows.Forms;

namespace DeviceControl.App.Windows.Tray;

/// <summary>
/// Shows tray balloons and never throws.
/// <para>
/// When the icon is not attached yet the notification is queued and flushed as soon as the
/// icon is attached, so an early startup message is not lost. When the icon exists but cannot
/// be shown (headless session, Focus Assist, a disposed icon) the notification is written
/// through the fallback delegate instead. Calls arriving from dispatcher threads are
/// marshalled onto the UI thread when a synchronizer is available.
/// </para>
/// <para>
/// Every decision is recorded through <see cref="TrayDiagnostics"/>: queued, flushed, balloon
/// issued, and fallback. That is the only evidence available when Windows silently suppresses
/// a balloon (for example while Focus Assist is on); no extra UI is added.
/// </para>
/// </summary>
public sealed class TrayNotifier : INotificationSink
{
    /// <summary>How long a balloon stays up.</summary>
    public const int BalloonTimeoutMilliseconds = 5000;

    /// <summary>Upper bound for a balloon message, to stay inside platform limits.</summary>
    public const int MaxMessageLength = 255;

    /// <summary>Upper bound for a balloon title.</summary>
    public const int MaxTitleLength = 63;

    /// <summary>Upper bound for messages queued before the icon exists.</summary>
    public const int MaxQueuedNotifications = 16;

    private readonly object gate = new();
    private readonly Action<string> fallback;
    private readonly Action<string> diagnostics;
    private readonly Queue<(string Title, string Message)> pending = new();
    private IBalloonSurface? surface;
    private ISynchronizeInvoke? uiDispatcher;
    private bool detached;

    /// <summary>
    /// Creates a notifier. All parts are optional: with no icon, every call is queued until
    /// <see cref="Attach(NotifyIcon, ISynchronizeInvoke?)"/> runs. The fallback defaults to
    /// <see cref="TrayDiagnostics"/>, and so do the decision diagnostics.
    /// </summary>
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

    /// <summary>True when there is an attached, visible icon.</summary>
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

    /// <summary>Attaches the tray icon once it has been created and flushes queued messages.</summary>
    public void Attach(NotifyIcon notifyIcon, ISynchronizeInvoke? uiSynchronizer = null)
    {
        ArgumentNullException.ThrowIfNull(notifyIcon);
        Attach((IBalloonSurface)new NotifyIconBalloonSurface(notifyIcon), uiSynchronizer);
    }

    /// <summary>Attaches an already built balloon surface and flushes queued messages.</summary>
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

    /// <summary>
    /// Drops the icon reference so late notifications fall back, and discards anything still
    /// queued because there is no longer a surface that could show it.
    /// </summary>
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

    /// <inheritdoc />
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
