using DeviceControl.App.Windows.Actions;
using DeviceControl.App.Windows.Actions.Bluetooth;
using DeviceControl.App.Windows.Actions.Camera;
using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.App.Windows.Actions.Network;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.App.Windows.Logging;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.App.Windows.Status;
using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;
using DeviceControl.Core.Panic;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Startup;

/// <summary>
/// The application controller: owns the configuration lifecycle, the hotkey bindings, the
/// action handler registry, and the dispatcher subscription. It has no WinForms types, so
/// reload and shutdown behaviour can be tested without a tray icon or message loop.
/// </summary>
/// <remarks>
/// <para>
/// <b>Handler registration seam:</b> call <see cref="RegisterHandlers"/> for direct
/// registrations, or add an <see cref="IActionHandlerProvider"/> implementation and pass it
/// in. Providers are re-run against the new document after every successful reload, so
/// launch/audio handlers (M1-6) never need to be wired into <c>Program</c>.
/// </para>
/// <para>
/// Any configured action without a registered handler is dispatched to
/// <see cref="UnavailableActionHandler"/>, which returns Failed with
/// "not available in this build (M3)". Nothing reports fake success.
/// </para>
/// <para>
/// <b>Registry ownership:</b> every configuration is applied to a fresh
/// <see cref="ActionHandlerRegistry"/> that is published only when the whole configuration
/// has been applied, so a reload can never expose a half-cleared registry. The registry does
/// not own its handlers and this class does not dispose them: a handler that is replaced by a
/// reload keeps running for requests already in flight and is left to the garbage collector,
/// exactly as before the swap was introduced.
/// </para>
/// </remarks>
public sealed class AppHost : IDisposable
{
    /// <summary>The trigger label used for hotkey-driven requests.</summary>
    public const string HotkeyTrigger = "hotkey";

    /// <summary>The trigger label used for member requests fanned out by <c>panic.all</c>.</summary>
    public const string PanicTrigger = "panic";

    /// <summary>The trigger label used for UI-driven requests from the settings shell.</summary>
    public const string UiTrigger = "ui";

    /// <summary>The build label used by the unavailable-action placeholder.</summary>
    /// <remarks>
    /// Kept equal to <see cref="UnavailableActionHandler.DefaultBuildLabel"/>; a test asserts
    /// that the tray note and this label name the same build, because they drifted once
    /// (M1 message in an M3 build) and confused a real run.
    /// </remarks>
    public const string UnavailableBuildLabel = "M3";

    /// <summary>How long a reload waits for an already running reload before refusing.</summary>
    public static readonly TimeSpan ReloadWaitTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Hard cap for the clean-exit restore. It covers flushing queued records and one restore
    /// pass; a service that cannot answer within it must not keep the app alive.
    /// </summary>
    public static readonly TimeSpan RecoveryShutdownTimeout = TimeSpan.FromSeconds(35);

    /// <summary>
    /// Hard cap for a manual/hotkey <c>panic.restore</c> pass.
    /// </summary>
    public static readonly TimeSpan PanicRestoreTimeout = TimeSpan.FromSeconds(35);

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
    private readonly ActionStatusTracker statusTracker = new();
    private readonly PanicActionHandler panicHandler;
    private readonly IActionHandler panicRestoreHandler;
    private readonly Action<string> diagnostics;
    private readonly bool enableRecovery;
    private readonly UnavailableActionHandler unavailable = new(UnavailableBuildLabel);
    private readonly List<Action<ActionHandlerRegistry>> explicitRegistrations = new();
    private readonly object gate = new();
    private readonly object registryGate = new();
    private readonly object reloadGate = new();

    private ActionHandlerRegistry registry = new();
    private AppLog? log;
    private IDisposable? logSubscription;
    private AppRecoveryReporter? recovery;
    private IpcClient? cameraClient;
    private IpcClient? wifiClient;
    private IpcClient? ethernetClient;
    private ConfigDocument? config;
    private IReadOnlyList<ConfigError> lastErrors = Array.Empty<ConfigError>();
    private int lastWarningCount;
    private int lastDegradedCount;
    private bool configValid;
    private bool started;
    private int disposed;

