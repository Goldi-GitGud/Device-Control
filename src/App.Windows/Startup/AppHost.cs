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

public sealed class AppHost : IDisposable
{
    public const string HotkeyTrigger = "hotkey";

    public const string PanicTrigger = "panic";

    public const string UiTrigger = "ui";

    public static readonly TimeSpan ReloadWaitTimeout = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan RecoveryShutdownTimeout = TimeSpan.FromSeconds(35);

    public static readonly TimeSpan DispatcherShutdownDrainTimeout = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan PanicRestoreTimeout = TimeSpan.FromSeconds(35);

    public static readonly TimeSpan NetworkActionTimeout = TimeSpan.FromSeconds(26);

    private const int ErrorHotkeyAlreadyRegistered = 1409;

    private readonly string configPath;
    private readonly IHotkeyProvider hotkeys;
    private readonly ActionDispatcher dispatcher;
    private readonly INotificationSink notifications;
    private readonly AutostartRegistration? autostart;
    private readonly string? executablePath;
    private readonly IReadOnlyList<IActionHandlerProvider> handlerProviders;
    private readonly SingleInstanceGuard? instanceGuard;
    private readonly ActionNotificationPresenter presenter;
    private readonly ActionSoundFeedbackObserver soundFeedback;
    private readonly ActionStatusTracker statusTracker = new();
    private readonly PanicActionHandler panicHandler;
    private readonly IActionHandler panicRestoreHandler;
    private readonly Action<string> diagnostics;
    private readonly bool enableRecovery;
    private readonly bool portableMode;
    private readonly AppRecoveryOptions? recoveryOptions;
    private readonly string? logDirectory;
    private readonly UnavailableActionHandler unavailable = new();
    private int portableMicNeedsRestore;
    private int portableBluetoothNeedsRestore;
    private readonly List<Action<ActionHandlerRegistry>> explicitRegistrations = new();
    private readonly object gate = new();
    private readonly object registryGate = new();
    private readonly object reloadGate = new();

    private ActionHandlerRegistry registry = new();
    private PrivacyCurtainActionHandler? screenHandler;
    private VirtualCameraActionHandler? virtualCameraHandler;
    private AppLog? log;
    private IDisposable? logSubscription;
    private AppRecoveryReporter? recovery;
    private IPrivilegedActionChannel? virtualCameraChannel;
    private ConfigDocument? config;
    private IReadOnlyList<ConfigError> lastErrors = Array.Empty<ConfigError>();
    private int lastWarningCount;
    private int lastDegradedCount;
    private bool configValid;
    private bool started;
    private int disposed;

    public event Action<bool>? PrivacyCurtainChanged;

    public event Action<bool>? ShareMirrorChanged;

    public event Action? PersistedStateChanged;

    public AppHost(
        string configPath,
        IHotkeyProvider hotkeys,
        ActionDispatcher dispatcher,
        INotificationSink notifications,
        AutostartRegistration? autostart = null,
        string? executablePath = null,
        IReadOnlyList<IActionHandlerProvider>? handlerProviders = null,
        SingleInstanceGuard? instanceGuard = null,
        Action<string>? diagnostics = null,
        bool enableRecovery = false,
        bool portableMode = false,
        AppRecoveryOptions? recoveryOptions = null,
        string? logDirectory = null,
        IActionSoundPlayer? actionSoundPlayer = null,
        Func<bool>? isActionSoundEnabled = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        ArgumentNullException.ThrowIfNull(hotkeys);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(notifications);

        this.configPath = configPath;
        this.hotkeys = hotkeys;
        this.dispatcher = dispatcher;
        this.notifications = notifications;
        this.autostart = autostart;
        this.executablePath = executablePath;
        this.handlerProviders = handlerProviders ?? Array.Empty<IActionHandlerProvider>();
        this.instanceGuard = instanceGuard;
        this.diagnostics = diagnostics ?? TrayDiagnostics.Write;
        this.enableRecovery = enableRecovery;
        this.portableMode = portableMode;
        this.recoveryOptions = recoveryOptions;
        this.logDirectory = logDirectory;
        presenter = new ActionNotificationPresenter(notifications);
        var themeSoundReader = isActionSoundEnabled is null ? new ThemeActionSoundReader() : null;
        soundFeedback = new ActionSoundFeedbackObserver(
            actionSoundPlayer ?? NullActionSoundPlayer.Instance,
            isActionSoundEnabled ?? themeSoundReader!.IsEnabled);
        panicHandler = new PanicActionHandler(
            () => Config?.Settings.Panic ?? new ConfigPanic(),
            ExecutePanicMemberAsync,
            dispatcher.Options.PanicTimeout);
        panicRestoreHandler = new PanicRestoreActionHandler(RestoreAllAsync);
    }

