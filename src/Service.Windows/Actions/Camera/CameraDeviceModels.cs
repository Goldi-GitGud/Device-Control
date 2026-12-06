namespace DeviceControl.Service.Windows.Actions.Camera;

public sealed record CameraDevice
{
    public required string InstanceId { get; init; }

    public string? Description { get; init; }

    public bool IsVirtual { get; init; }
}

public enum CameraDeviceState
{
    Unknown = 0,

    Enabled = 1,

    Disabled = 2,
}

public static class CameraDeviceStates
{
    public const string Enabled = "enabled";

    public const string Disabled = "disabled";

    public const string Unknown = "unknown";

    public static string Describe(CameraDeviceState state) =>
        state switch
        {
            CameraDeviceState.Enabled => Enabled,
            CameraDeviceState.Disabled => Disabled,
            _ => Unknown,
        };
}

public sealed record CameraDeviceChange
{
    public required bool Started { get; init; }

    public bool TimedOut { get; init; }

    public required int ExitCode { get; init; }

    public string? Detail { get; init; }
}

public interface ICameraDeviceController
{
    IReadOnlyList<CameraDevice> Enumerate();

    CameraDeviceState ReadState(string instanceId);

    ValueTask<CameraDeviceChange> SetEnabledAsync(
        string instanceId,
        bool enabled,
        CancellationToken cancellationToken);

    ValueTask<CameraDeviceState> WaitForStateAsync(
        string instanceId,
        CameraDeviceState expected,
        CancellationToken cancellationToken);
}
