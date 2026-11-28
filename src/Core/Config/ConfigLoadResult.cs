using DeviceControl.Core.Models;

namespace DeviceControl.Core.Config;

/// <summary>
/// Outcome of loading a configuration file. On failure <see cref="Config"/> is null
/// and <see cref="Errors"/> carries every problem found, not just the first.
/// </summary>
public sealed class ConfigLoadResult
{
    private ConfigLoadResult(ConfigDocument? config, IReadOnlyList<ConfigError> errors)
    {
        Config = config;
        Errors = errors;
    }

    /// <summary>The loaded configuration, or null when <see cref="IsSuccess"/> is false.</summary>
    public ConfigDocument? Config { get; }

    /// <summary>All problems found while parsing and validating.</summary>
    public IReadOnlyList<ConfigError> Errors { get; }

    /// <summary>True when a configuration was produced and there are no errors.</summary>
    public bool IsSuccess => Config is not null && Errors.Count == 0;

    internal static ConfigLoadResult Success(ConfigDocument config) =>
        new(config, Array.Empty<ConfigError>());

    internal static ConfigLoadResult Failure(IReadOnlyList<ConfigError> errors) =>
        new(null, errors);
}
