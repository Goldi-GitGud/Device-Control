namespace DeviceControl.Core.Config;

/// <summary>
/// One field-level configuration problem.
/// <see cref="Path"/> is a JSONPath-like location such as <c>$.actions[2].device</c>;
/// <c>$</c> means the document as a whole.
/// </summary>
public sealed record ConfigError(string Path, string Message)
{
    /// <summary>Renders the error as <c>path: message</c>.</summary>
    public override string ToString() => $"{Path}: {Message}";
}