    public string ConfigPath => configPath;

    public bool IsPortableMode => portableMode;

    public ConfigDocument? Config => Volatile.Read(ref config);

    public ActionStatusTracker StatusTracker => statusTracker;

    public bool IsPrivacyCurtainActive => Volatile.Read(ref screenHandler)?.IsActive ?? false;

    public bool IsShareMirrorOpen => Volatile.Read(ref screenHandler)?.IsShareMirrorOpen ?? false;

    public IReadOnlyList<string> PersistedFamilies =>
        Volatile.Read(ref recovery)?.PersistedFamilies ?? Array.Empty<string>();

    public ActionHandlerRegistry Handlers
    {
        get
        {
            lock (registryGate)
            {
                return registry;
            }
        }
    }

    internal Action<string>? ShutdownTrace { get; set; }

    public void RegisterHandlers(Action<ActionHandlerRegistry> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        lock (gate)
        {
            explicitRegistrations.Add(configure);
        }

        lock (registryGate)
        {
            configure(registry);
        }
    }

    public ConfigReloadResult Start()
    {
        ThrowIfDisposed();

        lock (gate)
        {
            if (started)
            {
                throw new InvalidOperationException("The app host is already started.");
            }

            started = true;
        }

        dispatcher.Completed += presenter.OnCompleted;
        dispatcher.Completed += soundFeedback.OnCompleted;
        dispatcher.Completed += statusTracker.OnCompleted;
        dispatcher.Completed += TrackPortableLocalAction;
        hotkeys.Pressed += OnHotkeyPressed;

        Monitor.Enter(reloadGate);
        try
        {
            var result = ApplyConfiguration(isReload: false);
            if (result.Success && !result.HotkeysRunning)
            {
                notifications.Show(
                    "Device Control - hotkeys unavailable",
                    "Hotkeys could not start: " + DescribeHotkeyFailure(result));
            }

            return result;
        }
        finally
        {
            Monitor.Exit(reloadGate);
        }
    }

    public ConfigReloadResult Reload()
    {
        ThrowIfDisposed();

        lock (gate)
        {
            if (!started)
            {
                throw new InvalidOperationException("Start must be called before Reload.");
            }
        }

        if (!Monitor.TryEnter(reloadGate, ReloadWaitTimeout))
        {
            var errors = new[] { new ConfigError("$", "another configuration reload is still running") };
            notifications.Show(
                "Device Control - configuration error",
                "Another configuration reload is still running. Try again.");
            return new ConfigReloadResult(false, Config, errors) { HotkeysRunning = SafeIsRunning() };
        }

        try
        {
            var result = ApplyConfiguration(isReload: true);
            if (result.Success)
            {
                NotifyReloadOutcome(result);
            }

            return result;
        }
        finally
        {
            Monitor.Exit(reloadGate);
        }
    }

