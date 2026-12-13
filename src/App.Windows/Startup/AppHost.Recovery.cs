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
using DeviceControl.Core.Recovery;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Startup;

public sealed partial class AppHost
{
    public IReadOnlyList<TimedRestoreEntry> GetActiveTimedRestores() => timedRestores.GetActive();

    public void CancelAllTimedRestores() => timedRestores.CancelAll();

    public async Task<ActionResult> RunTimedCutAsync(
        string key,
        string cutActionId,
        string restoreActionId,
        string label,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(cutActionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(restoreActionId);
        ThrowIfDisposed();

        var result = await RunActionAsync(cutActionId, "timer", cancellationToken).ConfigureAwait(false);
        if (Volatile.Read(ref disposed) == 0
            && (result.Status == ActionStatus.Ok || result.Status == ActionStatus.Partial))
        {
            try
            {
                timedRestores.Schedule(key, restoreActionId, label, duration);
            }
            catch (ObjectDisposedException)
            {
                // Shutdown raced right after the cut finished.
            }
        }

        return result;
    }

    public async ValueTask<RecoveryRestoreOutcome> RestoreAllAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        timedRestores.CancelAll();
        DisarmMicGuard();
        DismissPrivacyCurtain();

        var reporter = Volatile.Read(ref recovery);
        if (reporter is null)
        {
            if (portableMode)
            {
                return await RestorePortableAsync(cancellationToken).ConfigureAwait(false);
            }

            return RecoveryRestoreOutcome.Unavailable(
                "Recovery is not enabled in this session.");
        }

        var outcome = await reporter.RestoreAllAsync(cancellationToken).ConfigureAwait(false);
        if (outcome.CompletedFully)
        {
            statusTracker.RecordRestoreCompleted(completedFully: true, message: outcome.Describe());
        }

        return outcome;
    }

    private void StartRecovery()
    {
        if (portableMode || !enableRecovery || log is null || Volatile.Read(ref recovery) is not null)
        {
            return;
        }

        IpcClient? client = null;
        AppRecoveryReporter? reporter = null;
        try
        {
            var options = recoveryOptions ?? AppRecoveryOptions.Default;
            var actionClientOptions = options.ClientOptions.WithPersistConnection(false);
            client = new IpcClient(options.ClientOptions, log.Logger);
            reporter = new AppRecoveryReporter(
                log.Logger,
                options,
                notify: (title, message) => notifications.Show(title, message),
                localUndo: mechanism => string.Equals(
                        mechanism,
                        AppRecoveryReporter.BluetoothMechanism,
                        StringComparison.Ordinal)
                    ? UndoBluetoothLocally()
                    : UndoMicrophoneLocally(),
                client: client,
                persistenceProvider: () => Config?.Settings.EffectivePersistence() ?? ConfigPersistence.Default);

            // Camera, network, and virtual camera actions run in session 0 through one shared
            // on-demand channel that opens a short-lived non-persistent client per request so
            // panic.all families run concurrently without holding idle pipe connections.
            var actionChannel = new IpcActionChannel(actionClientOptions, log.Logger, ResolveIpcExecutionOptions);
            var camera = new CameraActionHandler(actionChannel);
            var wifi = new NetworkActionHandler(actionChannel);
            var ethernet = new NetworkActionHandler(actionChannel);
            RegisterHandlers(registry =>
            {
                registry.Register(CameraActionHandler.OffActionId, camera);
                registry.Register(CameraActionHandler.OnActionId, camera);
                registry.Register(CameraActionHandler.ToggleActionId, camera);

                registry.Register(NetworkActionHandler.WifiOffActionId, wifi);
                registry.Register(NetworkActionHandler.WifiOnActionId, wifi);
                registry.Register(NetworkActionHandler.WifiToggleActionId, wifi);

                registry.Register(NetworkActionHandler.EthernetOffActionId, ethernet);
                registry.Register(NetworkActionHandler.EthernetOnActionId, ethernet);
                registry.Register(NetworkActionHandler.EthernetToggleActionId, ethernet);
            });

            reporter.PersistedFamiliesChanged += OnReporterPersistedFamiliesChanged;
            reporter.ServiceReconciled += OnRecoveryServiceReconciled;
            dispatcher.Completed += reporter.OnCompleted;
            Volatile.Write(ref recovery, reporter);
            reporter.Start();

            TrayDiagnostics.Write("camera handlers registered: device-disable via the service");
            TryLog(
                LogLevel.Information,
                "Camera handlers registered: device-disable via the service.",
                "handlers.camera");

            TrayDiagnostics.Write("network handlers registered: device-disable via the service");
            TryLog(
                LogLevel.Information,
                "Network handlers registered: device-disable via the service.",
                "handlers.network");
        }
        catch (Exception exception)
        {
            if (Volatile.Read(ref recovery) is null)
            {
                if (reporter is not null)
                {
                    try
                    {
                        reporter.PersistedFamiliesChanged -= OnReporterPersistedFamiliesChanged;
                        reporter.ServiceReconciled -= OnRecoveryServiceReconciled;
                        dispatcher.Completed -= reporter.OnCompleted;
                    }
                    catch (Exception)
                    {
                        // Cleanup must not mask the startup failure.
                    }

                    DisposeClientQuietly(reporter);
                }
                else
                {
                    DisposeClientQuietly(client);
                }
            }

            WriteDiagnostic("recovery did not start: " + exception.GetType().Name + ": " + exception.Message);
            TryLog(LogLevel.Error, "Recovery did not start: " + exception.Message, "recovery");
        }
    }

