using DeviceControl.Core.Models;

namespace DeviceControl.Core.Config;

public sealed record ConfigError(string Path, string Message)
{
    public override string ToString() => $"{Path}: {Message}";
}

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

public sealed class ConfigSaveResult
{
    private ConfigSaveResult(bool isSuccess, IReadOnlyList<ConfigError> errors)
    {
        IsSuccess = isSuccess;
        Errors = errors;
    }

    public bool IsSuccess { get; }

    public IReadOnlyList<ConfigError> Errors { get; }

    internal static ConfigSaveResult Ok() => new(true, Array.Empty<ConfigError>());

    internal static ConfigSaveResult Failure(IReadOnlyList<ConfigError> errors) =>
        new(false, errors);
}
