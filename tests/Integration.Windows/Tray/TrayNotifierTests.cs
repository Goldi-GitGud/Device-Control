using DeviceControl.App.Windows.Tray;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

/// <summary>
/// F8: notification decisions must leave a diagnostics trail, because Windows can suppress a
/// balloon (Focus Assist) without telling the caller.
/// </summary>
public sealed class TrayNotifierTests
{
    [Fact]
    public void AnIssuedBalloonIsRecordedInDiagnostics()
    {
        var surface = new FakeBalloonSurface();
        var diagnostics = new RecordingDiagnostics();
        var notifier = new TrayNotifier(surface: surface, diagnostics: diagnostics.Write);

        notifier.Show("Device Control", "Configuration reloaded. 1 hotkey(s) active.");

        var balloon = Assert.Single(surface.Balloons);
        Assert.Equal("Device Control", balloon.Title);
        Assert.Contains(
            "balloon issued: Device Control / Configuration reloaded. 1 hotkey(s) active.",
            diagnostics.AllText,
            StringComparison.Ordinal);
    }

    [Fact]
    public void NotificationBeforeTheIconExistsIsQueuedAndFlushedWhenAttached()
    {
        var diagnostics = new RecordingDiagnostics();
        var notifier = new TrayNotifier(diagnostics: diagnostics.Write);

        notifier.Show("Device Control", "Created a default config.");
        Assert.Contains(
            "notification queued (no tray icon yet): Device Control / Created a default config.",
            diagnostics.AllText,
            StringComparison.Ordinal);

        var surface = new FakeBalloonSurface();
        notifier.Attach(surface);

        var balloon = Assert.Single(surface.Balloons);
        Assert.Contains("default config", balloon.Message, StringComparison.Ordinal);
        Assert.Contains("queued notification(s)", diagnostics.AllText, StringComparison.Ordinal);
        Assert.Contains(
            "queued notifications flushed: 1",
            diagnostics.AllText,
            StringComparison.Ordinal);
    }

    [Fact]
    public void FlushToAnInvisibleSurfaceFallsBackInsteadOfDroppingTheMessage()
    {
        var diagnostics = new RecordingDiagnostics();
        var fallback = new RecordingDiagnostics();
        var notifier = new TrayNotifier(fallback: fallback.Write, diagnostics: diagnostics.Write);

        notifier.Show("Device Control", "queued while headless");
        notifier.Attach(new FakeBalloonSurface { IsVisible = false });

        Assert.Contains("tray icon not visible", fallback.AllText, StringComparison.Ordinal);
        Assert.Contains("queued while headless", fallback.AllText, StringComparison.Ordinal);
    }

    private sealed class FakeBalloonSurface : IBalloonSurface
    {
        public bool IsVisible { get; set; } = true;

        public List<(string Title, string Message)> Balloons { get; } = new();

        public void Show(string title, string message) => Balloons.Add((title, message));
    }
}
