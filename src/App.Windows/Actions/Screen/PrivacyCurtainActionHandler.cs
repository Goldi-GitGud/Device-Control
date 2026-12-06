using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;

namespace DeviceControl.App.Windows.Actions.Screen;

public sealed class PrivacyCurtainActionHandler : IActionHandler, IDisposable
{
    public const string MechanismName = "privacy-curtain";
    public const string OffActionId = ConfigActionCatalog.ScreenOff;
    public const string OnActionId = ConfigActionCatalog.ScreenOn;
    public const string ToggleActionId = ConfigActionCatalog.ScreenToggle;

    private readonly IPrivacyCurtainSurface surface;
    private readonly Action<string> diagnostics;
    private int disposed;

    public PrivacyCurtainActionHandler(
        IPrivacyCurtainSurface? surface = null,
        Action<string>? diagnostics = null)
    {
        this.surface = surface ?? new WindowsPrivacyCurtainSurface(diagnostics);
        this.diagnostics = diagnostics ?? (_ => { });
        this.surface.ActiveChanged += OnSurfaceActiveChanged;
        this.surface.ShareMirrorChanged += OnSurfaceShareMirrorChanged;
    }

    public string Mechanism => MechanismName;

    public bool IsActive => surface.IsActive;

    public bool IsShareMirrorOpen => surface.IsShareMirrorOpen;

    public string? ShareMirrorMonitorDeviceName => surface.ShareMirrorMonitorDeviceName;

    public event Action<bool>? ActiveChanged;

    public event Action<bool>? ShareMirrorChanged;

    public bool OpenShareMirror(string? monitorDeviceName = null) =>
        Volatile.Read(ref disposed) == 0 && surface.OpenShareMirror(monitorDeviceName);

    public void CloseShareMirror()
    {
        if (Volatile.Read(ref disposed) == 0)
        {
            surface.CloseShareMirror();
        }
    }

    public void SetShareMirrorMonitor(string? monitorDeviceName)
    {
        if (Volatile.Read(ref disposed) == 0)
        {
            surface.SetShareMirrorMonitor(monitorDeviceName);
        }
    }

    public ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (Volatile.Read(ref disposed) != 0)
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                message: "Privacy curtain handler is disposed."));
        }

        return context.ActionId switch
        {
            OffActionId => ValueTask.FromResult(TurnOff()),
            OnActionId => ValueTask.FromResult(TurnOn()),
            ToggleActionId => ValueTask.FromResult(surface.IsActive ? TurnOn() : TurnOff()),
            _ => ValueTask.FromResult(ActionHandlerResult.Failed(
                message: $"Unsupported screen action '{context.ActionId}'.")),
        };
    }

    public void DismissQuietly()
    {
        if (Volatile.Read(ref disposed) != 0 || !surface.IsActive)
        {
            return;
        }

        try
        {
            surface.HideCurtain();
        }
        catch (Exception exception)
        {
            diagnostics("privacy curtain dismiss failed: " + exception.Message);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        surface.ActiveChanged -= OnSurfaceActiveChanged;
        surface.ShareMirrorChanged -= OnSurfaceShareMirrorChanged;
        surface.Dispose();
    }

    private ActionHandlerResult TurnOff()
    {
        int coveredMonitors;
        try
        {
            coveredMonitors = surface.ShowCurtain();
        }
        catch (Exception exception)
        {
            diagnostics("privacy curtain show failed: " + exception.Message);
            return ActionHandlerResult.Failed(
                message: "Privacy curtain could not cover the display: " + exception.Message);
        }

        if (!surface.IsActive || coveredMonitors <= 0)
        {
            return ActionHandlerResult.Failed(
                message: "Privacy curtain could not cover any active display.",
                verifiedState: "unknown");
        }

        var displayWord = coveredMonitors == 1 ? "display" : "displays";
        var imageWarning = surface.LastImageWarning;
        if (!string.IsNullOrWhiteSpace(imageWarning))
        {
            return ActionHandlerResult.Ok(
                verifiedState: "off",
                message: $"Privacy curtain covering {coveredMonitors} {displayWord} (black fallback \u2014 custom image failed to load: {imageWarning})",
                detail: imageWarning);
        }

        return ActionHandlerResult.Ok(
            verifiedState: "off",
            message: $"Privacy curtain covering {coveredMonitors} {displayWord}");
    }

    private ActionHandlerResult TurnOn()
    {
        try
        {
            surface.HideCurtain();
        }
        catch (Exception exception)
        {
            diagnostics("privacy curtain hide failed: " + exception.Message);
            return ActionHandlerResult.Failed(
                message: "Privacy curtain could not be dismissed: " + exception.Message);
        }

        if (surface.IsActive)
        {
            return ActionHandlerResult.Failed(
                message: "Privacy curtain remained active after hide request.",
                verifiedState: "off");
        }

        return ActionHandlerResult.Ok(
            verifiedState: "on",
            message: "Privacy curtain dismissed");
    }

    private void OnSurfaceActiveChanged(bool active) => ActiveChanged?.Invoke(active);

    private void OnSurfaceShareMirrorChanged(bool isOpen) => ShareMirrorChanged?.Invoke(isOpen);
}
