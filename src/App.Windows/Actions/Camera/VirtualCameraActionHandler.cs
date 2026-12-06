using System.Diagnostics;
using DeviceControl.App.Windows.Actions.Obs;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Camera;

public sealed class VirtualCameraActionHandler : IActionHandler, IDisposable
{
    public const string MechanismName = "virtual-camera-kill";

    public const string OffActionId = ConfigActionCatalog.VirtualCameraOff;

    public const string OnActionId = ConfigActionCatalog.VirtualCameraOn;

    public const string ToggleActionId = ConfigActionCatalog.VirtualCameraToggle;

    private const string ObsVirtualCamItemId = "obs-virtualcam";

    private readonly IPrivilegedActionChannel? serviceChannel;
    private readonly string obsSettingsPath;
    private readonly IObsSceneClient obsClient;
    private readonly Func<bool> isObsRunning;
    private readonly Action<string> diagnostics;
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool obsStoppedByUs;
    private int disposed;

    public VirtualCameraActionHandler(
        IPrivilegedActionChannel? serviceChannel,
        string? obsSettingsPath = null,
        IObsSceneClient? obsClient = null,
        Func<bool>? isObsRunning = null,
        Action<string>? diagnostics = null)
    {
        this.serviceChannel = serviceChannel;
        this.obsSettingsPath = string.IsNullOrWhiteSpace(obsSettingsPath)
            ? AppPaths.DefaultObsSettingsPath
            : obsSettingsPath;
        this.obsClient = obsClient ?? new ObsWebSocketClient();
        this.isObsRunning = isObsRunning ?? IsObsProcessRunning;
        this.diagnostics = diagnostics ?? (_ => { });
    }

    public string Mechanism => MechanismName;

    public bool HasStoppedObsVirtualCam => obsStoppedByUs;

    public async ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (!ConfigActionCatalog.TryParseVirtualCameraVerb(context.ActionId, out var verb))
        {
            return ActionHandlerResult.Failed(
                $"Unsupported virtual camera action '{context.ActionId}'.",
                "Only vcam.off, vcam.on, and vcam.toggle are handled.");
        }

        if (Volatile.Read(ref disposed) != 0)
        {
            return ActionHandlerResult.Failed("Virtual camera handler is disposed.");
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                return ActionHandlerResult.Failed("Virtual camera handler is disposed.");
            }

