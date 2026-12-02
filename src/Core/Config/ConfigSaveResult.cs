namespace DeviceControl.Core.Config;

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
