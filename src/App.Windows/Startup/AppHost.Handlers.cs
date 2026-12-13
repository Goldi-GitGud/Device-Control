using DeviceControl.App.Windows.Actions;
using DeviceControl.App.Windows.Actions.Audio;
using DeviceControl.App.Windows.Actions.Bluetooth;
using DeviceControl.App.Windows.Actions.Camera;
using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.App.Windows.Actions.Network;
using DeviceControl.App.Windows.Actions.Screen;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.App.Windows.Logging;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.App.Windows.Status;
using DeviceControl.App.Windows.Tray;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;
using DeviceControl.Core.Panic;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Startup;

public sealed partial class AppHost
{
    private HandlerRebuild RebuildHandlers(ConfigDocument document)
    {
        Action<ActionHandlerRegistry>[] explicitSnapshot;
        lock (gate)
        {
            explicitSnapshot = explicitRegistrations.ToArray();
        }

        var fresh = new ActionHandlerRegistry();
        fresh.Register(PanicActionHandler.ActionId, panicHandler);
        fresh.Register(ConfigActionCatalog.PanicRestore, panicRestoreHandler);
        foreach (var profile in document.GetProfiles())
        {
            if (!string.IsNullOrWhiteSpace(profile.Id))
            {
                fresh.Register(
                    profile.Id,
                    new ProfileActionHandler(profile, ExecutePanicMemberAsync, dispatcher.Options.PanicTimeout));
            }
        }

        if (portableMode)
        {
            var serviceRequired = new PortableServiceRequiredHandler();
            fresh.Register(CameraActionHandler.OffActionId, serviceRequired);
            fresh.Register(CameraActionHandler.OnActionId, serviceRequired);
            fresh.Register(CameraActionHandler.ToggleActionId, serviceRequired);

            fresh.Register(NetworkActionHandler.WifiOffActionId, serviceRequired);
            fresh.Register(NetworkActionHandler.WifiOnActionId, serviceRequired);
            fresh.Register(NetworkActionHandler.WifiToggleActionId, serviceRequired);

            fresh.Register(NetworkActionHandler.EthernetOffActionId, serviceRequired);
            fresh.Register(NetworkActionHandler.EthernetOnActionId, serviceRequired);
            fresh.Register(NetworkActionHandler.EthernetToggleActionId, serviceRequired);
        }

        var degraded = 0;

        foreach (var configure in explicitSnapshot)
        {
            try
            {
                configure(fresh);
            }
            catch (Exception exception)
            {
                // Explicit registrations are validated once already; a failure on replay
                // must not take the reload down, but it is never silent.
                degraded++;
                ReportHandlerFailure("explicit registration", exception);
            }
        }

        foreach (var provider in handlerProviders)
        {
            try
            {
                provider.RegisterHandlers(fresh, document);
            }
            catch (Exception exception)
            {
                // One broken provider must not remove the others or the fallback.
                degraded++;
                ReportHandlerFailure("handler provider " + provider.GetType().FullName, exception);
            }
        }

        fresh.TryResolve(PrivacyCurtainActionHandler.OffActionId, out var resolvedOff);
        TrackPrivacyCurtainHandler(resolvedOff as PrivacyCurtainActionHandler);

        return new HandlerRebuild(fresh, degraded);
    }

    private void TrackPrivacyCurtainHandler(PrivacyCurtainActionHandler? next)
    {
        var previous = Volatile.Read(ref screenHandler);
        if (ReferenceEquals(previous, next))
        {
            return;
        }

        if (previous is not null)
        {
            previous.ActiveChanged -= OnScreenHandlerActiveChanged;
            previous.ShareMirrorChanged -= OnScreenHandlerShareMirrorChanged;
        }

        Volatile.Write(ref screenHandler, next);
        if (next is not null)
        {
            next.ActiveChanged += OnScreenHandlerActiveChanged;
            next.ShareMirrorChanged += OnScreenHandlerShareMirrorChanged;
        }
    }

    private void DismissPrivacyCurtain()
    {
        var handler = Volatile.Read(ref screenHandler);
        handler?.DismissQuietly();
    }

