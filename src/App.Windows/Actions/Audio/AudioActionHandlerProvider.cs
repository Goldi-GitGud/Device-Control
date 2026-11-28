using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Audio;

/// <summary>
/// Registers one <see cref="AudioActionHandler"/> for every <c>audio</c> action in the
/// configuration, sharing one <see cref="WinmmAudioPlayer"/> and one playback gate so no two
/// sounds can interleave their stop/play pair.
/// </summary>
public sealed class AudioActionHandlerProvider : IActionHandlerProvider
{
    /// <inheritdoc />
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

        var player = new WinmmAudioPlayer();
        var gate = new object();

        foreach (var action in audioActions)
        {
            registry.Register(action.Id, new AudioActionHandler(action.File, player, gate));
        }

        // Diagnostics only (M1-7 owns the structured log); this is the evidence that the
        // provider was discovered and registered for the loaded configuration.
        TrayDiagnostics.Write($"audio handlers registered: {audioActions.Count}");
    }
}
