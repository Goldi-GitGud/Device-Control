namespace DeviceControl.App.Windows.Actions.Bluetooth;

/// <summary>Enablement of one Bluetooth radio, as Windows reports it.</summary>
/// <remarks>
/// <see cref="Unknown"/> is not a synonym for "off": it means the state could not be read.
/// <see cref="Disabled"/> is the hardware or policy switch, which this app must never treat as
/// something it can turn on.
/// </remarks>
public enum BluetoothRadioPower
{
    /// <summary>The state could not be read.</summary>
    Unknown = 0,

    /// <summary>The radio is on.</summary>
    On = 1,

    /// <summary>The radio is off.</summary>
    Off = 2,

    /// <summary>A hardware or policy switch holds the radio off.</summary>
    Disabled = 3,
}

/// <summary>One Bluetooth radio the platform reports.</summary>
/// <remarks>
/// WinRT exposes no stable identifier for a radio, so <see cref="Id"/> is the display name.
/// The reference host has exactly one Bluetooth radio. Two radios that share a name cannot be
/// told apart through WinRT; a request for that id reaches the first match and the second is
/// left untouched, which is why every result also carries the name it acted on.
/// </remarks>
public sealed record BluetoothRadio
{
    /// <summary>Key used to read and set this radio.</summary>
    public required string Id { get; init; }

    /// <summary>Display name, for example <c>Bluetooth</c>.</summary>
    public required string Name { get; init; }

    /// <summary>State read during enumeration.</summary>
    public required BluetoothRadioPower Power { get; init; }
}

/// <summary>Whether the platform accepted a request to change one radio.</summary>
/// <remarks>
/// Acceptance is not evidence of the change: callers must read the radio back before claiming
/// anything, exactly like the camera controller.
/// </remarks>
public sealed record BluetoothRadioSetResult
{
    /// <summary>True when the platform accepted the request.</summary>
    public required bool Accepted { get; init; }

    /// <summary>Why the request was refused, or null.</summary>
    public string? Detail { get; init; }

    /// <summary>The platform accepted the request.</summary>
    public static BluetoothRadioSetResult Ok() => new() { Accepted = true };

    /// <summary>The request did not run; <paramref name="detail"/> names the reason.</summary>
    public static BluetoothRadioSetResult Refused(string detail) =>
        new() { Accepted = false, Detail = detail };
}

/// <summary>
/// The radio operations the Bluetooth action needs. The seam lets the WinRT mechanics be
/// replaced by a fake in tests.
/// </summary>
public interface IBluetoothRadioController
{
    /// <summary>Every Bluetooth radio the platform reports.</summary>
    ValueTask<IReadOnlyList<BluetoothRadio>> EnumerateAsync(CancellationToken cancellationToken);

    /// <summary>Asks the platform to set one radio; acceptance is not a verified change.</summary>
    ValueTask<BluetoothRadioSetResult> SetPowerAsync(
        string id,
        BluetoothRadioPower target,
        CancellationToken cancellationToken);

    /// <summary>Reads one radio's state through a fresh enumeration.</summary>
    ValueTask<BluetoothRadioPower> ReadPowerAsync(string id, CancellationToken cancellationToken);

    /// <summary>Polls until the radio reports <paramref name="expected"/> or the window ends.</summary>
    ValueTask<BluetoothRadioPower> WaitForPowerAsync(
        string id,
        BluetoothRadioPower expected,
        CancellationToken cancellationToken);
}

/// <summary>The stable labels used in results, the state file and the logs.</summary>
public static class BluetoothRadioStates
{
    /// <summary>Radio on.</summary>
    public const string On = "on";

    /// <summary>Radio off.</summary>
    public const string Off = "off";

    /// <summary>Hardware or policy switch.</summary>
    public const string Disabled = "disabled";

    /// <summary>State not readable.</summary>
    public const string Unknown = "unknown";

    /// <summary>Maps a state to its stable label.</summary>
    public static string Describe(BluetoothRadioPower power) =>
        power switch
        {
            BluetoothRadioPower.On => On,
            BluetoothRadioPower.Off => Off,
            BluetoothRadioPower.Disabled => Disabled,
            _ => Unknown,
        };
}
