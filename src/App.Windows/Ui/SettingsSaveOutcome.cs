using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Config;

namespace DeviceControl.App.Windows.Ui;

public sealed record SettingsSaveOutcome(
    bool IsSuccess,
    IReadOnlyList<ConfigError> ValidationErrors,
    ConfigReloadResult? ReloadResult,
    string? ErrorMessage)
{
    public IReadOnlyList<string> Warnings => ReloadResult?.Warnings ?? Array.Empty<string>();

    public static SettingsSaveOutcome Succeeded(ConfigReloadResult reloadResult)
    {
        ArgumentNullException.ThrowIfNull(reloadResult);

        return new SettingsSaveOutcome(
            IsSuccess: true,
            ValidationErrors: Array.Empty<ConfigError>(),
            ReloadResult: reloadResult,
            ErrorMessage: null);
    }

    public static SettingsSaveOutcome ValidationFailed(
        IReadOnlyList<ConfigError> validationErrors,
        string? errorMessage = null)
    {
        ArgumentNullException.ThrowIfNull(validationErrors);

        return new SettingsSaveOutcome(
            IsSuccess: false,
            ValidationErrors: validationErrors,
            ReloadResult: null,
            ErrorMessage: errorMessage ?? FormatErrors(validationErrors) ?? "Configuration validation failed.");
    }

    public static SettingsSaveOutcome SaveFailed(
        IReadOnlyList<ConfigError> validationErrors,
        string? errorMessage = null)
    {
        ArgumentNullException.ThrowIfNull(validationErrors);

        return new SettingsSaveOutcome(
            IsSuccess: false,
            ValidationErrors: validationErrors,
            ReloadResult: null,
            ErrorMessage: errorMessage ?? FormatErrors(validationErrors) ?? "Configuration could not be saved.");
    }

    public static SettingsSaveOutcome SaveFailed(string errorMessage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);

        return new SettingsSaveOutcome(
            IsSuccess: false,
            ValidationErrors: Array.Empty<ConfigError>(),
            ReloadResult: null,
            ErrorMessage: errorMessage);
    }

    public static SettingsSaveOutcome ReloadFailed(ConfigReloadResult reloadResult, string? errorMessage = null)
    {
        ArgumentNullException.ThrowIfNull(reloadResult);

        return new SettingsSaveOutcome(
            IsSuccess: false,
            ValidationErrors: reloadResult.Errors,
            ReloadResult: reloadResult,
            ErrorMessage: errorMessage ?? FormatErrors(reloadResult.Errors) ?? "Configuration reload failed.");
    }

    private static string? FormatErrors(IReadOnlyList<ConfigError> errors)
    {
        if (errors.Count == 0)
        {
            return null;
        }

        return string.Join("; ", errors.Select(error => error.ToString()));
    }
}
