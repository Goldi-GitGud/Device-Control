using DeviceControl.Core.State;

namespace DeviceControl.Service.Windows.Recovery;

public static class WindowsRestorerRegistry
{
    public static RestorerRegistry CreateDefault()
    {
        var registry = new RestorerRegistry();
        registry.Register(new MicMechanismRestorer());
        registry.Register(new BluetoothMechanismRestorer());
        return registry;
    }
}
