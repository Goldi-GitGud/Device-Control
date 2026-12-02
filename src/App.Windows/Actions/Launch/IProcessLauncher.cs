using System.Diagnostics;

namespace DeviceControl.App.Windows.Actions.Launch;

public interface IProcessLauncher
{
    ProcessLaunchResult Start(ProcessStartInfo startInfo);
}
