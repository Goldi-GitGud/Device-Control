using System.Diagnostics.CodeAnalysis;

namespace DeviceControl.Core.Actions;

public sealed class ActionHandlerRegistry
{
    private readonly Dictionary<string, IActionHandler> handlers = new(StringComparer.Ordinal);

    public int Count => handlers.Count;

    public IReadOnlyCollection<string> ActionIds => handlers.Keys;

    public void Register(string actionId, IActionHandler handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        ArgumentNullException.ThrowIfNull(handler);

        handlers[actionId] = handler;
    }

    public bool TryResolve(string actionId, [NotNullWhen(true)] out IActionHandler? handler)
    {
        ArgumentNullException.ThrowIfNull(actionId);
        return handlers.TryGetValue(actionId, out handler);
    }

    public void Clear() => handlers.Clear();
}
