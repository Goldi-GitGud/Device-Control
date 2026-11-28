using DeviceControl.Core.Actions;

namespace DeviceControl.Service.Windows.Actions;

/// <summary>
/// Executes the device actions that only session 0 can reach.
/// </summary>
/// <remarks>
/// <para>
/// The executor is the service's action registry: one implementation per device family, keyed by
/// the action id's family (<c>camera.off</c>, <c>wifi.toggle</c>, ...). Registering a family is a
/// new handler plus a switch arm, not a contract change; the IPC payload stays an id and a
/// trigger.
/// </para>
/// <para>
/// <b>Readback is the result.</b> An implementation must read the target back through the OS
/// and report that state. A process exit code, a command that did not throw, or the requested
/// state is not evidence that the device changed.
/// </para>
/// <para>
/// <b>Ordinary failures are results, not exceptions.</b> A refused disable, an absent camera, or
/// a command timeout returns <see cref="ActionStatus.Failed"/> with a message that names the
/// mechanism. The router maps an unexpected exception to <c>Internal</c>, which is a bug, not a
/// device condition.
/// </para>
/// <para>
/// <b>Recording is the executor's job.</b> Whatever the service changes must be written to the
/// recovery state file before the response is sent, so a crash immediately afterwards still
/// restores it. The app does not send a second <c>record</c> for the same device.
/// </para>
/// </remarks>
public interface IActionCommandExecutor
{
    /// <summary>
    /// True when this build has a handler for <paramref name="actionId"/>.
    /// </summary>
    /// <remarks>
    /// Must be side-effect free and must not touch hardware: the router calls it before
    /// executing so an id the service does not own is refused with <c>Unavailable</c> instead of
    /// being attempted.
    /// </remarks>
    bool CanExecute(string actionId);

    /// <summary>Executes one action and reports what was read back.</summary>
    /// <param name="command">The validated action, trigger, and caller.</param>
    /// <param name="cancellationToken">Request budget.</param>
    ValueTask<ActionCommandOutcome> ExecuteAsync(
        ActionCommand command,
        CancellationToken cancellationToken);
}