    /// <summary>
    /// Builds the host.
    /// </summary>
    /// <param name="configPath">Configuration file to load and reload.</param>
    /// <param name="hotkeys">Hotkey provider; started only when the configuration is valid.</param>
    /// <param name="dispatcher">Action dispatcher that executes handler requests.</param>
    /// <param name="notifications">Sink for startup, reload, and action notifications.</param>
    /// <param name="autostart">Autostart registration. Null disables autostart handling (tests).</param>
    /// <param name="executablePath">Executable quoted into the HKCU Run value.</param>
    /// <param name="handlerProviders">Providers re-run for every loaded configuration.</param>
    /// <param name="instanceGuard">Guard released on shutdown, so a restart can re-acquire it.</param>
    /// <param name="diagnostics">Diagnostics sink; defaults to <see cref="TrayDiagnostics"/>.</param>
    /// <param name="enableRecovery">
    /// When true, the host starts the recovery reporter once logging exists, so the service
    /// records every change and a clean exit restores it. The tray enables it; tests default to
    /// false so they never talk to a real service.
    /// </param>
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
        bool enableRecovery = false)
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
        presenter = new ActionNotificationPresenter(notifications);
        panicHandler = new PanicActionHandler(
            () => Config?.Settings.Panic ?? new ConfigPanic(),
            ExecutePanicMemberAsync,
            dispatcher.Options.PanicTimeout);
        panicRestoreHandler = new PanicRestoreActionHandler(RestoreAllAsync);
    }

    /// <summary>The configuration path this host reloads.</summary>
    public string ConfigPath => configPath;

    /// <summary>The active configuration, or null when the last load failed.</summary>
    public ConfigDocument? Config => Volatile.Read(ref config);

    /// <summary>Verified status tracker updated from every non-suppressed action completion.</summary>
    public ActionStatusTracker StatusTracker => statusTracker;

    /// <summary>The handler registry, for inspection after registration.</summary>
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

    /// <summary>
    /// A test seam: receives one call per shutdown step, in order, so a test can prove the
    /// instance guard is released last. Never used by production code.
    /// </summary>
    internal Action<string>? ShutdownTrace { get; set; }

    /// <summary>
    /// Registers handlers directly. Registrations are replayed after every reload, so they
    /// survive configuration changes.
    /// </summary>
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

    /// <summary>
    /// Loads the configuration, wires the dispatcher, and starts hotkeys when the file is
    /// valid. An invalid file is reported and leaves hotkeys stopped; it never crashes.
    /// </summary>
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
        dispatcher.Completed += statusTracker.OnCompleted;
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

    /// <summary>
    /// Reloads the configuration. On any failure the previous bindings and the running
    /// hotkey provider stay untouched; on success the binding set and the handler registry
    /// are swapped atomically. Concurrent reloads are serialised; a reload that cannot get
    /// the gate within <see cref="ReloadWaitTimeout"/> is refused instead of blocking.
    /// </summary>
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

    /// <summary>
    /// Replaces the configuration file with the built-in default, reloads it, and reports the
    /// outcome in one notification. The previous file is kept as a timestamped backup even
    /// when it was invalid, so this is also the way back from a config the user broke. Used by
    /// the tray "Restore default config" item; the service is not involved.
    /// </summary>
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

    /// <summary>
    /// A snapshot for the tray status text.
    /// </summary>
    public TrayStatusSnapshot Snapshot()
    {
        var statusSummary = ActionStatusFormatter.FormatTraySummary(statusTracker.GetSnapshot());

        lock (gate)
        {
            return new TrayStatusSnapshot(
                configValid,
                config?.Triggers.Count ?? 0,
                SafeIsRunning(),
                lastErrors.Count,
                lastWarningCount,
                lastDegradedCount,
                statusSummary);
        }
    }

    /// <summary>
    /// Manual restore from the tray: asks the service to put everything back and, when the
    /// service cannot be reached, lets the reporter undo the microphone locally.
    /// </summary>
    /// <param name="cancellationToken">Caller budget.</param>
    /// <returns>The honest outcome, including entries that stayed recorded.</returns>
    public async ValueTask<RecoveryRestoreOutcome> RestoreAllAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        DisarmMicGuard();

        var reporter = Volatile.Read(ref recovery);
        if (reporter is null)
        {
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

    /// <summary>
    /// Enqueues a semantic action through <see cref="ActionDispatcher"/> using the active
    /// handler registry and returns the execution task.
    /// </summary>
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

    /// <summary>
    /// Stops hotkeys, drops the dispatcher subscription, flushes and closes the log, and
    /// releases the instance guard last so a restart only proceeds once this instance is
    /// fully quiesced. Safe to call more than once.
    /// </summary>
    /// <remarks>
    /// The tray icon is owned by <c>TrayApplicationContext</c> and is disposed before this
    /// method runs, so the effective order is icon, log, guard. Releasing the guard earlier
    /// would let a new instance start while this one is still writing its final log line.
    /// </remarks>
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

        StopRecovery();
        DisarmMicGuard();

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
            dispatcher.Completed -= statusTracker.OnCompleted;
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

    /// <inheritdoc />
    public void Dispose() => Shutdown();

    /// <summary>
    /// The layer a configured action belongs to: device actions are L2 device work,
    /// everything else (launch, audio) happens in the user session.
    /// </summary>
    public static ActionLayer LayerFor(string actionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        var isDevice = ConfigActionCatalog.IsDeviceAction(actionId)
            || ConfigActionCatalog.IsPanicAction(actionId);

        return isDevice ? ActionLayer.L2Device : ActionLayer.UserSession;
    }

    /// <summary>
    /// The dispatcher serialization key. Device actions share one key per device family so
    /// <c>mic.off</c> and <c>mic.on</c> can never run concurrently; other actions use their
    /// own id.
    /// </summary>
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
        }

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

    /// <summary>
    /// Prefixes the reload outcome with what was written and where the previous file went, so
    /// the user learns both in the one balloon the tray shows.
    /// </summary>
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

    /// <summary>
    /// Starts the recovery link after logging exists. Failure to start the reporter is not fatal:
    /// the tray keeps working, and the service's boot restore still covers recorded changes.
    /// </summary>
    private void StartRecovery()
    {
        if (!enableRecovery || log is null || Volatile.Read(ref recovery) is not null)
        {
            return;
        }

        IpcClient? client = null;
        IpcClient? camClient = null;
        IpcClient? wifiActionClient = null;
        IpcClient? ethernetActionClient = null;
        AppRecoveryReporter? reporter = null;
        try
        {
            var options = AppRecoveryOptions.Default;
            var actionClientOptions = options.ClientOptions.WithPersistConnection(false);
            client = new IpcClient(options.ClientOptions, log.Logger);
            camClient = new IpcClient(actionClientOptions, log.Logger);
            wifiActionClient = new IpcClient(actionClientOptions, log.Logger);
            ethernetActionClient = new IpcClient(actionClientOptions, log.Logger);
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
                client: client);

            // Camera and network L2 run in session 0. Dedicated per-family on-demand
            // non-persistent IpcClient instances let camera, WiFi, and Ethernet run
            // concurrently during panic.all without serializing behind each other or blocking
            // heartbeats, and close immediately after each request so they never hold idle
            // server slots or hit IdleTimeout.
            var camera = new CameraActionHandler(new IpcActionChannel(camClient, log.Logger));
            var wifi = new NetworkActionHandler(new IpcActionChannel(wifiActionClient, log.Logger));
            var ethernet = new NetworkActionHandler(new IpcActionChannel(ethernetActionClient, log.Logger));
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

            dispatcher.Completed += reporter.OnCompleted;
            Volatile.Write(ref cameraClient, camClient);
            Volatile.Write(ref wifiClient, wifiActionClient);
            Volatile.Write(ref ethernetClient, ethernetActionClient);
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

                Volatile.Write(ref cameraClient, null);
                Volatile.Write(ref wifiClient, null);
                Volatile.Write(ref ethernetClient, null);
                DisposeClientQuietly(camClient);
                DisposeClientQuietly(wifiActionClient);
                DisposeClientQuietly(ethernetActionClient);
            }

            WriteDiagnostic("recovery did not start: " + exception.GetType().Name + ": " + exception.Message);
            TryLog(LogLevel.Error, "Recovery did not start: " + exception.Message, "recovery");
        }
    }

    /// <summary>
    /// Clean-exit restore: asks the service to put everything back, leaving the last-resort
    /// local undo to the reporter when the service cannot be reached. Blocking is deliberate:
    /// this runs once, after the icon is gone, and the process may not exit before it is done.
    /// </summary>
    private void StopRecovery()
    {
        var reporter = Interlocked.Exchange(ref recovery, null);
        var camClient = Interlocked.Exchange(ref cameraClient, null);
        var wifiActionClient = Interlocked.Exchange(ref wifiClient, null);
        var ethernetActionClient = Interlocked.Exchange(ref ethernetClient, null);
        if (reporter is null && camClient is null && wifiActionClient is null && ethernetActionClient is null)
        {
            return;
        }

        if (reporter is not null)
        {
            try
            {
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
        }

        DisposeClientQuietly(camClient);
        DisposeClientQuietly(wifiActionClient);
        DisposeClientQuietly(ethernetActionClient);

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

    /// <summary>Disarms the mic off-state guard if a <see cref="MicActionHandler"/> is registered.</summary>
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

    /// <summary>Unmutes the microphone in this session without publishing a completion.</summary>
    private bool UndoMicrophoneLocally() => UndoLocally(MicActionHandler.OnActionId);

    /// <summary>Turns the Bluetooth radio back on in this session without publishing a completion.</summary>
    private bool UndoBluetoothLocally() => UndoLocally(BluetoothActionHandler.OnActionId);

    /// <summary>
    /// Runs one undo through the registered handler, without the dispatcher, so exit does not
    /// publish a completion event or a tray notification. Returns true when the prior state is
    /// back.
    /// </summary>
    private bool UndoLocally(string actionId)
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
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var result = handler.ExecuteAsync(
                new ActionContext
                {
                    ActionId = actionId,
                    DeviceKey = DeviceKeyFor(actionId),
                    Layer = LayerFor(actionId),
                    Trigger = "recovery",
                },
                budget.Token).AsTask().GetAwaiter().GetResult();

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

    private void ApplyLogging(ConfigDocument document)
    {
        if (log is null)
        {
            log = LoggingFactory.Create(document.Settings.Logging);
            logSubscription = dispatcher.Subscribe(new ActionLogObserver(log.Logger));
            log.WriteStartup();
            return;
        }

        log.ApplySettings(document.Settings.Logging);
    }

    private void ApplyAutostart(ConfigDocument document)
    {
        if (autostart is null || string.IsNullOrWhiteSpace(executablePath))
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

        return new HandlerRebuild(fresh, degraded);
    }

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
            Handler = handler,
        };
    }

    private TimeSpan? TimeoutFor(string actionId) =>
        string.Equals(actionId, ConfigActionCatalog.PanicAll, StringComparison.Ordinal)
            ? dispatcher.Options.PanicTimeout
            : string.Equals(actionId, ConfigActionCatalog.PanicRestore, StringComparison.Ordinal)
                ? PanicRestoreTimeout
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
