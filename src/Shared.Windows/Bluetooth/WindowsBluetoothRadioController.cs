using System.Diagnostics;
using Windows.Devices.Radios;

namespace DeviceControl.Windows.Bluetooth;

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

public sealed class WindowsBluetoothRadioController : IBluetoothRadioController
{
    public static readonly TimeSpan DefaultReadbackTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(100);

    private readonly TimeSpan readbackTimeout;
    private readonly TimeSpan pollInterval;

    public WindowsBluetoothRadioController(
        TimeSpan? readbackTimeout = null,
        TimeSpan? pollInterval = null)
    {
        this.readbackTimeout = readbackTimeout ?? DefaultReadbackTimeout;
        this.pollInterval = pollInterval ?? DefaultPollInterval;
    }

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

        // A hardware or policy switch is not something this app may override, and an unreadable
        // state is not evidence that a write is safe.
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
