using DeviceControl.Core.Models;

namespace DeviceControl.Core.Config;

public sealed class ConfigLoadResult
{
    private ConfigLoadResult(ConfigDocument? config, IReadOnlyList<ConfigError> errors)
    {
        Config = config;
        Errors = errors;
    }

    public ConfigDocument? Config { get; }

    public IReadOnlyList<ConfigError> Errors { get; }

    public bool IsSuccess => Config is not null && Errors.Count == 0;

    internal static ConfigLoadResult Success(ConfigDocument config) =>
        new(config, Array.Empty<ConfigError>());

    internal static ConfigLoadResult Failure(IReadOnlyList<ConfigError> errors) =>
        new(null, errors);
}
