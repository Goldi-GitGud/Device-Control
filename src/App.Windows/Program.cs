using System.Windows.Forms;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;

namespace DeviceControl.App.Windows;

internal static class Program
{
    internal static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(5);

    internal static readonly TimeSpan RestoreWait = TimeSpan.FromSeconds(35);

    internal static readonly TimeSpan RunActionWait = TimeSpan.FromSeconds(15);

    [STAThread]
    private static int Main(string[] args)
    {
        if (CommandLineOptions.HasPortableFlag(args) || AppPaths.HasPortableMarker(AppContext.BaseDirectory))
        {
            AppPaths.EnablePortableMode(AppContext.BaseDirectory);
        }

        var options = CommandLineOptions.Parse(args);

        // "--shutdown" asks a running instance to exit cleanly; it never creates a tray.
        // Exit codes: 0 = clean shutdown, 1 = the instance did not exit in time,
        // 2 = no running instance was listening.
        if (options.ShutdownRequested)
        {
            using var shutdownRequest = new SingleInstanceGuard();
            return RequestShutdown(shutdownRequest, ShutdownWait);
        }

        // "--restore" asks the service to put everything back. It never creates a tray and
        // never takes the instance guard, so it can run while the app is open.
        // Exit codes: 0 = fully restored, 1 = answered but incomplete, 2 = unavailable.
        if (options.RestoreRequested)
        {
            return RequestRestore(RestoreWait);
        }

        if (options.Error is not null && options.Error.StartsWith("--run", StringComparison.Ordinal))
        {
            TrayDiagnostics.Write("command line error: " + options.Error);
            return 1;
        }

        // "--run <action>" asks a running tray instance to execute a configured action or profile.
        // Exit codes: 0 = succeeded, 1 = failed/partial/invalid, 2 = tray not running or timed out.
        if (options.HasRunAction)
        {
            return RequestRunAction(AppPaths.SingleInstanceCommandPipeName, options.RunActionId!, RunActionWait);
        }

        var guard = new SingleInstanceGuard();
        if (!guard.TryAcquire())
        {
            // Second start: tell the running instance and leave without touching the tray.
            using (var signal = new SingleInstanceGuard())
            {
                signal.SignalRunningInstance();
            }

            guard.Dispose();
            return 0;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        TrayApplicationContext? context = null;
        try
        {
            var providers = DefaultHandlerProviders.Create();
            context = new TrayApplicationContext(options, guard, providers);

            Application.ThreadException += (_, eventArgs) => context?.ReportFatal("UI thread", eventArgs.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
                context?.ReportFatal("background", eventArgs.ExceptionObject as Exception);

            Application.Run(context);
            return 0;
        }
        catch (Exception exception)
        {
            TrayDiagnostics.Write("fatal startup error: " + exception);
            context?.ReportFatal("startup", exception);
            return 1;
        }
        finally
        {
            context?.Dispose();
            guard.Dispose();
        }
    }

    internal static int RequestRestore(TimeSpan timeout)
    {
        try
        {
            using var budget = new CancellationTokenSource(timeout);
            var outcome = RestoreCommand
                .RunAsync(IpcClientOptions.Default, budget.Token)
                .AsTask()
                .GetAwaiter()
                .GetResult();

            TrayDiagnostics.Write("restore requested from the command line: " + outcome.Describe());

            if (outcome.CompletedFully)
            {
                return 0;
            }

            return outcome.Answered ? 1 : 2;
        }
        catch (OperationCanceledException)
        {
            TrayDiagnostics.Write(
                "restore request timed out after " + timeout.TotalSeconds.ToString("0") + "s.");
            return 2;
        }
        catch (Exception exception)
        {
            TrayDiagnostics.Write(
                "restore request failed: " + exception.GetType().Name + ": " + exception.Message);
            return 1;
        }
    }

    internal static int RequestShutdown(SingleInstanceGuard guard, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(guard);

        try
        {
            if (!guard.SignalShutdown())
            {
                return 2;
            }

            return guard.WaitUntilReleased(timeout) ? 0 : 1;
        }
        catch (ObjectDisposedException)
        {
            return 2;
        }
        catch (Exception exception)
        {
            TrayDiagnostics.Write("shutdown request failed: " + exception.GetType().Name + ": " + exception.Message);
            return 1;
        }
    }

    internal static int RequestRunAction(string pipeName, string actionId, TimeSpan timeout)
    {
        try
        {
            var outcome = AppCommandPipe
                .SendAsync(pipeName, actionId, timeout)
                .GetAwaiter()
                .GetResult();

            TrayDiagnostics.Write($"run action '{actionId}' from the command line: exit={outcome.ExitCode}; {outcome.Message}");
            return outcome.ExitCode;
        }
        catch (Exception exception)
        {
            TrayDiagnostics.Write($"run action '{actionId}' failed: {exception.GetType().Name}: {exception.Message}");
            return 1;
        }
    }
}