            return verb switch
            {
                ConfigActionVerb.Off => await ExecuteOffAsync(context.Trigger, context.TargetDevice, cancellationToken).ConfigureAwait(false),
                ConfigActionVerb.On => await ExecuteOnAsync(context.Trigger, context.TargetDevice, cancellationToken).ConfigureAwait(false),
                ConfigActionVerb.Toggle => await ExecuteToggleAsync(context.Trigger, context.TargetDevice, cancellationToken).ConfigureAwait(false),
                _ => ActionHandlerResult.Failed($"Unsupported virtual camera verb '{verb}'."),
            };
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask<bool> RestoreIfStoppedByUsAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref disposed) != 0 || !obsStoppedByUs)
        {
            return false;
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref disposed) != 0 || !obsStoppedByUs)
            {
                return false;
            }

            if (!SafeIsObsRunning())
            {
                obsStoppedByUs = false;
                return false;
            }

            if (!TryLoadObsCredentials(out var settings, out var password, out var error))
            {
                diagnostics($"OBS Virtual Camera restore skipped: {error}");
                return false;
            }

            var status = await obsClient.GetVirtualCamStatusAsync(settings!, password, cancellationToken).ConfigureAwait(false);
            if (!status.IsSuccess)
            {
                diagnostics($"OBS Virtual Camera restore status check failed: {status.ErrorMessage}");
                return false;
            }

            if (status.Value)
            {
                obsStoppedByUs = false;
                return true;
            }

            var start = await obsClient.StartVirtualCamAsync(settings!, password, cancellationToken).ConfigureAwait(false);
            if (start.IsSuccess)
            {
                obsStoppedByUs = false;
                return true;
            }

            diagnostics($"OBS Virtual Camera restore failed: {start.ErrorMessage}");
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            diagnostics($"OBS Virtual Camera restore threw {ex.GetType().Name}: {ex.Message}");
            return false;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        gate.Dispose();
    }

    private static (bool IsAuto, bool IncludeObs, bool IncludeServicePnp, string? PnpTarget) ResolveTargetRouting(
        string? rawTarget)
    {
        if (ConfigActionCatalog.IsAutoDeviceTarget(rawTarget))
        {
            return (true, true, true, null);
        }

        var trimmed = rawTarget!.Trim();
        var isObs = string.Equals(trimmed, ObsVirtualCamItemId, StringComparison.OrdinalIgnoreCase);
        return (false, isObs, !isObs, isObs ? null : trimmed);
    }

    private async Task<ActionHandlerResult> ExecuteOffAsync(
        string trigger,
        string? targetDevice,
        CancellationToken cancellationToken)
    {
        var items = new List<ActionItemResult>();
        var (_, includeObs, includePnp, pnpTarget) = ResolveTargetRouting(targetDevice);
        var obsRunning = includeObs && SafeIsObsRunning();
        var obsAttempted = false;
        var pnpDriverCount = 0;

        if (obsRunning)
        {
            obsAttempted = true;
            var obsItem = await SetObsVirtualCamStateAsync(wantActive: false, cancellationToken).ConfigureAwait(false);
            items.Add(obsItem);
        }

        if (includePnp && serviceChannel is not null)
        {
            var pnpResult = await serviceChannel.ExecuteAsync(
                OffActionId,
                trigger,
                new IpcActionExecutionOptions(TargetDevice: pnpTarget),
                cancellationToken).ConfigureAwait(false);
            pnpDriverCount = AppendPnpResultItems(pnpResult, items);
        }

        if (items.Count == 0)
        {
            if (includeObs && !includePnp)
            {
                return ActionHandlerResult.Failed(
                    "OBS Virtual Camera is not active.",
                    "Start OBS Studio with WebSocket enabled to control OBS Virtual Camera.");
            }

            return serviceChannel is null
                ? ActionHandlerResult.Failed(
                    "No active virtual cameras detected in portable mode.",
                    "Start OBS Studio with WebSocket enabled to control OBS Virtual Camera; PnP virtual camera drivers require the Device Control Windows service.")
                : ActionHandlerResult.Ok(
                    "off",
                    "No active virtual cameras detected.",
                    "OBS is not running and no PnP virtual camera drivers are installed.");
        }

        return BuildResult("off", items, obsAttempted, pnpDriverCount, obsRunning);
    }

    private async Task<ActionHandlerResult> ExecuteOnAsync(
        string trigger,
        string? targetDevice,
        CancellationToken cancellationToken)
    {
        var items = new List<ActionItemResult>();
        var (_, includeObs, includePnp, pnpTarget) = ResolveTargetRouting(targetDevice);
        var obsRunning = includeObs && SafeIsObsRunning();
        var obsAttempted = false;
        var pnpDriverCount = 0;

        if (obsRunning)
        {
            obsAttempted = true;
            var obsItem = await SetObsVirtualCamStateAsync(wantActive: true, cancellationToken).ConfigureAwait(false);
            items.Add(obsItem);
        }

        if (includePnp && serviceChannel is not null)
        {
            var pnpResult = await serviceChannel.ExecuteAsync(
                OnActionId,
                trigger,
                new IpcActionExecutionOptions(TargetDevice: pnpTarget),
                cancellationToken).ConfigureAwait(false);
            pnpDriverCount = AppendPnpResultItems(pnpResult, items);
        }

        if (items.Count == 0)
        {
            if (includeObs && !includePnp)
            {
                return ActionHandlerResult.Failed(
                    "OBS is not running.",
                    "Start OBS Studio with WebSocket enabled to start OBS Virtual Camera.");
            }

            return serviceChannel is null
                ? ActionHandlerResult.Failed(
                    "No virtual cameras detected to start in portable mode.",
                    "Start OBS Studio with WebSocket enabled, or install the Device Control Windows service for PnP virtual camera drivers.")
                : ActionHandlerResult.Failed(
                    "No virtual cameras detected to enable.",
                    "Start OBS Studio with WebSocket enabled or install a virtual camera driver.");
        }

        return BuildResult("on", items, obsAttempted, pnpDriverCount, obsRunning);
    }

    private async Task<ActionHandlerResult> ExecuteToggleAsync(
        string trigger,
        string? targetDevice,
        CancellationToken cancellationToken)
    {
        var items = new List<ActionItemResult>();
        var (_, includeObs, includePnp, pnpTarget) = ResolveTargetRouting(targetDevice);
        var obsRunning = includeObs && SafeIsObsRunning();
        var obsAttempted = false;
        var pnpDriverCount = 0;

        bool? obsActive = null;
        ActionItemResult? obsFailure = null;

        if (obsRunning)
        {
            obsAttempted = true;
            var check = await CheckObsVirtualCamStatusAsync(cancellationToken).ConfigureAwait(false);
            if (check.ErrorItem is not null)
            {
                obsFailure = check.ErrorItem;
            }
            else
            {
                obsActive = check.Active;
            }
        }

        if (obsActive == true)
        {
            items.Add(await SetObsVirtualCamStateAsync(wantActive: false, cancellationToken).ConfigureAwait(false));
            if (includePnp && serviceChannel is not null)
            {
                var pnpOff = await serviceChannel.ExecuteAsync(
                    OffActionId,
                    trigger,
                    new IpcActionExecutionOptions(TargetDevice: pnpTarget),
                    cancellationToken).ConfigureAwait(false);
                pnpDriverCount = AppendPnpResultItems(pnpOff, items);
            }

            return BuildResult("off", items, obsAttempted, pnpDriverCount, obsRunning);
        }

        var pnpTurnedOff = false;
        if (includePnp && serviceChannel is not null)
        {
            var pnpToggle = await serviceChannel.ExecuteAsync(
                ToggleActionId,
                trigger,
                new IpcActionExecutionOptions(TargetDevice: pnpTarget),
                cancellationToken).ConfigureAwait(false);
            pnpDriverCount = AppendPnpResultItems(pnpToggle, items);
            pnpTurnedOff = WasPnpDisabled(pnpToggle);
        }

        var targetState = pnpTurnedOff ? "off" : "on";
        if (obsFailure is not null)
        {
            items.Insert(0, obsFailure);
        }
        else if (obsRunning)
        {
            if (pnpTurnedOff)
            {
                items.Insert(0, new ActionItemResult
                {
                    ItemId = ObsVirtualCamItemId,
                    Status = ActionStatus.Ok,
                    PriorState = "off",
                    VerifiedState = "off",
                    Message = "OBS Virtual Camera already off",
                });
            }
            else
            {
                items.Insert(0, await SetObsVirtualCamStateAsync(wantActive: true, cancellationToken).ConfigureAwait(false));
            }
        }

        if (items.Count == 0)
        {
            return serviceChannel is null
                ? ActionHandlerResult.Failed(
                    "No virtual cameras detected to toggle in portable mode.",
                    "Start OBS Studio with WebSocket enabled, or install the Device Control Windows service for PnP virtual camera drivers.")
                : ActionHandlerResult.Failed(
                    "No virtual cameras detected to toggle.",
                    "Start OBS Studio with WebSocket enabled or install a virtual camera driver.");
        }

        return BuildResult(targetState, items, obsAttempted, pnpDriverCount, obsRunning);
    }

    private async Task<(bool Active, ActionItemResult? ErrorItem)> CheckObsVirtualCamStatusAsync(
        CancellationToken cancellationToken)
    {
        if (!TryLoadObsCredentials(out var settings, out var password, out var validationError))
        {
            return (false, new ActionItemResult
            {
                ItemId = ObsVirtualCamItemId,
                Status = ActionStatus.Failed,
                Message = validationError,
            });
        }

        var status = await obsClient.GetVirtualCamStatusAsync(settings!, password, cancellationToken).ConfigureAwait(false);
        if (!status.IsSuccess)
        {
            return (false, new ActionItemResult
            {
                ItemId = ObsVirtualCamItemId,
                Status = ActionStatus.Failed,
                Message = status.ErrorMessage,
                Detail = status.Detail,
            });
        }

        return (status.Value, null);
    }

    private async Task<ActionItemResult> SetObsVirtualCamStateAsync(
        bool wantActive,
        CancellationToken cancellationToken)
    {
        if (!TryLoadObsCredentials(out var settings, out var password, out var validationError))
        {
            return new ActionItemResult
            {
                ItemId = ObsVirtualCamItemId,
                Status = ActionStatus.Failed,
                Message = validationError,
            };
        }

        var status = await obsClient.GetVirtualCamStatusAsync(settings!, password, cancellationToken).ConfigureAwait(false);
        if (!status.IsSuccess)
        {
            return new ActionItemResult
            {
                ItemId = ObsVirtualCamItemId,
                Status = ActionStatus.Failed,
                Message = status.ErrorMessage,
                Detail = status.Detail,
            };
        }

        var currentActive = status.Value;
        var priorLabel = currentActive ? "on" : "off";
        var desiredLabel = wantActive ? "on" : "off";

        if (currentActive == wantActive)
        {
            if (wantActive)
            {
                obsStoppedByUs = false;
            }

            return new ActionItemResult
            {
                ItemId = ObsVirtualCamItemId,
                Status = ActionStatus.Ok,
                PriorState = priorLabel,
                VerifiedState = desiredLabel,
                Message = wantActive
                    ? "OBS Virtual Camera already active"
                    : "OBS Virtual Camera already off",
            };
        }

        var operation = wantActive
            ? await obsClient.StartVirtualCamAsync(settings!, password, cancellationToken).ConfigureAwait(false)
            : await obsClient.StopVirtualCamAsync(settings!, password, cancellationToken).ConfigureAwait(false);

        if (!operation.IsSuccess)
        {
            return new ActionItemResult
            {
                ItemId = ObsVirtualCamItemId,
                Status = ActionStatus.Failed,
                PriorState = priorLabel,
                Message = operation.ErrorMessage,
                Detail = operation.Detail,
            };
        }

        obsStoppedByUs = !wantActive;

        return new ActionItemResult
        {
            ItemId = ObsVirtualCamItemId,
            Status = ActionStatus.Ok,
            PriorState = priorLabel,
            VerifiedState = desiredLabel,
            Message = wantActive
                ? "OBS Virtual Camera started"
                : "OBS Virtual Camera stopped",
        };
    }

    private static int AppendPnpResultItems(ActionHandlerResult pnpResult, List<ActionItemResult> items)
    {
        if (pnpResult.Status == ActionStatus.Ok
            && string.Equals(pnpResult.VerifiedState, "none", StringComparison.OrdinalIgnoreCase)
            && pnpResult.Items.Count == 0)
        {
            return 0;
        }

        if (pnpResult.Items.Count > 0)
        {
            items.AddRange(pnpResult.Items);
            return pnpResult.Items.Count;
        }

        items.Add(new ActionItemResult
        {
            ItemId = "pnp-virtual-cameras",
            Status = pnpResult.Status == ActionStatus.Ok ? ActionStatus.Ok : ActionStatus.Failed,
            VerifiedState = pnpResult.VerifiedState,
            Message = pnpResult.Message,
            Detail = pnpResult.Detail,
        });
        return 1;
    }

    private static bool WasPnpDisabled(ActionHandlerResult pnpResult)
    {
        if (pnpResult.Items.Count == 0)
        {
            return string.Equals(pnpResult.VerifiedState, "disabled", StringComparison.OrdinalIgnoreCase);
        }

        foreach (var item in pnpResult.Items)
        {
            if (string.Equals(item.VerifiedState, "disabled", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static ActionHandlerResult BuildResult(
        string targetState,
        IReadOnlyList<ActionItemResult> items,
        bool obsAttempted,
        int pnpDriverCount,
        bool obsRunning)
    {
        var succeeded = items.Count(static i => i.Status == ActionStatus.Ok);
        var failed = items.Count - succeeded;

        var summary = $"{succeeded}/{items.Count} virtual camera target(s) {targetState}";
        var scopeNote = (obsAttempted, pnpDriverCount, obsRunning) switch
        {
            (true, > 0, _) => "OBS Virtual Camera + PnP virtual camera driver(s).",
            (true, 0, _) => "OBS Virtual Camera verified.",
            (false, > 0, false) => "PnP virtual camera driver(s) updated; OBS Studio is not running.",
            _ => "Virtual camera targets checked.",
        };

        if (failed == 0)
        {
            return new ActionHandlerResult
            {
                Status = ActionStatus.Ok,
                VerifiedState = targetState,
                Message = summary + ".",
                Detail = scopeNote,
                Items = items,
            };
        }

        var firstFailure = items.FirstOrDefault(static i => i.Status != ActionStatus.Ok);
        var failureDetail = firstFailure is null
            ? scopeNote
            : string.Join(" ", new[] { firstFailure.Message, firstFailure.Detail }.Where(static s => !string.IsNullOrWhiteSpace(s)));

        if (succeeded == 0)
        {
            return new ActionHandlerResult
            {
                Status = ActionStatus.Failed,
                Message = $"Virtual camera {targetState} failed ({failed} failed).",
                Detail = failureDetail,
                Items = items,
            };
        }

        return ActionHandlerResult.Partial(
            targetState,
            items,
            $"{summary}, {failed} failed ({failureDetail})");
    }

    private bool TryLoadObsCredentials(
        out ObsPrivacySettings? settings,
        out string? password,
        out string? error)
    {
        var load = ObsSettingsStore.LoadOrDefault(obsSettingsPath);
        if (!string.IsNullOrWhiteSpace(load.Warning))
        {
            diagnostics($"obs settings warning: {load.Warning}");
        }

        settings = load.Settings;
        if (!settings.TryValidate(out error))
        {
            password = null;
            return false;
        }

        if (!ObsSettingsStore.TryUnprotectPassword(settings.ProtectedPasswordBase64, out password, out error))
        {
            return false;
        }

        error = null;
        return true;
    }

    private bool SafeIsObsRunning()
    {
        try
        {
            return isObsRunning();
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsObsProcessRunning()
    {
        foreach (var name in new[] { "obs64", "obs32" })
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                if (processes.Length > 0)
                {
                    return true;
                }
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }

        return false;
    }
}