    public ConfigReloadResult RestoreDefaultConfig()
    {
        ThrowIfDisposed();

        lock (gate)
        {
            if (!started)
            {
                throw new InvalidOperationException("Start must be called before RestoreDefaultConfig.");
            }
        }

        var restore = ConfigBootstrapper.RestoreDefaults(configPath);
        if (!restore.Success)
        {
            notifications.Show(
                "Device Control - config restore",
                "The default config could not be written: " + DescribeErrors(restore.Errors));
            return new ConfigReloadResult(false, Config, restore.Errors) { HotkeysRunning = SafeIsRunning() };
        }

        if (!Monitor.TryEnter(reloadGate, ReloadWaitTimeout))
        {
            var errors = new[] { new ConfigError("$", "another configuration reload is still running") };
            notifications.Show(
                "Device Control - config restore",
                "The default config was written, but another reload is still running; choose Reload config. "
                + DescribeBackup(restore.BackupPath));
            return new ConfigReloadResult(false, Config, errors) { HotkeysRunning = SafeIsRunning() };
        }

        try
        {
            var result = ApplyConfiguration(isReload: true, notifyFailure: false);
            NotifyRestoreOutcome(result, restore.BackupPath);
            return result;
        }
        finally
        {
            Monitor.Exit(reloadGate);
        }
    }

    public TrayStatusSnapshot Snapshot()
    {
        var statusSummary = ActionStatusFormatter.FormatTraySummary(
            statusTracker.GetSnapshot(),
            IsPrivacyCurtainActive);
        var persistedFamilies = PersistedFamilies;

        lock (gate)
        {
            return new TrayStatusSnapshot(
                configValid,
                config?.Triggers.Count ?? 0,
                SafeIsRunning(),
                lastErrors.Count,
                lastWarningCount,
                lastDegradedCount,
                statusSummary,
                portableMode,
                persistedFamilies);
        }
    }

    public async ValueTask<RecoveryRestoreOutcome> RestoreAllAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        DisarmMicGuard();
        DismissPrivacyCurtain();
        var vcam = Volatile.Read(ref virtualCameraHandler);
        if (vcam is not null && vcam.HasStoppedObsVirtualCam)
        {
            await vcam.RestoreIfStoppedByUsAsync(cancellationToken).ConfigureAwait(false);
        }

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

    public Task<ActionResult> RunActionAsync(
        string actionId,
        string trigger,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(trigger);
        ThrowIfDisposed();

        var request = CreateActionRequest(actionId, trigger, includeActionTimeout: true);
        return dispatcher.EnqueueAsync(request, cancellationToken);
    }

    public bool OpenShareMirror(string? monitorDeviceName = null)
    {
        ThrowIfDisposed();
        var handler = Volatile.Read(ref screenHandler);
        if (handler is null)
        {
            return false;
        }

        var chosenMonitor = string.IsNullOrWhiteSpace(monitorDeviceName)
            ? ResolveDefaultShareMirrorMonitor()
            : monitorDeviceName.Trim();
        return handler.OpenShareMirror(chosenMonitor);
    }

