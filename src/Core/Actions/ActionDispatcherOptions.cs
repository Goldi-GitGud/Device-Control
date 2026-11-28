namespace DeviceControl.Core.Actions;

/// <summary>
/// Dispatcher limits and defaults from the project plan.
/// </summary>
public sealed record ActionDispatcherOptions
{
    /// <summary>
    /// Timeout for mechanisms that are not device-layer actions. Defaults to 10 seconds.
    /// </summary>
    public TimeSpan DefaultTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Timeout for L2 device actions. Defaults to 10 seconds.
    /// </summary>
    public TimeSpan L2Timeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Timeout budget for a whole panic-all composite. Defaults to 15 seconds.
    /// The dispatcher does not apply this automatically; a composite caller passes it as
    /// <see cref="ActionRequest.Timeout"/> on the panic request.
    /// </summary>
    public TimeSpan PanicTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Repeat guard window per action id. Defaults to 300 milliseconds. Zero disables the guard.
    /// </summary>
    public TimeSpan RepeatGuardWindow { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// Selects the default per-request timeout for a layer. L2 device actions use
    /// <see cref="L2Timeout"/>; every other layer uses <see cref="DefaultTimeout"/>.
    /// </summary>
    public TimeSpan TimeoutFor(ActionLayer layer)
        => layer == ActionLayer.L2Device ? L2Timeout : DefaultTimeout;
}
