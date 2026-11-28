using System.Diagnostics;

namespace DeviceControl.App.Windows.Actions.Launch;

/// <summary>
/// Starts a process described by a fully built <see cref="ProcessStartInfo"/>.
/// </summary>
/// <remarks>
/// This is the test seam for <see cref="LaunchActionHandler"/>. The handler builds the start
/// information (argument list versus shell execute) and the launcher only performs the OS call,
/// so tests can assert the exact shape without starting a process.
/// </remarks>
public interface IProcessLauncher
{
    /// <summary>Starts <paramref name="startInfo"/> and reports what the OS returned.</summary>
    ProcessLaunchResult Start(ProcessStartInfo startInfo);
}
