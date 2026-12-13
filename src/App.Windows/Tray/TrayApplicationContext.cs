using System.ComponentModel;
using System.Diagnostics;
using DeviceControl.App.Windows.Hotkeys;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Ui;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Tray;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly SingleInstanceGuard guard;
    private readonly AppHost host;
    private readonly AppHostSettingsServices settingsServices;
    private readonly Func<ISettingsHostServices, SettingsForm> settingsFormFactory;
    private readonly TrayNotifier notifier;
    private readonly ShellTrayIcon icon;
    private readonly Icon idleIcon;
    private readonly Icon cutIcon;
    private readonly Icon balloonIcon;
    private readonly Control marshaller;
    private readonly ToolStripMenuItem statusItem;
    private readonly ToolStripMenuItem profilesMenuItem;
    private readonly ToolStripMenuItem timedCutMenuItem;
    private readonly ToolStripSeparator timedCutSeparator;
    private readonly ToolStripMenuItem cancelTimedRestoresItem;
    private readonly ToolStripMenuItem shareMirrorMenuItem;
    private readonly ToolStripMenuItem quickBarMenuItem;
    private readonly ShutdownSequence shutdown = new();
    private readonly List<(string Title, string Message)> pendingNotifications = new();

    private bool showingCutIcon;
    private SettingsForm? settingsForm;
    private QuickToggleOverlayForm? quickBarForm;
    private Point? lastQuickBarLocation;
    private RegisteredWaitHandle? activationWait;
    private RegisteredWaitHandle? shutdownWait;
    private AppCommandPipe.Server? commandPipe;
    private int exitRequested;
    private int shuttingDown;

    public TrayApplicationContext(
        CommandLineOptions options,
        SingleInstanceGuard guard,
        IReadOnlyList<IActionHandlerProvider>? handlerProviders = null,
        Func<ISettingsHostServices, SettingsForm>? settingsFormFactory = null,
        IActionSoundPlayer? actionSoundPlayer = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(guard);

        this.guard = guard;
        this.settingsFormFactory = settingsFormFactory ?? (static services => SettingsForm.CreateDefault(services));

        var configPath = ResolveConfigPath(options.ConfigPath);
        var executablePath = Environment.ProcessPath ?? Application.ExecutablePath;

        CollectStartupMessages(options, configPath);

        marshaller = new Control();
        try
        {
            marshaller.CreateControl();
        }
        catch (Exception exception) when (exception is InvalidOperationException)
        {
            // Without a synchronization handle, notifications are raised inline.
        }

        notifier = new TrayNotifier(uiDispatcher: marshaller.IsHandleCreated ? marshaller : null);

        var isPortable = options.PortableRequested || AppPaths.IsPortableMode;

        host = new AppHost(
            configPath,
            new RawInputHotkeyProvider(),
            new ActionDispatcher(),
            notifier,
            isPortable ? null : new AutostartRegistration(),
            executablePath,
            handlerProviders,
            guard,
            enableRecovery: !isPortable,
            portableMode: isPortable,
            actionSoundPlayer: actionSoundPlayer ?? WinmmActionSoundPlayer.Instance);
        settingsServices = new AppHostSettingsServices(host, host.RunActionAsync);

        var initialSnapshot = TrayStatusSnapshot.Empty with { IsPortableMode = isPortable };
        statusItem = new ToolStripMenuItem(TrayStatus.Describe(initialSnapshot))
        {
            Enabled = false,
        };
        profilesMenuItem = new ToolStripMenuItem("Profiles")
        {
            Name = "profilesMenuItem",
            Visible = false,
        };
        timedCutMenuItem = BuildTimedCutMenu(out timedCutSeparator, out cancelTimedRestoresItem);
        shareMirrorMenuItem = new ToolStripMenuItem("Open Share Mirror", null, (_, _) => ToggleShareMirror())
        {
            Name = "shareMirrorMenuItem",
        };
        quickBarMenuItem = new ToolStripMenuItem("Show Quick Bar", null, (_, _) => ToggleQuickBar())
        {
            Name = "quickBarMenuItem",
        };

        idleIcon = AppIcons.LoadIdleTrayIcon();
        cutIcon = AppIcons.LoadCutTrayIcon();
        balloonIcon = AppIcons.LoadBalloonIcon();

        icon = new ShellTrayIcon
        {
            Icon = idleIcon,
            BalloonIcon = balloonIcon,
            Text = TrayStatus.Tooltip(initialSnapshot),
            ContextMenuStrip = BuildMenu(),
        };

        try
        {
            icon.Visible = true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            TrayDiagnostics.Write("tray icon could not be shown: " + exception.Message);
        }

        notifier.Attach(icon, marshaller.IsHandleCreated ? marshaller : null);
        icon.DoubleClick += OnTrayDoubleClick;

        TrayDiagnostics.Write(
            $"tray icon created; visible={icon.Visible}; config={configPath}; exe={executablePath}");

        host.StatusTracker.Changed += OnStatusChanged;
        host.PrivacyCurtainChanged += OnPrivacyCurtainChanged;
        host.ShareMirrorChanged += OnShareMirrorChanged;
        host.PersistedStateChanged += OnPersistedStateChanged;
        host.TimedRestoresChanged += OnTimedRestoresChanged;
        RegisterShutdownSteps();
        Application.Idle += OnFirstIdle;
    }

    public SettingsForm? ActiveSettingsForm => settingsForm;

    internal ContextMenuStrip? TrayContextMenu => icon.ContextMenuStrip;

    internal AppHost Host => host;

    public SettingsForm? ShowSettings()
    {
        if (Volatile.Read(ref shuttingDown) != 0)
        {
            return null;
        }

        if (settingsForm is not null && !settingsForm.IsDisposed)
        {
            if (settingsForm.WindowState == FormWindowState.Minimized)
            {
                settingsForm.WindowState = FormWindowState.Normal;
            }

            if (!settingsForm.Visible)
            {
                settingsForm.Show();
            }

            settingsForm.BringToFront();
            settingsForm.Activate();
            return settingsForm;
        }

        var form = settingsFormFactory(settingsServices);
        form.FormClosed += OnSettingsFormClosed;
        form.Controller.StateChanged += OnSettingsStateChanged;
        settingsForm = form;
        form.Show();
        form.BringToFront();
        form.Activate();
        return form;
    }

    public void Shutdown() => shutdown.Run();

    public void ReportFatal(string source, Exception? exception)
    {
        var detail = exception is null
            ? "unknown error"
            : exception.GetType().Name + ": " + exception.Message;

        TrayDiagnostics.Write($"unhandled {source} error: {detail}");

        try
        {
            notifier.Show("Device Control stopped", source + " error: " + detail);
        }
        catch (Exception)
        {
            // A failing notification must not prevent shutdown.
        }

        RequestExit();
    }

    public void RequestExit()
    {
        if (Interlocked.Exchange(ref exitRequested, 1) != 0)
        {
            return;
        }

        if (marshaller.IsHandleCreated && marshaller.InvokeRequired)
        {
            try
            {
                marshaller.BeginInvoke(
                    (Action)(() =>
                    {
                        Shutdown();
                        ExitThread();
                    }),
                    Array.Empty<object?>());
                return;
            }
            catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
            {
                // Fall through to the inline path.
            }
        }

        Shutdown();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Shutdown();
        }

        base.Dispose(disposing);
    }

    private void CollectStartupMessages(CommandLineOptions options, string configPath)
    {
        if (!string.IsNullOrWhiteSpace(options.Error))
        {
            pendingNotifications.Add(("Device Control - command line", options.Error));
        }

        var bootstrap = ConfigBootstrapper.EnsureFileExists(configPath);
        switch (bootstrap.Outcome)
        {
            case ConfigBootstrapOutcome.Created:
                pendingNotifications.Add((
                    "Device Control",
                    $"Created a default config at {configPath}. "
                    + $"{ConfigBootstrapper.ToggleMicHotkey} toggles the microphone, "
                    + $"{ConfigBootstrapper.MuteMicHotkey} always mutes it. "
                    + "Edit \"triggers\" to change them, then choose Reload config."));
                break;
            case ConfigBootstrapOutcome.Failed:
                pendingNotifications.Add((
                    "Device Control - setup failed",
                    "The config file could not be created: " + DescribeErrors(bootstrap.Errors)));
                break;
        }
    }

    private void OnFirstIdle(object? sender, EventArgs e)
    {
        Application.Idle -= OnFirstIdle;

        if (Volatile.Read(ref exitRequested) != 0)
        {
            return;
        }

        host.Start();
        UpdateStatus();
        FlushStartupMessages();
        ListenForInstanceSignals();
        StartCommandPipeServer();

        var snapshot = host.Snapshot();
        TrayDiagnostics.Write(
            $"started; configValid={snapshot.ConfigValid}; hotkeysRunning={snapshot.HotkeysRunning}; triggers={snapshot.TriggerCount}");
    }

    private void FlushStartupMessages()
    {
        foreach (var (title, message) in pendingNotifications)
        {
            notifier.Show(title, message);
        }

        pendingNotifications.Clear();
    }

    private void ListenForInstanceSignals()
    {
        var signal = guard.SignalHandle;
        if (signal is not null)
        {
            activationWait = ThreadPool.RegisterWaitForSingleObject(
                signal,
                OnActivationSignal,
                this,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }

        var shutdownSignal = guard.ShutdownHandle;
        if (shutdownSignal is not null)
        {
            shutdownWait = ThreadPool.RegisterWaitForSingleObject(
                shutdownSignal,
                OnShutdownSignal,
                this,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
    }

    private static void OnActivationSignal(object? state, bool timedOut)
    {
        if (timedOut || state is not TrayApplicationContext context)
        {
            return;
        }

        TrayDiagnostics.Write("second instance signalled the running instance");
        context.notifier.Show("Device Control", "Device Control is already running.");
    }

    private static void OnShutdownSignal(object? state, bool timedOut)
    {
        if (timedOut || state is not TrayApplicationContext context)
        {
            return;
        }

        TrayDiagnostics.Write("shutdown requested by another process");
        context.RequestExit();
    }

    private void StartCommandPipeServer()
    {
        try
        {
            commandPipe = new AppCommandPipe.Server(
                guard.CommandPipeName,
                (actionId, ct) => host.RunActionAsync(actionId, "cli", ct));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            TrayDiagnostics.Write("command pipe listener could not start: " + exception.Message);
        }
    }

    private void StopCommandPipeServer()
    {
        var pipe = Interlocked.Exchange(ref commandPipe, null);
        pipe?.Dispose();
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();

        var settings = new ToolStripMenuItem("Settings...", null, (_, _) => ShowSettings());
        var restore = new ToolStripMenuItem("End Lockdown / Restore all", null, (_, _) => BeginRestoreAll());
        var reload = new ToolStripMenuItem("Reload config", null, (_, _) => ReloadConfiguration());
        var openConfig = new ToolStripMenuItem("Open config", null, (_, _) => OpenConfigFile());
        var restoreDefaults = new ToolStripMenuItem(
            "Restore default config...",
            null,
            (_, _) => RestoreDefaultConfig());
        var openLogs = new ToolStripMenuItem("Open logs", null, (_, _) => OpenLogFolder());
        var exit = new ToolStripMenuItem("Exit", null, (_, _) => RequestExit());

        menu.Items.AddRange(new ToolStripItem[]
        {
            statusItem,
            new ToolStripSeparator(),
            settings,
            restore,
            profilesMenuItem,
            timedCutMenuItem,
            shareMirrorMenuItem,
            quickBarMenuItem,
            reload,
            openConfig,
            restoreDefaults,
            openLogs,
            new ToolStripSeparator(),
            exit,
        });

        return menu;
    }

    private void UpdateStatus()
    {
        var snapshot = host.Snapshot();
        statusItem.Text = TrayStatus.Describe(snapshot);
        icon.Text = TrayStatus.Tooltip(snapshot);
        shareMirrorMenuItem.Text = host.IsShareMirrorOpen ? "Close Share Mirror" : "Open Share Mirror";
        var quickBarOpen = quickBarForm is { IsDisposed: false, Visible: true };
        quickBarMenuItem.Text = quickBarOpen ? "Hide Quick Bar" : "Show Quick Bar";
        if (quickBarForm is { IsDisposed: false } activeQuickBar)
        {
            activeQuickBar.RefreshStatus();
        }

        var anyCut = AppIcons.HasActiveCut(
            host.StatusTracker.GetSnapshot(),
            host.IsPrivacyCurtainActive,
            snapshot.PersistedFamilies is { Count: > 0 });
        if (anyCut != showingCutIcon)
        {
            showingCutIcon = anyCut;
            icon.Icon = anyCut ? cutIcon : idleIcon;
        }

        RebuildProfilesMenu();
        UpdateTimedCutMenu();
    }

    private void RebuildProfilesMenu()
    {
        var oldItems = new ToolStripItem[profilesMenuItem.DropDownItems.Count];
        profilesMenuItem.DropDownItems.CopyTo(oldItems, 0);
        profilesMenuItem.DropDownItems.Clear();
        foreach (var old in oldItems)
        {
            old.Dispose();
        }

        var profiles = host.Config?.GetProfiles() ?? Array.Empty<ConfigProfile>();
        if (profiles.Count == 0)
        {
            profilesMenuItem.Visible = false;
            return;
        }

        foreach (var profile in profiles)
        {
            var profileId = profile.Id;
            var profileName = string.IsNullOrWhiteSpace(profile.Name) ? profileId : profile.Name;
            var item = new ToolStripMenuItem($"{profileName} ({profileId})");
            item.Click += (_, _) => BeginRunProfile(profileId, profileName);
            profilesMenuItem.DropDownItems.Add(item);
        }

        profilesMenuItem.Visible = true;
    }

    private async void BeginRunProfile(string profileId, string profileName)
    {
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var result = await host.RunActionAsync(profileId, "tray", budget.Token);
            if (result.Status == ActionStatus.Failed)
            {
                notifier.Show(
                    $"Device Control - {profileName}",
                    result.Message ?? $"Profile '{profileName}' failed.");
            }
        }
        catch (Exception exception)
        {
            TrayDiagnostics.Write(
                $"profile '{profileId}' execution failed: " + exception.GetType().Name + ": " + exception.Message);
            notifier.Show(
                $"Device Control - {profileName}",
                "Profile failed: " + exception.Message);
        }
    }

    private void OnStatusChanged(ActionStatusSnapshot _) => MarshalStatusRefresh();

    private void OnPrivacyCurtainChanged(bool _) => MarshalStatusRefresh();

    private void OnShareMirrorChanged(bool _) => MarshalStatusRefresh();

    private void ToggleShareMirror()
    {
        try
        {
            if (Volatile.Read(ref shuttingDown) != 0)
            {
                return;
            }

            _ = host.ToggleShareMirror();
        }
        catch (Exception exception)
        {
            TrayDiagnostics.Write(
                "share mirror toggle failed: " + exception.GetType().Name + ": " + exception.Message);
            notifier.Show(
                "Device Control - Share Mirror",
                "Could not toggle Share Mirror: " + exception.Message);
        }
    }

    private void OnPersistedStateChanged() => MarshalStatusRefresh();

    private void OnTimedRestoresChanged() => MarshalStatusRefresh();

    private ToolStripMenuItem BuildTimedCutMenu(
        out ToolStripSeparator separator,
        out ToolStripMenuItem cancelItem)
    {
        var root = new ToolStripMenuItem("Timed Cut")
        {
            Name = "timedCutMenuItem",
        };

        root.DropDownItems.Add(BuildTimedCutTarget("Mute Mic", "mic", "mic.off", "mic.on", "Mic"));
        root.DropDownItems.Add(BuildTimedCutTarget("Disable Camera", "camera", "camera.off", "camera.on", "Camera"));
        root.DropDownItems.Add(BuildTimedCutTarget("Privacy Curtain", "screen", "screen.on", "screen.off", "Curtain"));

        separator = new ToolStripSeparator { Visible = false };
        cancelItem = new ToolStripMenuItem("Cancel Timed Restores", null, (_, _) => host.CancelAllTimedRestores())
        {
            Name = "cancelTimedRestoresMenuItem",
            Visible = false,
        };

        root.DropDownItems.Add(separator);
        root.DropDownItems.Add(cancelItem);
        root.DropDownOpening += (_, _) => UpdateTimedCutMenu();
        return root;
    }

    private ToolStripMenuItem BuildTimedCutTarget(
        string title,
        string key,
        string cutActionId,
        string restoreActionId,
        string label)
    {
        var parent = new ToolStripMenuItem(title);
        foreach (var minutes in new[] { 5, 15, 30 })
        {
            var duration = TimeSpan.FromMinutes(minutes);
            parent.DropDownItems.Add(new ToolStripMenuItem(
                $"{minutes} minutes",
                null,
                (_, _) => BeginTimedCut(key, cutActionId, restoreActionId, label, duration)));
        }

        return parent;
    }

    private void UpdateTimedCutMenu()
    {
        var active = host.GetActiveTimedRestores();
        if (active.Count == 0)
        {
            timedCutSeparator.Visible = false;
            cancelTimedRestoresItem.Visible = false;
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var summary = string.Join(", ", active.Select(entry =>
        {
            var mins = Math.Max(1, (int)Math.Ceiling((entry.ExpiresAt - now).TotalMinutes));
            return $"{entry.Label} ~{mins}m";
        }));
        cancelTimedRestoresItem.Text = $"Cancel Timed Restores ({summary})";
        timedCutSeparator.Visible = true;
        cancelTimedRestoresItem.Visible = true;
    }

    private async void BeginTimedCut(
        string key,
        string cutActionId,
        string restoreActionId,
        string label,
        TimeSpan duration)
    {
        try
        {
            if (Volatile.Read(ref shuttingDown) != 0)
            {
                return;
            }

            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            await host.RunTimedCutAsync(key, cutActionId, restoreActionId, label, duration, budget.Token);
        }
        catch (Exception exception)
        {
            TrayDiagnostics.Write(
                $"timed cut failed ({cutActionId}): {exception.GetType().Name}: {exception.Message}");
            notifier.Show("Device Control", $"Could not start timed cut: {exception.Message}");
        }
    }

    private void ToggleQuickBar()
    {
        if (Volatile.Read(ref shuttingDown) != 0)
        {
            return;
        }

        if (quickBarForm is { IsDisposed: false } existing)
        {
            lastQuickBarLocation = existing.Location;
            existing.Close();
            return;
        }

        var theme = UiThemeStore.LoadOrDefault(AppPaths.DefaultThemePath).Theme;
        var form = new QuickToggleOverlayForm(
            host.StatusTracker,
            actionId => host.RunActionAsync(actionId, "quickbar"),
            async () =>
            {
                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(35));
                await host.RestoreAllAsync(budget.Token);
            },
            () => host.IsPrivacyCurtainActive,
            theme,
            lastQuickBarLocation);

        form.FormClosed += OnQuickBarFormClosed;
        quickBarForm = form;
        form.Show();
        UpdateStatus();
    }

    private void OnQuickBarFormClosed(object? sender, FormClosedEventArgs e)
    {
        if (sender is not QuickToggleOverlayForm closedForm)
        {
            return;
        }

        closedForm.FormClosed -= OnQuickBarFormClosed;
        if (!closedForm.IsDisposed)
        {
            lastQuickBarLocation = closedForm.Location;
            closedForm.Dispose();
        }

        if (ReferenceEquals(quickBarForm, closedForm))
        {
            quickBarForm = null;
        }

        RefreshStatusSafe();
    }

    private void MarshalStatusRefresh()
    {
        if (Volatile.Read(ref shuttingDown) != 0)
        {
            return;
        }

        if (marshaller.IsHandleCreated && marshaller.InvokeRequired)
        {
            try
            {
                marshaller.BeginInvoke((MethodInvoker)RefreshStatusSafe);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                // Marshaller was torn down during exit.
            }

            return;
        }

        RefreshStatusSafe();
    }

    private void RefreshStatusSafe()
    {
        if (Volatile.Read(ref shuttingDown) != 0)
        {
            return;
        }

        try
        {
            UpdateStatus();
        }
        catch (ObjectDisposedException)
        {
            // Tray UI was disposed during shutdown.
        }
    }

    private async void BeginRestoreAll()
    {
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var outcome = await host.RestoreAllAsync(budget.Token);
            notifier.Show("Device Control - restore", outcome.Describe());
        }
        catch (Exception exception)
        {
            TrayDiagnostics.Write(
                "manual restore failed: " + exception.GetType().Name + ": " + exception.Message);
            notifier.Show(
                "Device Control - restore",
                "Restore failed: " + exception.GetType().Name + ": " + exception.Message);
        }
    }

    private void ReloadConfiguration() =>
        ExecuteConfigReload(() => host.Reload(), "Reload");

    private void RestoreDefaultConfig()
    {
        var answer = MessageBox.Show(
            "Replace the config at:" + Environment.NewLine
                + host.ConfigPath + Environment.NewLine + Environment.NewLine
                + "with the built-in default? The current file is kept as a timestamped backup "
                + "in the same folder.",
            "Restore default config",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        if (answer != DialogResult.Yes)
        {
            return;
        }

        ExecuteConfigReload(() => host.RestoreDefaultConfig(), "Restore");
    }

    private void ExecuteConfigReload(Func<ConfigReloadResult> action, string operationName)
    {
        ConfigReloadResult? result = null;
        try
        {
            result = action();
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        catch (Exception exception)
        {
            notifier.Show("Device Control", $"{operationName} failed: " + exception.Message);
        }

        if (result is { Success: true }
            && settingsForm is { IsDisposed: false } openForm
            && !openForm.Controller.HasUnsavedChanges)
        {
            openForm.ReloadFromHost();
        }

        UpdateStatus();
    }

    private void OpenConfigFile()
    {
        try
        {
            var bootstrap = ConfigBootstrapper.EnsureFileExists(host.ConfigPath);
            if (!bootstrap.HasFile)
            {
                notifier.Show(
                    "Device Control",
                    "The config file could not be created: " + DescribeErrors(bootstrap.Errors));
                return;
            }

            OpenWithShell(host.ConfigPath);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException)
        {
            notifier.Show("Device Control", "Could not open the config file: " + exception.Message);
        }
    }

    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDirectory);
            OpenWithShell(AppPaths.LogDirectory);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            notifier.Show("Device Control", "Could not open the log folder: " + exception.Message);
        }
    }

    private static void OpenWithShell(string path)
    {
        // Tray UI only: no shell string is built and no arguments are passed.
        using var _ = Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
        });
    }

    private void OnTrayDoubleClick(object? sender, EventArgs e) => ShowSettings();

    private void OnSettingsStateChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref shuttingDown) != 0)
        {
            return;
        }

        if (marshaller.IsHandleCreated && marshaller.InvokeRequired)
        {
            try
            {
                marshaller.BeginInvoke((MethodInvoker)RefreshSettingsAndQuickBarSafe);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                // Marshaller was torn down during exit.
            }

            return;
        }

        RefreshSettingsAndQuickBarSafe();
    }

    private void RefreshSettingsAndQuickBarSafe()
    {
        RefreshStatusSafe();
        if (Volatile.Read(ref shuttingDown) == 0 && quickBarForm is { IsDisposed: false } bar)
        {
            bar.ApplyTheme(UiThemeStore.LoadOrDefault(AppPaths.DefaultThemePath).Theme);
        }
    }

    private void OnSettingsFormClosed(object? sender, FormClosedEventArgs e)
    {
        if (sender is not SettingsForm closedForm)
        {
            return;
        }

        DetachSettingsFormHandlers(closedForm);

        if (ReferenceEquals(settingsForm, closedForm))
        {
            settingsForm = null;
        }

        if (!closedForm.IsDisposed && !closedForm.Disposing)
        {
            try
            {
                closedForm.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed while closing.
            }
        }

        RefreshStatusSafe();
    }

    private void DetachSettingsFormHandlers(SettingsForm form)
    {
        form.FormClosed -= OnSettingsFormClosed;
        try
        {
            form.Controller.StateChanged -= OnSettingsStateChanged;
        }
        catch (ObjectDisposedException)
        {
            // Controller was already disposed.
        }
    }

    private void RegisterShutdownSteps()
    {
        shutdown.Add(() =>
        {
            Interlocked.Exchange(ref shuttingDown, 1);
            host.StatusTracker.Changed -= OnStatusChanged;
            host.PrivacyCurtainChanged -= OnPrivacyCurtainChanged;
            host.ShareMirrorChanged -= OnShareMirrorChanged;
            host.PersistedStateChanged -= OnPersistedStateChanged;
            host.TimedRestoresChanged -= OnTimedRestoresChanged;
        });
        shutdown.Add(() => Application.Idle -= OnFirstIdle);
        shutdown.Add(StopCommandPipeServer);
        shutdown.Add(UnregisterInstanceSignals);
        shutdown.Add(CloseSettingsFormOnShutdown);
        shutdown.Add(CloseQuickBarOnShutdown);
        shutdown.Add(() => icon.Visible = false);
        shutdown.Add(() => notifier.Detach());
        shutdown.Add(() => icon.Dispose());
        shutdown.Add(() => idleIcon.Dispose());
        shutdown.Add(() => cutIcon.Dispose());
        shutdown.Add(() => balloonIcon.Dispose());
        shutdown.Add(() => host.Shutdown());
        shutdown.Add(DisposeMarshaller);
        shutdown.Add(() => TrayDiagnostics.Write("shutdown complete"));
    }

    private void CloseSettingsFormOnShutdown()
    {
        var form = Interlocked.Exchange(ref settingsForm, null);
        if (form is null)
        {
            return;
        }

        DetachSettingsFormHandlers(form);

        if (!form.IsDisposed && !form.Disposing && form.IsHandleCreated && form.InvokeRequired)
        {
            try
            {
                form.Invoke((MethodInvoker)(() => ForceCloseAndDisposeForm(form)));
                return;
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
            {
                // Form handle was torn down or the UI thread already exited; fall through to guarded cleanup.
            }
        }

        ForceCloseAndDisposeForm(form);
    }

    private void CloseQuickBarOnShutdown()
    {
        var bar = Interlocked.Exchange(ref quickBarForm, null);
        if (bar is null)
        {
            return;
        }

        bar.FormClosed -= OnQuickBarFormClosed;
        if (!bar.IsDisposed && !bar.Disposing && bar.IsHandleCreated && bar.InvokeRequired)
        {
            try
            {
                bar.Invoke((MethodInvoker)(() => bar.Dispose()));
                return;
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
            {
            }
        }

        try
        {
            if (!bar.IsDisposed && !bar.Disposing)
            {
                bar.Dispose();
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private static void ForceCloseAndDisposeForm(SettingsForm form)
    {
        try
        {
            if (!form.IsDisposed && !form.Disposing)
            {
                form.ForceCloseWithoutPrompt();
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // Settings form was already disposed or accessed across threads during shutdown.
        }

        try
        {
            if (!form.IsDisposed && !form.Disposing)
            {
                form.Dispose();
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // Settings form was already disposed by ForceCloseWithoutPrompt or teardown.
        }
    }

    private void UnregisterInstanceSignals()
    {
        var activation = Interlocked.Exchange(ref activationWait, null);
        activation?.Unregister(null);

        var shutdownSignal = Interlocked.Exchange(ref shutdownWait, null);
        shutdownSignal?.Unregister(null);
    }

    private void DisposeMarshaller()
    {
        if (!marshaller.IsDisposed)
        {
            marshaller.Dispose();
        }
    }

    private static string ResolveConfigPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            return path;
        }
    }

    private static string DescribeErrors(IReadOnlyList<DeviceControl.Core.Config.ConfigError> errors) =>
        errors.Count == 0
            ? "no details available"
            : string.Join("; ", errors.Take(3).Select(error => error.ToString()));
}