    private void StopRecovery()
    {
        var reporter = Interlocked.Exchange(ref recovery, null);
        if (reporter is null)
        {
            return;
        }

        try
        {
            reporter.PersistedFamiliesChanged -= OnReporterPersistedFamiliesChanged;
            reporter.ServiceReconciled -= OnRecoveryServiceReconciled;
            dispatcher.Completed -= reporter.OnCompleted;
        }
        catch (Exception)
        {
            // Unsubscribing must not block shutdown.
        }

        DisarmMicGuard();

        try
        {
            using var budget = new CancellationTokenSource(RecoveryShutdownTimeout);
            reporter.RestoreAndStopAsync(budget.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            WriteDiagnostic(
                "recovery clean exit failed: " + exception.GetType().Name + ": " + exception.Message);

            // An unexpected failure must not leave a mechanism changed: the reporter may not
            // have reached its own last-resort undo.
            if (reporter.HasLocalChange(AppRecoveryReporter.MicMechanism))
            {
                UndoMicrophoneLocally();
            }

            if (reporter.HasLocalChange(AppRecoveryReporter.BluetoothMechanism))
            {
                UndoBluetoothLocally();
            }
        }

        // A pipe that cannot close must not block exit.
        DisposeClientQuietly(reporter);

        TraceShutdown("recovery-stopped");
    }

    private static void DisposeClientQuietly(IAsyncDisposable? disposable)
    {
        if (disposable is null)
        {
            return;
        }

        try
        {
            disposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // Best-effort cleanup on partial startup failure.
        }
    }

    private void DisarmMicGuard()
    {
        IActionHandler? handler;
        lock (registryGate)
        {
            registry.TryResolve(MicActionHandler.OffActionId, out handler);
        }

        if (handler is MicActionHandler mic)
        {
            mic.DisarmGuard();
        }
    }

    private bool UndoMicrophoneLocally() => UndoLocally(MicActionHandler.OnActionId);

    private bool UndoBluetoothLocally() => UndoLocally(BluetoothActionHandler.OnActionId);

    private bool UndoLocally(string actionId)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return UndoLocallyCoreAsync(
                actionId,
                "recovery",
                catchCancellation: true,
                budget.Token)
            .AsTask()
            .GetAwaiter()
            .GetResult();
    }

