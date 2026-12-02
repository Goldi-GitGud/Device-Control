using System.Diagnostics.CodeAnalysis;
using DeviceControl.Service.Windows.Recovery;

namespace DeviceControl.Service.Windows.State;

public sealed class RestorerRegistry
{
    private readonly Dictionary<string, IDeviceRestorer> _devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IMechanismRestorer> _mechanisms = new(StringComparer.Ordinal);

    public int Count => _devices.Count + _mechanisms.Count;

    public static RestorerRegistry CreateDefault()
    {
        var registry = new RestorerRegistry();
        registry.Register(new MicMechanismRestorer());
        registry.Register(new BluetoothMechanismRestorer());
        return registry;
    }

    public void Register(IDeviceRestorer restorer)
    {
        ArgumentNullException.ThrowIfNull(restorer);

        if (!StateVocabulary.IsWellFormedKey(restorer.DeviceClass))
        {
            throw new ArgumentException(
                "A device restorer must use a well-formed device class key.", nameof(restorer));
        }

        if (!_devices.TryAdd(restorer.DeviceClass, restorer))
        {
            throw new ArgumentException(
                "A device restorer is already registered for '" + restorer.DeviceClass + "'.",
                nameof(restorer));
        }
    }

    public void Register(IMechanismRestorer restorer)
    {
        ArgumentNullException.ThrowIfNull(restorer);

        if (!StateVocabulary.IsWellFormedKey(restorer.Mechanism))
        {
            throw new ArgumentException(
                "A mechanism restorer must use a well-formed mechanism key.", nameof(restorer));
        }

        if (!_mechanisms.TryAdd(restorer.Mechanism, restorer))
        {
            throw new ArgumentException(
                "A mechanism restorer is already registered for '" + restorer.Mechanism + "'.",
                nameof(restorer));
        }
    }

    public bool TryGetDeviceRestorer(
        string deviceClass,
        [NotNullWhen(true)] out IDeviceRestorer? restorer) =>
        _devices.TryGetValue(deviceClass, out restorer);

    public bool TryGetMechanismRestorer(
        string mechanism,
        [NotNullWhen(true)] out IMechanismRestorer? restorer) =>
        _mechanisms.TryGetValue(mechanism, out restorer);
}
