using System.Diagnostics.CodeAnalysis;

namespace DeviceControl.Core.Actions;

/// <summary>
/// Maps action ids to the handler that owns them.
/// <para>
/// Registration happens in two layers: explicit registrations (made by the host) and
/// registrations contributed by <see cref="IActionHandlerProvider"/> implementations for the
/// current configuration. When an action id is registered more than once the last
/// registration wins.
/// </para>
/// <para>
/// This type lives in <c>DeviceControl.Core</c> (owner decision 6) together with the provider
/// seam, so the app and the service build their handler maps the same way.
/// </para>
/// </summary>
public sealed class ActionHandlerRegistry
{
    private readonly Dictionary<string, IActionHandler> handlers = new(StringComparer.Ordinal);

    /// <summary>Number of registered action ids.</summary>
    public int Count => handlers.Count;

    /// <summary>The registered action ids.</summary>
    public IReadOnlyCollection<string> ActionIds => handlers.Keys;

    /// <summary>Registers or replaces the handler for <paramref name="actionId"/>.</summary>
    public void Register(string actionId, IActionHandler handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        ArgumentNullException.ThrowIfNull(handler);

        handlers[actionId] = handler;
    }

    /// <summary>Resolves the handler for <paramref name="actionId"/>.</summary>
    public bool TryResolve(string actionId, [NotNullWhen(true)] out IActionHandler? handler)
    {
        ArgumentNullException.ThrowIfNull(actionId);
        return handlers.TryGetValue(actionId, out handler);
    }

    /// <summary>
    /// Removes every registration. The host calls this before replaying registrations for a
    /// reloaded configuration.
    /// </summary>
    public void Clear() => handlers.Clear();
}
