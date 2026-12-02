using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class HandlerProviderDiscoveryTests
{
    [Fact]
    public void AProviderThatThrowsDuringConstructionIsSkippedAndLogged()
    {
        var diagnostics = new RecordingDiagnostics();

        var providers = HandlerProviderDiscovery.Discover(
            typeof(HandlerProviderDiscoveryTests).Assembly,
            diagnostics.Write);

        Assert.Contains(providers, provider => provider is GoodDiscoveryProvider);
        Assert.DoesNotContain(providers, provider => provider is ThrowingDiscoveryProvider);
        Assert.Contains(nameof(ThrowingDiscoveryProvider), diagnostics.AllText, StringComparison.Ordinal);

        var registry = new ActionHandlerRegistry();
        var good = Assert.Single(providers.OfType<GoodDiscoveryProvider>());
        good.RegisterHandlers(registry, new ConfigDocument());

        Assert.True(registry.TryResolve("discovery.good", out var handler));
        Assert.Equal("test", handler!.Mechanism);
    }
}

public sealed class ThrowingDiscoveryProvider : IActionHandlerProvider
{
    public ThrowingDiscoveryProvider() =>
        throw new InvalidOperationException("this provider cannot be constructed");

    public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config) =>
        throw new InvalidOperationException("unreachable");
}

public sealed class GoodDiscoveryProvider : IActionHandlerProvider
{
    public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config) =>
        registry.Register("discovery.good", new RecordingActionHandler(ActionHandlerResult.Ok("ok")));
}