    private void DismissAndDisposePrivacyCurtain()
    {
        var handler = Interlocked.Exchange(ref screenHandler, null);
        if (handler is null)
        {
            return;
        }

        try
        {
            handler.ActiveChanged -= OnScreenHandlerActiveChanged;
            handler.ShareMirrorChanged -= OnScreenHandlerShareMirrorChanged;
        }
        catch (Exception)
        {
        }

        try
        {
            handler.CloseShareMirror();
        }
        catch (Exception)
        {
        }

        try
        {
            handler.DismissQuietly();
        }
        catch (Exception)
        {
        }

        try
        {
            handler.Dispose();
        }
        catch (Exception)
        {
        }
    }

    private void DisposeAudioProviders()
    {
        foreach (var provider in handlerProviders.OfType<AudioActionHandlerProvider>())
        {
            try
            {
                provider.Dispose();
            }
            catch (Exception)
            {
            }
        }
    }

    private IpcActionExecutionOptions ResolveIpcExecutionOptions(string actionId)
    {
        var persistence = (Config?.Settings.EffectivePersistence() ?? ConfigPersistence.Default).ForActionId(actionId);
        return new IpcActionExecutionOptions(
            TargetDevice: ResolveTargetDevice(actionId),
            PersistOnCleanExit: persistence.StayOffOnCleanExit,
            PersistOnReboot: persistence.StayOffAfterCrashOrReboot);
    }

    private string? ResolveTargetDevice(string actionId)
    {
        var currentConfig = Config;
        if (currentConfig is null)
        {
            return null;
        }

        foreach (var action in currentConfig.Actions)
        {
            if (string.Equals(action.Id, actionId, StringComparison.Ordinal)
                && !ConfigActionCatalog.IsAutoDeviceTarget(action.Device))
            {
                return action.Device!.Trim();
            }
        }

        return currentConfig.Settings.EffectiveDeviceTargets().ForActionId(actionId);
    }

    private sealed class ThemeActionSoundReader
    {
        private readonly object gate = new();
        private DateTime lastWriteUtc;
        private bool? lastExists;
        private bool cachedEnabled = true;

        public bool IsEnabled()
        {
            var themePath = AppPaths.DefaultThemePath;
            bool exists;
            DateTime writeUtc;
            try
            {
                exists = File.Exists(themePath);
                writeUtc = exists ? File.GetLastWriteTimeUtc(themePath) : DateTime.MinValue;
            }
            catch (Exception ex) when (
                ex is IOException
                    or UnauthorizedAccessException
                    or NotSupportedException
                    or ArgumentException)
            {
                lock (gate)
                {
                    return cachedEnabled;
                }
            }

            lock (gate)
            {
                if (lastExists == exists && lastWriteUtc == writeUtc)
                {
                    return cachedEnabled;
                }
            }

            var resolved = exists
                ? UiThemeStore.LoadOrDefault(themePath).Theme.ActionFeedbackSound
                : true;

            lock (gate)
            {
                lastExists = exists;
                lastWriteUtc = writeUtc;
                cachedEnabled = resolved;
                return cachedEnabled;
            }
        }
    }

    private sealed class PanicRestoreActionHandler : IActionHandler
    {
        private readonly Func<CancellationToken, ValueTask<RecoveryRestoreOutcome>> restoreAll;

        public PanicRestoreActionHandler(Func<CancellationToken, ValueTask<RecoveryRestoreOutcome>> restoreAll)
        {
            this.restoreAll = restoreAll;
        }

        public string Mechanism => "recovery-restore";

        public async ValueTask<ActionHandlerResult> ExecuteAsync(
            ActionContext context,
            CancellationToken cancellationToken)
        {
            var outcome = await restoreAll(cancellationToken).ConfigureAwait(false);
            if (outcome.CompletedFully)
            {
                return ActionHandlerResult.Ok($"restored {outcome.Restored}", outcome.Describe());
            }

            if (outcome.Answered && outcome.Restored > 0)
            {
                var items = new List<ActionItemResult>
                {
                    new()
                    {
                        ItemId = "restored",
                        Status = ActionStatus.Ok,
                        VerifiedState = $"{outcome.Restored} restored",
                    },
                };

                if (outcome.Failed > 0 || outcome.Skipped > 0 || outcome.Remaining > 0 || outcome.Message is not null)
                {
                    items.Add(new ActionItemResult
                    {
                        ItemId = "remaining",
                        Status = ActionStatus.Failed,
                        Message = outcome.Describe(),
                    });
                }

                return ActionHandlerResult.Partial(
                    $"restored {outcome.Restored}, remaining {outcome.Remaining}",
                    items,
                    outcome.Describe());
            }

            return ActionHandlerResult.Failed(outcome.Describe());
        }
    }
}
