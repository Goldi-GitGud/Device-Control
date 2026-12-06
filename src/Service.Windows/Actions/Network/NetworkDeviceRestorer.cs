using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Actions.Network;

public sealed class NetworkDeviceRestorer : IDeviceRestorer
{
    private readonly INetworkAdapterController _controller;
    private readonly NetworkAdapterFamily _family;

    public NetworkDeviceRestorer(INetworkAdapterController controller, string deviceClass)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceClass);

        if (string.Equals(deviceClass, StateVocabulary.Wifi, StringComparison.Ordinal))
        {
            DeviceClass = StateVocabulary.Wifi;
            _family = NetworkAdapterFamily.Wifi;
        }
        else if (string.Equals(deviceClass, StateVocabulary.Ethernet, StringComparison.Ordinal))
        {
            DeviceClass = StateVocabulary.Ethernet;
            _family = NetworkAdapterFamily.Ethernet;
        }
        else
        {
            throw new ArgumentException(
                "Unsupported network device class '" + deviceClass
                    + "'; expected '" + StateVocabulary.Wifi + "' or '" + StateVocabulary.Ethernet + "'.",
                nameof(deviceClass));
        }
    }

    public static NetworkDeviceRestorer ForWifi(INetworkAdapterController controller) =>
        new(controller, StateVocabulary.Wifi);

    public static NetworkDeviceRestorer ForEthernet(INetworkAdapterController controller) =>
        new(controller, StateVocabulary.Ethernet);

    public string DeviceClass { get; }

    public async ValueTask<RestoreAttempt> RestoreAsync(
        StateDeviceEntry entry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (!string.Equals(entry.DeviceClass, DeviceClass, StringComparison.Ordinal))
        {
            return RestoreAttempt.Skipped(
                "device class " + entry.DeviceClass + " is not handled by the "
                    + DeviceClass + " restorer");
        }

        if (!entry.PriorEnabled)
        {
            return RestoreAttempt.AlreadyRestored("prior state was disabled");
        }

        NetworkAdapterState state;
        try
        {
            state = _controller.ReadState(entry.InstanceId);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return RestoreAttempt.Failed(
                "the " + DeviceClass + " adapter state could not be read: " + exception.Message);
        }

        if (state == NetworkAdapterState.Unknown)
        {
            NetworkAdapter? present;
            try
            {
                present = FindAdapter(entry.InstanceId);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return RestoreAttempt.Failed(
                    "the " + DeviceClass + " adapter could not be enumerated: " + exception.Message);
            }

            return present is not null
                ? RestoreAttempt.Failed("the " + DeviceClass + " adapter state could not be read")
                : RestoreAttempt.Skipped(
                    "the " + DeviceClass + " adapter is no longer present",
                    keepEntry: false);
        }

        if (state == NetworkAdapterState.Enabled)
        {
            return RestoreAttempt.AlreadyRestored("already enabled");
        }

        NetworkAdapterChange change;
        NetworkAdapterState verified;
        try
        {
            change = await _controller
                .SetEnabledAsync(entry.InstanceId, true, cancellationToken)
                .ConfigureAwait(false);

            if (!change.Started)
            {
                return RestoreAttempt.Failed(
                    "the enable command could not be started: " + (change.Detail ?? "unknown"));
            }

            verified = await _controller
                .WaitForStateAsync(entry.InstanceId, NetworkAdapterState.Enabled, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return RestoreAttempt.Failed(
                "the " + DeviceClass + " adapter restore failed: " + exception.Message);
        }

        if (verified != NetworkAdapterState.Enabled)
        {
            return RestoreAttempt.Failed(
                (change.TimedOut
                    ? "the " + DeviceClass + " adapter enable command timed out; readback "
                    : "the " + DeviceClass + " adapter did not report enabled; readback ")
                    + NetworkAdapterStates.Describe(verified)
                    + (change.Detail is null ? string.Empty : " (" + change.Detail + ")"));
        }

        var recoveryDetail = await CheckRecoveryAsync(entry.InstanceId, cancellationToken)
            .ConfigureAwait(false);

        return RestoreAttempt.Restored(
            recoveryDetail is null ? "enabled" : "enabled; " + recoveryDetail);
    }

    private async ValueTask<string?> CheckRecoveryAsync(
        string instanceId,
        CancellationToken cancellationToken)
    {
        NetworkAdapter adapter;
        try
        {
            adapter = FindAdapter(instanceId) ?? new NetworkAdapter
            {
                InstanceId = instanceId,
                Family = _family,
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return "recovery check skipped: " + exception.Message;
        }

        try
        {
            var recovery = await _controller
                .WaitForRecoveryAsync(adapter, cancellationToken)
                .ConfigureAwait(false);

            return recovery.Describe();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return "recovery check failed: " + exception.Message;
        }
    }

    private NetworkAdapter? FindAdapter(string instanceId)
    {
        var adapters = _controller.Enumerate();
        foreach (var adapter in adapters)
        {
            if (string.Equals(adapter.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase))
            {
                return adapter;
            }
        }

        return null;
    }
}
