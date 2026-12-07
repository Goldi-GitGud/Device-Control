using DeviceControl.App.Windows.Actions.Audio;
using DeviceControl.App.Windows.Actions.Bluetooth;
using DeviceControl.App.Windows.Actions.Launch;
using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.App.Windows.Actions.Obs;
using DeviceControl.App.Windows.Actions.Screen;
using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows.Startup;

public static class DefaultHandlerProviders
{
    public static IReadOnlyList<IActionHandlerProvider> Create() =>
    [
        new AudioActionHandlerProvider(),
        new BluetoothActionHandlerProvider(),
        new LaunchActionHandlerProvider(),
        new MicActionHandlerProvider(),
        new ObsPrivacyActionHandlerProvider(),
        new PrivacyCurtainActionHandlerProvider(),
    ];
}
