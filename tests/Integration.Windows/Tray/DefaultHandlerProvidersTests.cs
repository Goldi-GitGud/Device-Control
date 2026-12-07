using DeviceControl.App.Windows.Actions.Audio;
using DeviceControl.App.Windows.Actions.Bluetooth;
using DeviceControl.App.Windows.Actions.Launch;
using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.App.Windows.Actions.Obs;
using DeviceControl.App.Windows.Actions.Screen;
using DeviceControl.App.Windows.Startup;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class DefaultHandlerProvidersTests
{
    [Fact]
    public void Create_ReturnsAllSixBuiltInHandlerProviders()
    {
        var providers = DefaultHandlerProviders.Create();
        try
        {
            Assert.Equal(6, providers.Count);
            Assert.Equal(6, providers.Select(p => p.GetType()).Distinct().Count());
            Assert.Contains(providers, p => p is AudioActionHandlerProvider);
            Assert.Contains(providers, p => p is BluetoothActionHandlerProvider);
            Assert.Contains(providers, p => p is LaunchActionHandlerProvider);
            Assert.Contains(providers, p => p is MicActionHandlerProvider);
            Assert.Contains(providers, p => p is ObsPrivacyActionHandlerProvider);
            Assert.Contains(providers, p => p is PrivacyCurtainActionHandlerProvider);
        }
        finally
        {
            foreach (var provider in providers)
            {
                (provider as IDisposable)?.Dispose();
            }
        }
    }
}