    private async ValueTask<bool> UndoLocallyCoreAsync(
        string actionId,
        string trigger,
        bool catchCancellation,
        CancellationToken cancellationToken)
    {
        IActionHandler? handler;
        lock (registryGate)
        {
            registry.TryResolve(actionId, out handler);
        }

        if (handler is null)
        {
            WriteDiagnostic("recovery local undo: no handler for " + actionId);
            return false;
        }

        try
        {
            var result = await handler.ExecuteAsync(
                new ActionContext
                {
                    ActionId = actionId,
                    DeviceKey = DeviceKeyFor(actionId),
                    Layer = LayerFor(actionId),
                    Trigger = trigger,
                },
                cancellationToken).ConfigureAwait(false);

            if (result.Status is ActionStatus.Ok or ActionStatus.Partial)
            {
                TryLog(
                    LogLevel.Information,
                    "Recovery local undo " + actionId + ": " + (result.Message ?? "done"),
                    "recovery.local_undo");
                return true;
            }

            TryLog(
                LogLevel.Error,
                "Recovery local undo " + actionId + " failed: "
                    + (result.Message ?? "no detail"),
                "recovery.local_undo_failed");
            return false;
        }
        catch (OperationCanceledException) when (!catchCancellation)
        {
            throw;
        }
        catch (Exception exception)
        {
            TryLog(
                LogLevel.Error,
                "Recovery local undo " + actionId + " threw: " + exception.GetType().Name + ": "
                    + exception.Message,
                "recovery.local_undo_failed");
            return false;
        }
    }

    private async ValueTask<RecoveryRestoreOutcome> RestorePortableAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var snapshot = statusTracker.GetSnapshot();
        var micNeedsRestore = Volatile.Read(ref portableMicNeedsRestore) == 1
            || snapshot.Families.TryGetValue(ConfigDeviceKind.Microphone, out var micStatus)
            && micStatus.State == VerifiedActionState.Off;
        var bluetoothNeedsRestore = Volatile.Read(ref portableBluetoothNeedsRestore) == 1
            || snapshot.Families.TryGetValue(ConfigDeviceKind.Bluetooth, out var bluetoothStatus)
            && bluetoothStatus.State == VerifiedActionState.Off;

        var restored = 0;
        var failed = 0;
        var remaining = 0;

        if (micNeedsRestore)
        {
            if (await UndoLocallyCoreAsync(
                    MicActionHandler.OnActionId,
                    "restore",
                    catchCancellation: false,
                    cancellationToken).ConfigureAwait(false))
            {
                Interlocked.Exchange(ref portableMicNeedsRestore, 0);
                restored++;
            }
            else
            {
                failed++;
                remaining++;
            }
        }

        if (bluetoothNeedsRestore)
        {
            if (await UndoLocallyCoreAsync(
                    BluetoothActionHandler.OnActionId,
                    "restore",
                    catchCancellation: false,
                    cancellationToken).ConfigureAwait(false))
            {
                Interlocked.Exchange(ref portableBluetoothNeedsRestore, 0);
                restored++;
            }
            else
            {
                failed++;
                remaining++;
            }
        }

        var outcome = RecoveryRestoreOutcome.FromCounts(restored, skipped: 0, failed, remaining, refusal: null);
        if (outcome.CompletedFully)
        {
            statusTracker.RecordRestoreCompleted(completedFully: true, message: outcome.Describe());
        }