    public void CloseShareMirror()
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        Volatile.Read(ref screenHandler)?.CloseShareMirror();
    }

    public bool ToggleShareMirror(string? monitorDeviceName = null)
    {
        ThrowIfDisposed();
        var handler = Volatile.Read(ref screenHandler);
        if (handler is null)
        {
            return false;
        }

        if (handler.IsShareMirrorOpen)
        {
            handler.CloseShareMirror();
            return false;
        }

        var chosenMonitor = string.IsNullOrWhiteSpace(monitorDeviceName)
            ? ResolveDefaultShareMirrorMonitor()
            : monitorDeviceName.Trim();
        return handler.OpenShareMirror(chosenMonitor);
    }

    public void SetShareMirrorMonitor(string? monitorDeviceName)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        Volatile.Read(ref screenHandler)?.SetShareMirrorMonitor(monitorDeviceName);
    }

    private string? ResolveDefaultShareMirrorMonitor()
    {
        try
        {
            return UiThemeStore.LoadOrDefault(AppPaths.DefaultThemePath).Theme.ShareMirrorMonitorDeviceName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Shutdown()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        try
        {
            hotkeys.Pressed -= OnHotkeyPressed;
        }
        catch (Exception)
        {
            // Unsubscribing must not fail shutdown.
        }

        try
        {
            if (hotkeys.IsRunning)
            {
                hotkeys.Stop();
            }
        }
        catch (Exception)
        {
            // A provider that cannot stop cleanly must not block the rest of shutdown.
        }

        TraceShutdown("hotkeys-stopped");

        // Drain any in-flight dispatcher actions before StopRecovery unsubscribes
        // AppRecoveryReporter.OnCompleted and restores active cuts, so a racing
        // toggle/off completion cannot undo the clean-exit restore.
        try
        {
            dispatcher.StopAndDrain(DispatcherShutdownDrainTimeout);
        }
        catch (Exception)
        {
            // A stuck handler must not block recovery restore or shutdown.
        }

        StopRecovery();
        RestoreAndDisposeVirtualCamera();
        DisarmMicGuard();
        if (portableMode)
        {
            RestorePortableSessionOnShutdown();
        }
        DismissAndDisposePrivacyCurtain();
        DisposeAudioProviders();

        try
        {
            dispatcher.Completed -= presenter.OnCompleted;
        }
        catch (Exception)
        {
            // Same as above.
        }

        try
        {
            dispatcher.Completed -= soundFeedback.OnCompleted;
        }
        catch (Exception)
        {
            // Same as above.
        }

        try
        {
            dispatcher.Completed -= statusTracker.OnCompleted;
        }
        catch (Exception)
        {
            // Same as above.
        }

        try
        {
            dispatcher.Completed -= TrackPortableLocalAction;
        }
        catch (Exception)
        {
            // Same as above.
        }

        TraceShutdown("dispatcher-unsubscribed");

        try
        {
            dispatcher.Dispose();
        }
        catch (Exception)
        {
            // Same as above.
        }

        TraceShutdown("dispatcher-disposed");

        try
        {
            logSubscription?.Dispose();
        }
        catch (Exception)
        {
            // Logging teardown must not block the rest of shutdown.
        }

        logSubscription = null;

        try
        {
            log?.Shutdown();
        }
        catch (Exception)
        {
            // Flushing must not block the rest of shutdown.
        }

        log = null;
        TraceShutdown("log-closed");

        // The guard goes last: after this line another instance may start.
        try
        {
            instanceGuard?.Dispose();
        }
        catch (Exception)
        {
            // A guard that cannot be released must not throw from shutdown.
        }

        TraceShutdown("guard-released");
    }

    public void Dispose() => Shutdown();

    public static ActionLayer LayerFor(string actionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        var isDevice = ConfigActionCatalog.IsDeviceAction(actionId)
            || ConfigActionCatalog.IsPanicAction(actionId);

        return isDevice ? ActionLayer.L2Device : ActionLayer.UserSession;
    }

    public static string DeviceKeyFor(string actionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        if (ConfigActionCatalog.TryParseDeviceAction(actionId, out var device, out _))
        {
            return device switch
            {
                ConfigDeviceKind.Microphone => "mic",
                ConfigDeviceKind.Camera => "camera",
                ConfigDeviceKind.Bluetooth => "bluetooth",
                ConfigDeviceKind.Wifi => "wifi",
                ConfigDeviceKind.Ethernet => "ethernet",
                _ => actionId,
            };
        }

        if (ConfigActionCatalog.IsScreenAction(actionId))
        {
            return "screen";
        }

        if (ConfigActionCatalog.IsObsAction(actionId))
        {
            return "obs";
        }

        if (ConfigActionCatalog.IsVirtualCameraAction(actionId))
        {
            return "vcam";
        }

        if (ConfigActionCatalog.IsProfileActionId(actionId))
        {
            return "panic";
        }

        return ConfigActionCatalog.IsPanicAction(actionId)
            ? "panic"
            : actionId;
    }

    private ConfigReloadResult ApplyConfiguration(bool isReload, bool notifyFailure = true)
    {
        var load = ConfigLoader.LoadFile(configPath);
        if (!load.IsSuccess)
        {
            return Refuse(load.Errors, isReload, notifyFailure);
        }

        var document = load.Config!;
        var bindings = BuildBindings(document);
        if (!bindings.Success)
        {
            return Refuse(bindings.Errors, isReload, notifyFailure);
        }

        var warnings = new List<string>();

        // H2: combos another application already owns are warnings, not failures. Raw input
        // can still observe them, so the reload keeps its bindings; the user is told which
        // combo may not fire.
        CheckHotkeyConflicts(bindings.Bindings, warnings);

        try
        {
            hotkeys.SetBindings(bindings.Bindings);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return Refuse(
                new[] { new ConfigError("$.triggers", "hotkey bindings were rejected: " + exception.Message) },
                isReload,
                notifyFailure);
        }

        ApplyLogging(document);
        StartRecovery();

        // Build the next registry off to the side; it is published only once the whole
        // configuration has been applied, so in-flight dispatch keeps the previous one.
        var rebuild = RebuildHandlers(document);
        var hotkeyStart = StartHotkeysIfNeeded();
        if (isReload)
        {
            // Log the runtime state, not the configured trigger count: the balloon and the log
            // must agree when the listener failed to start.
            log?.WriteReload(document.Triggers.Count, hotkeyStart.Running);
        }
        ApplyAutostart(document);

        lock (registryGate)
        {
            registry = rebuild.Registry;
        }

        lock (gate)
        {
            config = document;
            configValid = true;
            lastErrors = Array.Empty<ConfigError>();
            lastWarningCount = warnings.Count;
            lastDegradedCount = rebuild.DegradedCount;
        }

        if (isReload)
        {
            Volatile.Read(ref recovery)?.SyncPersistenceFromConfig();
        }

        WriteDiagnostic(
            $"configuration applied; triggers={document.Triggers.Count}; hotkeysRunning={hotkeyStart.Running}; "
            + $"warnings={warnings.Count}; degradedHandlers={rebuild.DegradedCount}");

        return new ConfigReloadResult(true, document, Array.Empty<ConfigError>())
        {
            Warnings = warnings,
            HotkeysRunning = hotkeyStart.Running,
            HotkeyFailureReason = hotkeyStart.FailureReason,
            DegradedHandlerCount = rebuild.DegradedCount,
        };
    }

    private ConfigReloadResult Refuse(IReadOnlyList<ConfigError> errors, bool isReload, bool notifyFailure)
    {
        lock (gate)
        {
            lastErrors = errors;
            configValid = false;
            lastWarningCount = 0;
            lastDegradedCount = 0;
        }

        if (!isReload)
        {
            lock (gate)
            {
                config = null;
            }

            StopHotkeysQuietly();

            if (log is null)
            {
                try
                {
                    log = LoggingFactory.Create(new ConfigLogging(), logDirectory);
                    logSubscription ??= dispatcher.Subscribe(new ActionLogObserver(log.Logger));
                }
                catch (Exception)
                {
                    // Startup rejection logging must not block error notification.
                }
            }
        }

        TryLog(LogLevel.Error, "Configuration rejected: " + DescribeErrors(errors), "config.rejected");

        // On reload the previous configuration, its bindings and its registry stay active on
        // purpose; nothing reports that the refused document was applied. A caller that shows
        // its own message (the restore path) passes notifyFailure: false so only one is shown.
        if (notifyFailure)
        {
            notifications.Show("Device Control - configuration error", DescribeErrors(errors));
        }

        return new ConfigReloadResult(false, Config, errors) { HotkeysRunning = SafeIsRunning() };
    }

    private void NotifyReloadOutcome(ConfigReloadResult result)
    {
        var snapshot = Snapshot();
        notifications.Show(
            snapshot.HotkeysRunning ? "Device Control" : "Device Control - hotkeys unavailable",
            DescribeReloadOutcome(result, snapshot, "Configuration reloaded"));
    }

    private void NotifyRestoreOutcome(ConfigReloadResult result, string? backupPath)
    {
        var snapshot = Snapshot();
        var message = new System.Text.StringBuilder();

        message.Append(backupPath is null
            ? "Default config written."
            : $"Default config restored; the previous file is saved as {backupPath}.");

        if (result.Success)
        {
            message.Append(' ');
            message.Append(DescribeReloadOutcome(result, snapshot, "Configuration applied"));
            notifications.Show(
                snapshot.HotkeysRunning ? "Device Control" : "Device Control - hotkeys unavailable",
                message.ToString());
            return;
        }

        message.Append(" It could not be loaded: ");
        message.Append(DescribeErrors(result.Errors));
        notifications.Show("Device Control - config restore", message.ToString());
    }

    private static string DescribeReloadOutcome(
        ConfigReloadResult result,
        TrayStatusSnapshot snapshot,
        string prefix)
    {
        var message = new System.Text.StringBuilder();

        if (snapshot.HotkeysRunning)
        {
            message.Append($"{prefix}. {result.TriggerCount} hotkey(s) active.");
        }
        else
        {
            message.Append(prefix);
            message.Append(", but hotkeys did NOT start: ");
            message.Append(DescribeHotkeyFailure(result));
        }

        if (result.Warnings.Count > 0)
        {
            message.Append(" Warning: ");
            message.Append(string.Join("; ", result.Warnings));
        }

        if (result.DegradedHandlerCount > 0)
        {
            message.Append($" {result.DegradedHandlerCount} handler provider(s) failed; see the log.");
        }

        return message.ToString();
    }

    private static string DescribeBackup(string? backupPath) =>
        backupPath is null
            ? "There was no previous config to back up."
            : $"The previous config is saved as {backupPath}.";

    private static string DescribeHotkeyFailure(ConfigReloadResult result) =>
        string.IsNullOrWhiteSpace(result.HotkeyFailureReason)
            ? "the hotkey provider is not running."
            : result.HotkeyFailureReason!;

    private void CheckHotkeyConflicts(IReadOnlyList<HotkeyBinding> bindings, List<string> warnings)
    {
        if (hotkeys is not IHotkeyConflictChecker checker || bindings.Count == 0)
        {
            return;
        }

        try
        {
            var report = checker.Check(bindings.Select(binding => binding.Combo).ToArray());
            foreach (var conflict in report.Conflicts)
            {
                warnings.Add(DescribeConflict(conflict));
            }
        }
        catch (Exception exception)
        {
            // A checker that cannot answer must not reject an otherwise valid configuration.
            var message = "hotkey conflict check failed: " + exception.Message;
            WriteDiagnostic(message);
            TryLog(LogLevel.Warning, message, "hotkeys");
            warnings.Add(message);
        }
    }

    private static string DescribeConflict(HotkeyConflict conflict) =>
        conflict.ErrorCode == ErrorHotkeyAlreadyRegistered
            ? $"hotkey '{conflict.Combo.Display}' is owned by another application "
                + $"(Win32 error {ErrorHotkeyAlreadyRegistered}: ERROR_HOTKEY_ALREADY_REGISTERED)"
            : $"hotkey '{conflict.Combo.Display}' could not be reserved "
                + $"(Win32 error {conflict.ErrorCode}: {conflict.Message})";

    private HotkeyStartStatus StartHotkeysIfNeeded()
    {
        try
        {
            if (!hotkeys.IsRunning)
            {
                hotkeys.Start();
            }

            if (hotkeys.IsRunning)
            {
                return new HotkeyStartStatus(true, null);
            }

            var notRunning = "the hotkey provider reports it is not running.";
            WriteDiagnostic(notRunning);
            return new HotkeyStartStatus(false, notRunning);
        }
        catch (Exception exception)
        {
            var reason = exception.GetType().Name + ": " + exception.Message;
            WriteDiagnostic("hotkeys did not start: " + reason);
            TryLog(LogLevel.Error, "Hotkeys did not start: " + reason, "hotkeys");
            return new HotkeyStartStatus(false, reason);
        }
    }

    private void StopHotkeysQuietly()
    {
        try
        {
            if (hotkeys.IsRunning)
            {
                hotkeys.Stop();
            }
        }
        catch (Exception)
        {
            // Shutdown of a failed provider is best effort.
        }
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

            Volatile.Write(ref virtualCameraChannel, actionChannel);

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

                Volatile.Write(ref virtualCameraChannel, null);
            }

            WriteDiagnostic("recovery did not start: " + exception.GetType().Name + ": " + exception.Message);
            TryLog(LogLevel.Error, "Recovery did not start: " + exception.Message, "recovery");
        }
    }

    private void StopRecovery()
    {
        var reporter = Interlocked.Exchange(ref recovery, null);
        Volatile.Write(ref virtualCameraChannel, null);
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

    private void ApplyLogging(ConfigDocument document)
    {
        if (log is null)
        {
            log = LoggingFactory.Create(document.Settings.Logging, logDirectory);
            logSubscription = dispatcher.Subscribe(new ActionLogObserver(log.Logger));
            log.WriteStartup();
            return;
        }

        log.ApplySettings(document.Settings.Logging);
    }

    private void ApplyAutostart(ConfigDocument document)
    {
        if (portableMode || autostart is null || string.IsNullOrWhiteSpace(executablePath))
        {
            return;
        }

        string command;
        try
        {
            command = AutostartRegistration.BuildCommand(
                executablePath,
                configPath,
                IsDefaultConfigPath(configPath));
        }
        catch (ArgumentException exception)
        {
            WriteDiagnostic("autostart command refused: " + exception.Message);
            notifications.Show(
                "Device Control",
                "The logon autostart entry could not be updated: " + exception.Message);
            return;
        }

        if (!autostart.Apply(document.Settings.Autostart, command))
        {
            notifications.Show(
                "Device Control",
                "The logon autostart entry could not be updated.");
        }
    }

    private static bool IsDefaultConfigPath(string path)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(path),
                Path.GetFullPath(AppPaths.DefaultConfigPath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            return string.Equals(path, AppPaths.DefaultConfigPath, StringComparison.OrdinalIgnoreCase);
        }
    }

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

        var vcamHandler = EnsureVirtualCameraHandler();
        fresh.Register(VirtualCameraActionHandler.OffActionId, vcamHandler);
        fresh.Register(VirtualCameraActionHandler.OnActionId, vcamHandler);
        fresh.Register(VirtualCameraActionHandler.ToggleActionId, vcamHandler);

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

    private VirtualCameraActionHandler EnsureVirtualCameraHandler()
    {
        var current = Volatile.Read(ref virtualCameraHandler);
        if (current is not null)
        {
            return current;
        }

        var channel = portableMode ? null : Volatile.Read(ref virtualCameraChannel);
        var created = new VirtualCameraActionHandler(
            channel,
            AppPaths.DefaultObsSettingsPath,
            diagnostics: WriteDiagnostic);

        var existing = Interlocked.CompareExchange(ref virtualCameraHandler, created, null);
        if (existing is not null)
        {
            created.Dispose();
            return existing;
        }

        return created;
    }

    private void RestoreAndDisposeVirtualCamera()
    {
        var handler = Interlocked.Exchange(ref virtualCameraHandler, null);
        if (handler is null)
        {
            return;
        }

        try
        {
            if (handler.HasStoppedObsVirtualCam)
            {
                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                handler.RestoreIfStoppedByUsAsync(budget.Token).AsTask().GetAwaiter().GetResult();
            }
        }
        catch (Exception)
        {
            // Best-effort OBS Virtual Camera restore on shutdown.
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

    private void OnScreenHandlerActiveChanged(bool active) => PrivacyCurtainChanged?.Invoke(active);

    private void OnScreenHandlerShareMirrorChanged(bool isOpen) => ShareMirrorChanged?.Invoke(isOpen);

    private void ReportHandlerFailure(string source, Exception exception)
    {
        var message = source + " failed: " + exception.GetType().Name + ": " + exception.Message;
        WriteDiagnostic(message);
        TryLog(LogLevel.Error, message, "handlers");
    }

    private void OnHotkeyPressed(object? sender, HotkeyPressedEventArgs args)
    {
        if (Volatile.Read(ref disposed) != 0 || string.IsNullOrWhiteSpace(args.ActionId))
        {
            return;
        }

        var actionId = args.ActionId;
        var request = CreateActionRequest(actionId, HotkeyTrigger, includeActionTimeout: true);

        try
        {
            var pending = dispatcher.EnqueueAsync(request);
            _ = pending.ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        catch (ObjectDisposedException)
        {
            // Shutdown raced the key press; there is nothing to report.
        }
        catch (ArgumentException exception)
        {
            notifications.Show("Device Control", "Could not dispatch '" + actionId + "': " + exception.Message);
        }
    }

    private Task<ActionResult> ExecutePanicMemberAsync(
        string memberActionId,
        string trigger,
        CancellationToken cancellationToken)
    {
        var request = CreateActionRequest(memberActionId, PanicTrigger, includeActionTimeout: false);
        return dispatcher.EnqueueAsync(request, cancellationToken);
    }

    private ActionRequest CreateActionRequest(string actionId, string trigger, bool includeActionTimeout)
    {
        IActionHandler handler;
        lock (registryGate)
        {
            handler = registry.TryResolve(actionId, out var resolved) ? resolved : unavailable;
        }

        return new ActionRequest
        {
            ActionId = actionId,
            DeviceKey = DeviceKeyFor(actionId),
            Layer = LayerFor(actionId),
            Trigger = trigger,
            Timeout = includeActionTimeout ? TimeoutFor(actionId) : null,
            TargetDevice = ResolveTargetDevice(actionId),
            Handler = handler,
        };
    }

    private TimeSpan? TimeoutFor(string actionId) =>
        string.Equals(actionId, ConfigActionCatalog.PanicAll, StringComparison.Ordinal)
            || ConfigActionCatalog.IsProfileActionId(actionId)
            ? dispatcher.Options.PanicTimeout
            : string.Equals(actionId, ConfigActionCatalog.PanicRestore, StringComparison.Ordinal)
                ? PanicRestoreTimeout
                : actionId.StartsWith("wifi.", StringComparison.Ordinal)
                    || actionId.StartsWith("ethernet.", StringComparison.Ordinal)
                    ? NetworkActionTimeout
                    : null;

    private static (bool Success, IReadOnlyList<HotkeyBinding> Bindings, IReadOnlyList<ConfigError> Errors)
        BuildBindings(ConfigDocument document)
    {
        var bindings = new List<HotkeyBinding>(document.Triggers.Count);
        var errors = new List<ConfigError>();

        for (var index = 0; index < document.Triggers.Count; index++)
        {
            var trigger = document.Triggers[index];
            if (!HotkeyParser.TryParse(trigger.Hotkey, out var combo, out var error))
            {
                errors.Add(new ConfigError($"$.triggers[{index}].hotkey", error));
                continue;
            }

            bindings.Add(new HotkeyBinding(combo, trigger.Action));
        }

        return (errors.Count == 0, bindings, errors);
    }

    private static string DescribeErrors(IReadOnlyList<ConfigError> errors)
    {
        var preview = string.Join("; ", errors.Take(3).Select(error => error.ToString()));
        var remainder = errors.Count > 3 ? $"; +{errors.Count - 3} more" : string.Empty;
        return $"{errors.Count} error(s): {preview}{remainder}";
    }

    private bool SafeIsRunning()
    {
        try
        {
            return hotkeys.IsRunning;
        }
        catch (Exception)
        {
            return false;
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
            // Diagnostics must never break a start, reload, or shutdown.
        }
    }

    private void TryLog(LogLevel level, string message, string eventName)
    {
        try
        {
            log?.Logger.Log(level, message, eventName);
        }
        catch (Exception)
        {
            // Logging must never break a start, reload, or shutdown.
        }
    }

    private void TraceShutdown(string step)
    {
        try
        {
            ShutdownTrace?.Invoke(step);
        }
        catch (Exception)
        {
            // The trace is a test seam; it must never affect shutdown.
        }
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(AppHost));
        }
    }

    private readonly record struct HotkeyStartStatus(bool Running, string? FailureReason);

    private readonly record struct HandlerRebuild(ActionHandlerRegistry Registry, int DegradedCount);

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
