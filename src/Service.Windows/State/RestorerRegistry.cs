using System.Diagnostics.CodeAnalysis;
using DeviceControl.Service.Windows.Recovery;

namespace DeviceControl.Service.Windows.State;

/// <summary>
/// The restorers the restore engine may use, keyed by device class and by mechanism.
/// </summary>
/// <remarks>
/// <para>
/// The registry is the seam between "what the app changed" and "how it is undone": a milestone
/// that ships a mechanism registers its restorer here and nothing else changes. There is no
/// fallback restorer, because a mechanism that silently falls back to another one would report
/// success for something it did not do.
/// </para>
/// <para>
/// Registration is exact and single: keys are compared ordinally, and registering the same key
/// twice throws, because that is a composition bug rather than a runtime condition.
/// </para>
/// </remarks>
public sealed class RestorerRegistry
{
    private readonly Dictionary<string, IDeviceRestorer> _devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IMechanismRestorer> _mechanisms = new(StringComparer.Ordinal);

    /// <summary>Number of registered restorers.</summary>
    public int Count => _devices.Count + _mechanisms.Count;

    /// <summary>
    /// The registry the service starts with today: the microphone endpoint mute and the Bluetooth
    /// radio are restorable (decision 10). Camera ships with M3-1 and is registered by the
    /// recovery worker, which owns its device controller; WiFi and Ethernet restorers arrive with
    /// M3-3.
    /// </summary>
    public static RestorerRegistry CreateDefault()
    {
        var registry = new RestorerRegistry();
        registry.Register(new MicMechanismRestorer());
        registry.Register(new BluetoothMechanismRestorer());
        return registry;
    }

    /// <summary>Registers a device restorer.</summary>
    /// <exception cref="ArgumentException">
    /// The class key is blank or malformed, or a restorer is already registered for it.
    /// </exception>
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

    /// <summary>Registers a mechanism restorer.</summary>
    /// <exception cref="ArgumentException">
    /// The mechanism key is blank or malformed, or a restorer is already registered for it.
    /// </exception>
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

    /// <summary>Finds the restorer for a device class.</summary>
    public bool TryGetDeviceRestorer(
        string deviceClass,
        [NotNullWhen(true)] out IDeviceRestorer? restorer) =>
        _devices.TryGetValue(deviceClass, out restorer);

    /// <summary>Finds the restorer for a mechanism.</summary>
    public bool TryGetMechanismRestorer(
        string mechanism,
        [NotNullWhen(true)] out IMechanismRestorer? restorer) =>
        _mechanisms.TryGetValue(mechanism, out restorer);
}
