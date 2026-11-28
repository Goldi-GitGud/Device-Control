using System.Diagnostics;
using Windows.Devices.Radios;

namespace DeviceControl.App.Windows.Actions.Bluetooth;

/// <summary>
/// The real radio controller: WinRT <c>Windows.Devices.Radios</c> from the user session.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing here is cached.</b> A radio can disappear (a dongle is removed) or be held by a
/// hardware switch between two calls, so every read enumerates again. The M0/M3-2 probe showed
/// that a fresh <c>Radio.GetRadiosAsync()</c> is what the operating system actually reports, while
/// the <c>State</c> of an old <c>Radio</c> object can lag a change.
/// </para>
/// <para>
/// <b>Only an accepted request is reported as accepted.</b> <c>SetStateAsync</c> returning
/// <see cref="RadioAccessStatus.Allowed"/> means the platform took the request; the caller still
/// has to wait for and read back the new state before claiming anything.
/// </para>
/// </remarks>
public sealed class WindowsBluetoothRadioController : IBluetoothRadioController
{
    /// <summary>
    /// How long a state change is given to appear. The reference host measured 259 ms off and
    /// 889 ms on; five seconds covers a slow reconnect without hiding a real failure.
    /// </summary>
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
