using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Mic;

public sealed class MicActionHandlerProviderTests
{
    [Fact]
    public void DefaultProviders_IncludeTheMicProvider()
    {
        var providers = DefaultHandlerProviders.Create();
        try
        {
            Assert.Contains(providers, provider => provider is MicActionHandlerProvider);
        }
        finally
        {
            foreach (var provider in providers)
            {
                (provider as IDisposable)?.Dispose();
            }
        }
    }

    [Fact]
    public void RegisterHandlers_RegistersOffOnAndToggleWithOneHandler()
    {
        using var provider = new MicActionHandlerProvider();
        var registry = new ActionHandlerRegistry();

        provider.RegisterHandlers(registry, new ConfigDocument());

        Assert.Equal(3, registry.Count);
        Assert.True(registry.TryResolve(MicActionHandler.OffActionId, out var off));
        Assert.True(registry.TryResolve(MicActionHandler.OnActionId, out var on));
        Assert.True(registry.TryResolve(MicActionHandler.ToggleActionId, out var toggle));
        Assert.Same(off, on);
        Assert.Same(off, toggle);
        Assert.Equal(MicActionHandler.MechanismName, off.Mechanism);
    }

    [Fact]
    public void RegisterHandlers_CalledAgainForAReload_ReusesTheSameHandler()
    {
        using var provider = new MicActionHandlerProvider();
        var first = new ActionHandlerRegistry();
        var second = new ActionHandlerRegistry();

        provider.RegisterHandlers(first, new ConfigDocument());
        provider.RegisterHandlers(second, new ConfigDocument());

        Assert.True(first.TryResolve(MicActionHandler.OffActionId, out var firstHandler));
        Assert.True(second.TryResolve(MicActionHandler.OffActionId, out var secondHandler));
        Assert.Same(firstHandler, secondHandler);
    }

    [Fact]
    public void RegisterHandlers_RejectsANullRegistry()
    {
        using var provider = new MicActionHandlerProvider();

        Assert.Throws<ArgumentNullException>(
            () => provider.RegisterHandlers(null!, new ConfigDocument()));
    }
}
