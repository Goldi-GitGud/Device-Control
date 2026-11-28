using DeviceControl.Service.Windows.Hosting;
using DeviceControl.Service.Windows.Logging;

namespace DeviceControl.Service.Windows;

/// <summary>
/// Process entry point. All hosting decisions live in <see cref="ServiceHost"/>: this file
/// only resolves the frozen per-machine paths and runs the host.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        _ = args;
        var paths = ServicePaths.ForProgramData();
        return new ServiceHost(paths, ServiceHostOptions.Default).Run();
    }
}
