using System.Collections.ObjectModel;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui.Devices;

/// <summary>
/// Read-only snapshot of a single detected hardware device, audio endpoint, radio, or network adapter.
/// </summary>
public sealed record HardwareDeviceEntry(
    string Id,
    string Name,
    string StateLabel,
    bool IsDisabledByHardware = false,
    string? Detail = null);

/// <summary>
/// Read-only hardware inventory result for one v1 device family.
/// </summary>
public sealed record HardwareFamilyInventory(
    ConfigDeviceKind Family,
    IReadOnlyList<HardwareDeviceEntry> Devices,
    string? Warning = null)
{
    /// <summary>True when this family has a missing-device, disabled, or probe warning.</summary>
    public bool HasWarning => !string.IsNullOrWhiteSpace(Warning);

    /// <summary>Creates an empty inventory entry for <paramref name="family"/> with an optional warning.</summary>
    public static HardwareFamilyInventory Empty(ConfigDeviceKind family, string? warning = null) =>
        new(family, Array.Empty<HardwareDeviceEntry>(), warning);
}

/// <summary>
/// Immutable point-in-time hardware inventory across all five v1 device families.
/// </summary>
public sealed record HardwareInventorySnapshot(
    IReadOnlyDictionary<ConfigDeviceKind, HardwareFamilyInventory> Families,
    DateTimeOffset ProbedAt)
{
    /// <summary>Empty placeholder snapshot used before the initial probe completes.</summary>
    public static HardwareInventorySnapshot Empty { get; } = CreateEmpty();

    /// <summary>Returns the inventory for <paramref name="family"/>, or an empty fallback if missing.</summary>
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

/// <summary>
/// Asynchronous, read-only probe seam for enumerating v1 hardware families without mutating state.
/// </summary>
public interface IHardwareInventoryProbe
{
    /// <summary>
    /// Enumerates detected devices across all five v1 families off the UI thread.
    /// </summary>
    Task<HardwareInventorySnapshot> ProbeAsync(CancellationToken cancellationToken);
}
