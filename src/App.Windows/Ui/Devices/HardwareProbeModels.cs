using System.Collections.ObjectModel;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui.Devices;

public sealed record HardwareDeviceEntry(
    string Id,
    string Name,
    string StateLabel,
    bool IsDisabledByHardware = false,
    string? Detail = null);

public sealed record HardwareFamilyInventory(
    ConfigDeviceKind Family,
    IReadOnlyList<HardwareDeviceEntry> Devices,
    string? Warning = null)
{
    public bool HasWarning => !string.IsNullOrWhiteSpace(Warning);

    public static HardwareFamilyInventory Empty(ConfigDeviceKind family, string? warning = null) =>
        new(family, Array.Empty<HardwareDeviceEntry>(), warning);
}

public sealed record HardwareInventorySnapshot(
    IReadOnlyDictionary<ConfigDeviceKind, HardwareFamilyInventory> Families,
    DateTimeOffset ProbedAt)
{
    public static HardwareInventorySnapshot Empty { get; } = CreateEmpty();

    public HardwareFamilyInventory GetFamily(ConfigDeviceKind family) =>
        Families.TryGetValue(family, out var inventory)
            ? inventory
            : HardwareFamilyInventory.Empty(family);

    private static HardwareInventorySnapshot CreateEmpty()
    {
        var map = new Dictionary<ConfigDeviceKind, HardwareFamilyInventory>(
            ActionStatusSnapshot.V1Families.Count);
        foreach (var family in ActionStatusSnapshot.V1Families)
        {
            map[family] = HardwareFamilyInventory.Empty(family);
        }

        return new HardwareInventorySnapshot(
            new ReadOnlyDictionary<ConfigDeviceKind, HardwareFamilyInventory>(map),
            DateTimeOffset.MinValue);
    }
}

public interface IHardwareInventoryProbe
{
    Task<HardwareInventorySnapshot> ProbeAsync(CancellationToken cancellationToken);
}
