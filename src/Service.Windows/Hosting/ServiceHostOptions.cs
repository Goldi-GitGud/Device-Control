namespace DeviceControl.Service.Windows.Hosting;

/// <summary>
/// Bounds and wait hints used by <see cref="ServiceHost"/>.
/// </summary>
/// <remarks>
/// The defaults are deliberately conservative: a worker gets 30 s to become ready and 10 s
/// to release resources. The SCM wait hint is 30 s in both pending states, which is the
/// value the service reports in <c>SERVICE_STATUS</c>.
/// </remarks>
public sealed class ServiceHostOptions
{
    /// <summary>Default options.</summary>
    public static ServiceHostOptions Default { get; } = new();

    /// <summary>Hard limit for one worker's <see cref="IServiceWorker.StartAsync"/> call.</summary>
    public TimeSpan WorkerStartTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Hard limit for one worker's <see cref="IServiceWorker.StopAsync"/> call.</summary>
    public TimeSpan WorkerStopTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Wait hint reported while the service is <c>START_PENDING</c>.</summary>
    public TimeSpan StartWaitHint { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Wait hint reported while the service is <c>STOP_PENDING</c>.</summary>
    public TimeSpan StopWaitHint { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Process exit codes and service-specific exit codes used by the host.
/// </summary>
/// <remarks>
/// A clean stop is 0. A failure after the handler is registered is also reported through
/// <c>SERVICE_STATUS.dwServiceSpecificExitCode</c> with <c>dwWin32ExitCode</c> set to
/// <c>ERROR_SERVICE_SPECIFIC_ERROR</c> (1066), so the SCM and <c>sc query</c> preserve the
/// reason instead of flattening every failure to 1066.
/// </remarks>
public static class ServiceExitCodes
{
    /// <summary>Clean stop, including a clean Ctrl+C stop in interactive mode.</summary>
    public const int Success = 0;

    /// <summary>An unexpected exception escaped the host.</summary>
    public const int Unhandled = 1;

    /// <summary><c>StartServiceCtrlDispatcherW</c> failed with an error other than 1063.</summary>
    public const int DispatcherFailed = 2;

    /// <summary><c>RegisterServiceCtrlHandlerExW</c> returned a null handle.</summary>
    public const int HandlerRegistrationFailed = 3;

    /// <summary>The worker set could not be started.</summary>
    public const int StartupFailed = 4;

    /// <summary>The service log could not be constructed.</summary>
    public const int LogInitializationFailed = 5;
}
