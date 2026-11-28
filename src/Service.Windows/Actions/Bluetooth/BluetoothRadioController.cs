using System.Diagnostics;
using Windows.Devices.Radios;

namespace DeviceControl.Service.Windows.Actions.Bluetooth;

/// <summary>Enablement of one Bluetooth radio, as Windows reports it.</summary>
/// <remarks>
/// <see cref="Unknown"/> is not a synonym for "off": it means the state could not be read.
/// <see cref="Disabled"/> is the hardware or policy switch, which recovery must never override.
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
/// WinRT exposes no stable identifier for a radio, so <see cref="Id"/> is the display name. The
/// reference host has exactly one Bluetooth radio.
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
/// anything.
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
/// The radio operations the service-side restorer needs. The seam lets the WinRT mechanics be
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

/// <summary>The stable labels used in restore details and logs.</summary>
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

/// <summary>
/// The real radio controller: WinRT <c>Windows.Devices.Radios</c> from the service process.
/// </summary>
/// <remarks>
/// The M3-2 gate proved this exact API from LocalSystem in session 0: access was allowed and both
/// directions were read back. Every read enumerates again because a radio's <c>State</c> on an
/// old <c>Radio</c> object can lag the change.
/// </remarks>
public sealed class WindowsBluetoothRadioController : IBluetoothRadioController
{
    /// <summary>How long a state change is given to appear; the probe measured 259/889 ms.</summary>
    public static readonly TimeSpan DefaultReadbackTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(100);

    private readonly TimeSpan readbackTimeout;
    private readonly TimeSpan pollInterval;

    /// <summary>Creates the controller.</summary>
    /// <param name="readbackTimeout">Bounded wait for a state change; defaults to five seconds.</param>
    /// <param name="pollInterval">Delay between readbacks; defaults to 100 ms.</param>
    public WindowsBluetoothRadioController(
        TimeSpan? readbackTimeout = null,
        TimeSpan? pollInterval = null)
    {
        this.readbackTimeout = readbackTimeout ?? DefaultReadbackTimeout;
        this.pollInterval = pollInterval ?? DefaultPollInterval;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<BluetoothRadio>> EnumerateAsync(
        CancellationToken cancellationToken)
    {
        var radios = await Radio.GetRadiosAsync().AsTask(cancellationToken).ConfigureAwait(false);

        var bluetooth = new List<BluetoothRadio>();
        foreach (var radio in radios)
        {
            if (radio.Kind != RadioKind.Bluetooth)
            {
                continue;
            }

            bluetooth.Add(new BluetoothRadio
            {
                Id = radio.Name,
                Name = radio.Name,
                Power = ToPower(radio.State),
            });
        }

        return bluetooth;
    }

    /// <inheritdoc />
    public async ValueTask<BluetoothRadioSetResult> SetPowerAsync(
        string id,
        BluetoothRadioPower target,
        CancellationToken cancellationToken)
    {
        if (target is not (BluetoothRadioPower.On or BluetoothRadioPower.Off))
        {
            return BluetoothRadioSetResult.Refused("only on and off can be requested");
        }

        var access = await Radio.RequestAccessAsync().AsTask(cancellationToken).ConfigureAwait(false);
        if (access != RadioAccessStatus.Allowed)
        {
            return BluetoothRadioSetResult.Refused("radio access is " + access);
        }

        var radio = await FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (radio is null)
        {
            return BluetoothRadioSetResult.Refused("no bluetooth radio named '" + id + "'");
        }

        if (radio.State == RadioState.Disabled)
        {
            return BluetoothRadioSetResult.Refused("the radio is disabled by hardware or policy");
        }

        if (radio.State == RadioState.Unknown)
        {
            return BluetoothRadioSetResult.Refused("the radio state could not be read");
        }

        var state = target == BluetoothRadioPower.On ? RadioState.On : RadioState.Off;
        var status = await radio.SetStateAsync(state).AsTask(cancellationToken).ConfigureAwait(false);

        return status == RadioAccessStatus.Allowed
            ? BluetoothRadioSetResult.Ok()
            : BluetoothRadioSetResult.Refused("the platform refused the change: " + status);
    }

    /// <inheritdoc />
    public async ValueTask<BluetoothRadioPower> ReadPowerAsync(
        string id,
        CancellationToken cancellationToken)
    {
        var radios = await EnumerateAsync(cancellationToken).ConfigureAwait(false);
        foreach (var radio in radios)
        {
            if (string.Equals(radio.Id, id, StringComparison.Ordinal))
            {
                return radio.Power;
            }
        }

        return BluetoothRadioPower.Unknown;
    }

    /// <inheritdoc />
    public async ValueTask<BluetoothRadioPower> WaitForPowerAsync(
        string id,
        BluetoothRadioPower expected,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            var observed = await ReadPowerAsync(id, cancellationToken).ConfigureAwait(false);
            if (observed == expected || stopwatch.Elapsed >= readbackTimeout)
            {
                return observed;
            }

            await Task.Delay(pollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<Radio?> FindAsync(string id, CancellationToken cancellationToken)
    {
        var radios = await Radio.GetRadiosAsync().AsTask(cancellationToken).ConfigureAwait(false);
        foreach (var radio in radios)
        {
            if (radio.Kind == RadioKind.Bluetooth
                && string.Equals(radio.Name, id, StringComparison.Ordinal))
            {
                return radio;
            }
        }

        return null;
    }

    private static BluetoothRadioPower ToPower(RadioState state) =>
        state switch
        {
            RadioState.On => BluetoothRadioPower.On,
            RadioState.Off => BluetoothRadioPower.Off,
            RadioState.Disabled => BluetoothRadioPower.Disabled,
            _ => BluetoothRadioPower.Unknown,
        };
}