        return outcome;
    }

    private void RestorePortableSessionOnShutdown()
    {
        var persistence = Config?.Settings.EffectivePersistence() ?? ConfigPersistence.Default;
        var snapshot = statusTracker.GetSnapshot();
        var micNeedsRestore = Volatile.Read(ref portableMicNeedsRestore) == 1
            || snapshot.Families.TryGetValue(ConfigDeviceKind.Microphone, out var micStatus)
            && micStatus.State == VerifiedActionState.Off;
        var bluetoothNeedsRestore = Volatile.Read(ref portableBluetoothNeedsRestore) == 1
            || snapshot.Families.TryGetValue(ConfigDeviceKind.Bluetooth, out var bluetoothStatus)
            && bluetoothStatus.State == VerifiedActionState.Off;

        if (micNeedsRestore
            && !(persistence.Mic?.StayOffOnCleanExit ?? false)
            && UndoMicrophoneLocally())
        {
            Interlocked.Exchange(ref portableMicNeedsRestore, 0);
        }

        if (bluetoothNeedsRestore
            && !(persistence.Bluetooth?.StayOffOnCleanExit ?? false)
            && UndoBluetoothLocally())
        {
            Interlocked.Exchange(ref portableBluetoothNeedsRestore, 0);
        }
    }

    private void TrackPortableLocalAction(ActionCompleted completed)
    {
        if (!portableMode || completed.Result.Failure == ActionFailureKind.SuppressedByRepeatGuard)
        {
            return;
        }

        if (!ConfigActionCatalog.TryParseDeviceAction(completed.ActionId, out var family, out var verb))
        {
            return;
        }

        if (family is not (ConfigDeviceKind.Microphone or ConfigDeviceKind.Bluetooth))
        {
            return;
        }

        if (completed.Result.Status is not (ActionStatus.Ok or ActionStatus.Partial))
        {
            return;
        }

        var nextState = ResolvePortableChangeFlag(family, completed.Result, verb);
        if (nextState is null)
        {
            return;
        }

        var value = nextState.Value ? 1 : 0;
        if (family == ConfigDeviceKind.Microphone)
        {
            Interlocked.Exchange(ref portableMicNeedsRestore, value);
        }
        else
        {
            Interlocked.Exchange(ref portableBluetoothNeedsRestore, value);
        }
    }

    private bool? ResolvePortableChangeFlag(ConfigDeviceKind family, ActionResult result, ConfigActionVerb verb)
    {
        var derived = statusTracker.GetFamily(family).State;
        if (derived == VerifiedActionState.Off)
        {
            return true;
        }

        if (derived == VerifiedActionState.On)
        {
            return false;
        }

        return verb switch
        {
            ConfigActionVerb.Off => true,
            ConfigActionVerb.On when result.Status == ActionStatus.Ok => false,
            _ => null,
        };
    }

    private void OnReporterPersistedFamiliesChanged(IReadOnlyList<string> _) =>
        PersistedStateChanged?.Invoke();

    private void OnRecoveryServiceReconciled(IReadOnlyList<string> clearedMechanisms)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        // Stop the mic guard before undoing locally so a re-mute that fired in the window
        // between a service-side restore and the next heartbeat cannot immediately re-arm.
        DisarmMicGuard();

        if (clearedMechanisms.Contains(AppRecoveryReporter.MicMechanism, StringComparer.Ordinal))
        {
            UndoMicrophoneLocally();
        }

        statusTracker.RecordRestoreCompleted(completedFully: true, message: "Restored by the service.");
    }

    private void DisposeTimedRestores()
    {
        try
        {
            timedRestores.Expired -= OnTimedRestoreExpired;
            timedRestores.Changed -= OnTimedRestoresChanged;
            timedRestores.Dispose();
        }
        catch (Exception)
        {
            // Timed restore teardown must not block shutdown.
        }
    }

    private void DisposeAutoProfileWatcher()
    {
        try
        {
            autoProfileWatcher.Dispose();
        }
        catch (Exception)
        {
            // Watcher teardown must not block shutdown.
        }
    }

    private void OnTimedRestoresChanged() => TimedRestoresChanged?.Invoke();

    private void OnTimedRestoreExpired(TimedRestoreEntry entry)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        try
        {
            diagnostics($"timed auto-restore triggered: {entry.Label} -> {entry.RestoreActionId}");
            _ = RunActionAsync(entry.RestoreActionId, "timer", CancellationToken.None)
                .ContinueWith(
                    task =>
                    {
                        if (task.Exception is not null)
                        {
                            WriteDiagnostic("timed auto-restore failed: " + task.Exception.GetBaseException().Message);
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void TrackTimedRestoreCancellation(ActionCompleted completed)
    {
        var result = completed.Result;
        if (result.Status is not (ActionStatus.Ok or ActionStatus.Partial))
        {
            return;
        }

        if (string.Equals(result.ActionId, ConfigActionCatalog.PanicRestore, StringComparison.Ordinal))
        {
            timedRestores.CancelAll();
            return;
        }

        var keyToCancel = result.ActionId switch
        {
            "mic.on" => "mic",
            "camera.on" => "camera",
            "bluetooth.on" => "bluetooth",
            "wifi.on" => "wifi",
            "ethernet.on" => "ethernet",
            "screen.off" => "screen",
            _ => null,
        };

        if (keyToCancel is not null)
        {
            timedRestores.Cancel(keyToCancel);
        }
    }
}
