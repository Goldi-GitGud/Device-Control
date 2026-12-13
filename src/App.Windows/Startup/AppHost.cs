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

public sealed partial class AppHost : IDisposable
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
    private readonly TimedRestoreScheduler timedRestores;
    private readonly AppProfileWatcher autoProfileWatcher;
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
    private AppLog? log;
    private IDisposable? logSubscription;
    private AppRecoveryReporter? recovery;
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

    public event Action? TimedRestoresChanged;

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
        Func<bool>? isActionSoundEnabled = null,
        TimeProvider? timeProvider = null)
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
        timedRestores = new TimedRestoreScheduler(timeProvider);
        timedRestores.Expired += OnTimedRestoreExpired;
        timedRestores.Changed += OnTimedRestoresChanged;
        autoProfileWatcher = new AppProfileWatcher((actionId, ct) => RunActionAsync(actionId, "auto-profile", ct));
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
        dispatcher.Completed += TrackTimedRestoreCancellation;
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

        DisposeTimedRestores();
        DisposeAutoProfileWatcher();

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

        try
        {
            dispatcher.Completed -= TrackTimedRestoreCancellation;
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

        autoProfileWatcher.UpdateRules(document.GetAutoProfiles());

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

            autoProfileWatcher.UpdateRules(Array.Empty<ConfigAutoProfileRule>());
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
}
