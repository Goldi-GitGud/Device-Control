using DeviceControl.App.Windows.Actions.Audio;
using DeviceControl.App.Windows.Actions.Launch;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.LaunchAudio;

/// <summary>
/// The M1-6 registration seam: discovery must find both providers and each must register its
/// own action type under the configured action id.
/// </summary>
public sealed class ActionProviderRegistrationTests
{
    [Fact]
    public void Discovery_FindsBothLaunchAndAudioProviders()
    {
        var providers = HandlerProviderDiscovery.Discover(typeof(AppHost).Assembly);

        Assert.Contains(providers, provider => provider is LaunchActionHandlerProvider);
        Assert.Contains(providers, provider => provider is AudioActionHandlerProvider);
    }

    [Fact]
    public void LaunchProvider_RegistersOnlyLaunchActions()
    {
        var registry = new ActionHandlerRegistry();

        new LaunchActionHandlerProvider().RegisterHandlers(registry, BuildConfig());

        var handler = Resolve(registry, "launch.tool");
        Assert.IsType<LaunchActionHandler>(handler);
        Assert.Equal("launch", handler.Mechanism);
        Assert.False(registry.TryResolve("audio.ding", out _));
    }

    [Fact]
    public void AudioProvider_RegistersOnlyAudioActions()
    {
        var registry = new ActionHandlerRegistry();

        new AudioActionHandlerProvider().RegisterHandlers(registry, BuildConfig());

        var handler = Resolve(registry, "audio.ding");
        Assert.IsType<AudioActionHandler>(handler);
        Assert.Equal("sound", handler.Mechanism);
        Assert.False(registry.TryResolve("launch.tool", out _));
    }

    [Fact]
    public void DiscoveredProviders_RegisterBothConfiguredActions()
    {
        var registry = new ActionHandlerRegistry();
        var config = BuildConfig();

        foreach (var provider in HandlerProviderDiscovery.Discover(typeof(AppHost).Assembly))
        {
            provider.RegisterHandlers(registry, config);
        }

        Assert.Equal("launch", Resolve(registry, "launch.tool").Mechanism);
        Assert.Equal("sound", Resolve(registry, "audio.ding").Mechanism);
    }

    [Fact]
    public void Provider_WithNoMatchingActions_RegistersNothing()
    {
        var registry = new ActionHandlerRegistry();
        var config = new ConfigDocument
        {
            Actions = new[]
            {
                new ConfigAction
                {
                    Id = "mic.off",
                    Type = ConfigActionType.Device,
                },
            },
        };

        new LaunchActionHandlerProvider().RegisterHandlers(registry, config);
        new AudioActionHandlerProvider().RegisterHandlers(registry, config);

        Assert.Equal(0, registry.Count);
    }

    private static ConfigDocument BuildConfig() => new()
    {
        Actions = new[]
        {
            new ConfigAction
            {
                Id = "launch.tool",
                Type = ConfigActionType.Launch,
                Executable = @"C:\Windows\System32\notepad.exe",
            },
            new ConfigAction
            {
                Id = "audio.ding",
                Type = ConfigActionType.Audio,
                File = @"C:\Windows\Media\notify.wav",
            },
        },
    };

    private static IActionHandler Resolve(ActionHandlerRegistry registry, string actionId)
    {
        Assert.True(registry.TryResolve(actionId, out var handler));
        return handler!;
    }
}
