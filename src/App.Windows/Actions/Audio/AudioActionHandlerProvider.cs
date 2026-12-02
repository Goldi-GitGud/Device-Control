using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Audio;

public sealed class AudioActionHandlerProvider : IActionHandlerProvider, IDisposable
{
    private readonly IAudioPlayer player;
    private readonly object playbackGate = new();
    private int disposed;

    public AudioActionHandlerProvider()
        : this(new HybridAudioPlayer())
    {
    }

    internal AudioActionHandlerProvider(IAudioPlayer player)
    {
        this.player = player ?? throw new ArgumentNullException(nameof(player));
    }

    public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(config);

        var audioActions = config.Actions
            .Where(action => action.Type == ConfigActionType.Audio && !string.IsNullOrWhiteSpace(action.Id))
            .ToList();

        if (audioActions.Count == 0)
        {
            return;
        }

        foreach (var action in audioActions)
        {
            registry.Register(action.Id, new AudioActionHandler(action.File, player, playbackGate));
        }

        TrayDiagnostics.Write($"audio handlers registered: {audioActions.Count}");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        if (player is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
