using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

/// <summary>
/// F5: discovery isolates every provider, not only a missing type, so one broken constructor
/// cannot take startup down.
/// </summary>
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

/// <summary>A provider whose constructor always fails.</summary>
public sealed class ThrowingDiscoveryProvider : IActionHandlerProvider
{
    /// <summary>Always throws, which discovery must isolate.</summary>
    public ThrowingDiscoveryProvider() =>
        throw new InvalidOperationException("this provider cannot be constructed");

    /// <inheritdoc />
    public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config) =>
        throw new InvalidOperationException("unreachable");
}

/// <summary>A healthy provider that registers one known action.</summary>
public sealed class GoodDiscoveryProvider : IActionHandlerProvider
{
    /// <inheritdoc />
    public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config) =>
        registry.Register("discovery.good", new RecordingActionHandler(ActionHandlerResult.Ok("ok")));
}
