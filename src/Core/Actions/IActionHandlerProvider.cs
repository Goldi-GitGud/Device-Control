using DeviceControl.Core.Models;

namespace DeviceControl.Core.Actions;

/// <summary>
/// Contributes action handlers for a configuration.
/// <para>
/// This is the M1-6 seam: add a public parameterless implementation of this interface
/// anywhere in an application assembly (for example
/// <c>Actions/Launch/LaunchActionHandlerProvider</c>) and it is discovered at startup.
/// No edit to the host or the entry point is needed.
/// </para>
/// <para>
/// Implementations must be deterministic and must not throw for a valid configuration;
/// a throwing provider is isolated and skipped. The configuration passed in is the
/// freshly loaded document, so handlers for launch/audio actions can be built from the
/// declared <c>actions</c> entries.
/// </para>
/// <para>
/// The interface lives in <c>DeviceControl.Core</c> (owner decision 6) so the service can
/// resolve handlers through the same discovery and registry as the app.
/// </para>
/// </summary>
public interface IActionHandlerProvider
{
    /// <summary>Registers handlers for the actions this provider supports.</summary>
    void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config);
}
