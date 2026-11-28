namespace DeviceControl.Core.Config;

/// <summary>Outcome of an atomic configuration save.</summary>
public sealed class ConfigSaveResult
{
    private ConfigSaveResult(bool isSuccess, IReadOnlyList<ConfigError> errors)
    {
        IsSuccess = isSuccess;
        Errors = errors;
    }

    /// <summary>True when the file was replaced successfully.</summary>
    public bool IsSuccess { get; }

    /// <summary>Validation or I/O problems. Empty on success.</summary>
    public IReadOnlyList<ConfigError> Errors { get; }

    internal static ConfigSaveResult Ok() => new(true, Array.Empty<ConfigError>());

    internal static ConfigSaveResult Failure(IReadOnlyList<ConfigError> errors) =>
        new(false, errors);
}
