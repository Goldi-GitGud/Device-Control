using DeviceControl.Service.Windows.Actions.Camera;

namespace DeviceControl.Integration.Windows.Camera;

/// <summary>
/// A scripted camera controller: it models the state machine the handler relies on without
/// touching a device.
/// </summary>
internal sealed class FakeCameraDeviceController : ICameraDeviceController
{
    private readonly Dictionary<string, CameraDeviceState> states =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Devices returned by <see cref="Enumerate"/>.</summary>
    public List<CameraDevice> Devices { get; } = [];

    /// <summary>Every change request, in order.</summary>
    public List<(string InstanceId, bool Enabled)> Changes { get; } = [];

    /// <summary>Number of <see cref="Enumerate"/> calls.</summary>
    public int EnumerateCalls { get; private set; }

    /// <summary>
    /// When true (the default), a change request moves the device to the requested state, like a
    /// working driver. A failure test sets it false to model a refused change.
    /// </summary>
    public bool ApplyChanges { get; set; } = true;

    /// <summary>Optional override for the command result.</summary>
    public Func<string, bool, CameraDeviceChange>? OnChange { get; set; }

    /// <summary>Optional override for the readback poll.</summary>
    public Func<string, CameraDeviceState, CameraDeviceState>? OnWait { get; set; }

    /// <summary>Adds a device in the supplied state.</summary>
    public FakeCameraDeviceController Add(
        string instanceId,
        CameraDeviceState state,
        string? description = "Test camera")
    {
        Devices.Add(new CameraDevice { InstanceId = instanceId, Description = description });
        states[instanceId] = state;
        return this;
    }

    /// <summary>Changes the state a later read returns.</summary>
    public void SetState(string instanceId, CameraDeviceState state) => states[instanceId] = state;

    /// <inheritdoc />
    public IReadOnlyList<CameraDevice> Enumerate()
    {
        EnumerateCalls++;
        return Devices.ToArray();
    }

    /// <inheritdoc />
    public CameraDeviceState ReadState(string instanceId) =>
        states.TryGetValue(instanceId, out var state) ? state : CameraDeviceState.Unknown;

    /// <inheritdoc />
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

    /// <inheritdoc />
    public ValueTask<CameraDeviceState> WaitForStateAsync(
        string instanceId,
        CameraDeviceState expected,
        CancellationToken cancellationToken)
    {
        var answer = OnWait?.Invoke(instanceId, expected) ?? ReadState(instanceId);
        return ValueTask.FromResult(answer);
    }
}
