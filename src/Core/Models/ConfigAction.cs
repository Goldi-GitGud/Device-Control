namespace DeviceControl.Core.Models;

/// <summary>
/// One declared action.
/// <para>
/// <see cref="Id"/> is the frozen semantic key. Device actions use built-in ids such as
/// <c>mic.off</c>; panic uses <c>panic.all</c>; launch and audio actions use a
/// user-chosen id such as <c>launch.browser</c>.
/// </para>
/// <para>
/// Which optional fields are legal depends on <see cref="Type"/>:
/// device uses <see cref="Device"/>; launch uses <see cref="Executable"/> and
/// <see cref="Arguments"/>; audio uses <see cref="File"/>; panic uses none.
/// </para>
/// </summary>
public sealed record ConfigAction
{
    /// <summary>Semantic action id. Unique within the configuration.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>Discriminator for the action shape.</summary>
    public ConfigActionType Type { get; init; }

    /// <summary>
    /// Device picker for device actions: <c>auto</c> (the default) or a device name
    /// selector. Never an OS device instance id.
    /// </summary>
    public string? Device { get; init; }

    /// <summary>Absolute path to the executable for launch actions.</summary>
    public string? Executable { get; init; }

    /// <summary>Argument list for launch actions. Null means no arguments.</summary>
    public IReadOnlyList<string>? Arguments { get; init; }

    /// <summary>Absolute path to the audio file for audio actions.</summary>
    public string? File { get; init; }
}
