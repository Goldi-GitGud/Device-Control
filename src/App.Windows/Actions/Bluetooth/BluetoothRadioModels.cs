namespace DeviceControl.App.Windows.Actions.Bluetooth;

public enum BluetoothRadioPower
{
    Unknown = 0,

    On = 1,

    Off = 2,

    Disabled = 3,
}

public sealed record BluetoothRadio
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required BluetoothRadioPower Power { get; init; }
}

public sealed record BluetoothRadioSetResult
{
    public required bool Accepted { get; init; }

    public string? Detail { get; init; }

    public static BluetoothRadioSetResult Ok() => new() { Accepted = true };

    public static BluetoothRadioSetResult Refused(string detail) =>
        new() { Accepted = false, Detail = detail };
}

public interface IBluetoothRadioController
{
    ValueTask<IReadOnlyList<BluetoothRadio>> EnumerateAsync(CancellationToken cancellationToken);

    ValueTask<BluetoothRadioSetResult> SetPowerAsync(
        string id,
        BluetoothRadioPower target,
        CancellationToken cancellationToken);

    ValueTask<BluetoothRadioPower> ReadPowerAsync(string id, CancellationToken cancellationToken);

    ValueTask<BluetoothRadioPower> WaitForPowerAsync(
        string id,
        BluetoothRadioPower expected,
        CancellationToken cancellationToken);
}

public static class BluetoothRadioStates
{
    public const string On = "on";

    public const string Off = "off";

    public const string Disabled = "disabled";

    public const string Unknown = "unknown";

    public static string Describe(BluetoothRadioPower power) =>
        power switch
        {
            BluetoothRadioPower.On => On,
            BluetoothRadioPower.Off => Off,
            BluetoothRadioPower.Disabled => Disabled,
            _ => Unknown,
        };
}
