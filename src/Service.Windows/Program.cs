using DeviceControl.Service.Windows.Hosting;
using DeviceControl.Service.Windows.Logging;

namespace DeviceControl.Service.Windows;

internal static class Program
{
    private static int Main(string[] args)
    {
        _ = args;
        var paths = ServicePaths.ForProgramData();
        return new ServiceHost(paths, ServiceHostOptions.Default).Run();
    }
}
