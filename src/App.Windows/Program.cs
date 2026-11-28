using System.Windows.Forms;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows;

/// <summary>
/// Application entry point and composition root.
/// <para>
/// Order matters: the single-instance guard runs before any UI, then the tray context is
/// built, then the WinForms message loop runs. Every failure path notifies (or records a
/// diagnostic) and exits instead of hanging.
/// </para>
/// </summary>
internal static class Program
{
    /// <summary>How long <c>--shutdown</c> waits for the running instance to release its guard.</summary>
    internal static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long <c>--restore</c> may spend connecting and restoring. A restore pass can take
    /// longer than an ordinary request, so this is a little above the restore request budget.
    /// </summary>
    internal static readonly TimeSpan RestoreWait = TimeSpan.FromSeconds(35);

    [STAThread]
    private static int Main(string[] args)
    {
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

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        TrayApplicationContext? context = null;
        try
        {
            // M1-6 (and later) contribute handlers by implementing IActionHandlerProvider;
            // discovery means no edit to this file is needed for new actions.
            var providers = HandlerProviderDiscovery.Discover(
                typeof(Program).Assembly,
                TrayDiagnostics.Write);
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

    /// <summary>
    /// Runs one manual restore through the service and maps the honest outcome to an exit code.
    /// </summary>
    /// <remarks>
    /// Exit codes: 0 when everything was restored, 1 when the service answered but something was
    /// skipped, failed, or left recorded, 2 when the service could not be reached. Never creates a
    /// tray and never throws.
    /// </remarks>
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

    /// <summary>
    /// Signals the running instance to shut down and waits (bounded by
    /// <paramref name="timeout"/>) until its single-instance mutex is gone, so a start that
    /// follows this call cannot race the dying instance.
    /// </summary>
    /// <remarks>
    /// Exit codes: 0 when the instance was signalled and released its guard in time, 1 when
    /// the wait timed out, 2 when no running instance was listening (nothing to wait for).
    /// Never creates a tray and never throws.
    /// </remarks>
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
}
