using DeviceControl.Service.Windows.Actions.Camera;

namespace DeviceControl.Integration.Windows.Camera;

internal sealed class FakeCameraDeviceController : ICameraDeviceController
{
    private readonly Dictionary<string, CameraDeviceState> states =
        new(StringComparer.OrdinalIgnoreCase);

    public List<CameraDevice> Devices { get; } = [];

    public List<(string InstanceId, bool Enabled)> Changes { get; } = [];

    public int EnumerateCalls { get; private set; }

    public bool ApplyChanges { get; set; } = true;

    public Func<string, bool, CameraDeviceChange>? OnChange { get; set; }

    public Func<string, CameraDeviceState, CameraDeviceState>? OnWait { get; set; }

    public FakeCameraDeviceController Add(
        string instanceId,
        CameraDeviceState state,
        string? description = "Test camera",
        bool isVirtual = false)
    {
        Devices.Add(new CameraDevice { InstanceId = instanceId, Description = description, IsVirtual = isVirtual });
        states[instanceId] = state;
        return this;
    }

    public void SetState(string instanceId, CameraDeviceState state) => states[instanceId] = state;

    public IReadOnlyList<CameraDevice> Enumerate()
    {
        EnumerateCalls++;
        return Devices.ToArray();
    }

    public CameraDeviceState ReadState(string instanceId) =>
        states.TryGetValue(instanceId, out var state) ? state : CameraDeviceState.Unknown;

    public ValueTask<CameraDeviceChange> SetEnabledAsync(
        string instanceId,
        bool enabled,
        CancellationToken cancellationToken)
    {
        Changes.Add((instanceId, enabled));

        if (ApplyChanges)
        {
            states[instanceId] = enabled
                ? CameraDeviceState.Enabled
                : CameraDeviceState.Disabled;
        }

        var answer = OnChange?.Invoke(instanceId, enabled)
            ?? new CameraDeviceChange { Started = true, ExitCode = 0 };

        return ValueTask.FromResult(answer);
    }

    public ValueTask<CameraDeviceState> WaitForStateAsync(
        string instanceId,
        CameraDeviceState expected,
        CancellationToken cancellationToken)
    {
        var answer = OnWait?.Invoke(instanceId, expected) ?? ReadState(instanceId);
        return ValueTask.FromResult(answer);
    }
}
