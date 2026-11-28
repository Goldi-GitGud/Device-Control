namespace DeviceControl.Service.Windows.Recovery;

/// <summary>
/// Timing and retry policy for the recovery coordinator.
/// </summary>
/// <remarks>
/// The defaults are the <c>PLAN</c> §8 values: the app proves it is alive every 10 s, a missing
/// heartbeat is a crash after 60 s, and a service that starts at boot gives the app 120 s to
/// connect before it restores changes the app may still own. Every value is overridable so a
/// test can prove the three paths without waiting two minutes.
/// </remarks>
public sealed class RecoveryOptions
{
    /// <summary>Production policy.</summary>
    public static RecoveryOptions Default { get; } = new();

    /// <summary>How long a recorded change may outlive the last proof that the app is alive.</summary>
    public TimeSpan WatchdogTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long a service that has just started waits for the app before treating a recorded
    /// change as abandoned. It applies until the first heartbeat; after that the watchdog
    /// timeout is the whole rule.
    /// </summary>
    public TimeSpan BootGrace { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>How often the background loop asks <see cref="RecoveryCoordinator"/> to evaluate.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Minimum gap between restore attempts that left entries behind. A restorer that keeps
    /// failing must not be retried on every poll, and a skipped mechanism must not fill the log.
    /// </summary>
    public TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Clock seam for deterministic tests.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}
