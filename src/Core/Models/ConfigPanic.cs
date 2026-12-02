namespace DeviceControl.Core.Models;

public sealed record ConfigPanic
{
    public static IReadOnlyList<ConfigPanicCategory> DefaultIncludes { get; } = Array.AsReadOnly(
        new[]
        {
            ConfigPanicCategory.Mic,
            ConfigPanicCategory.Camera,
            ConfigPanicCategory.Bluetooth,
            ConfigPanicCategory.Wifi,
            ConfigPanicCategory.Ethernet,
        });

    public IReadOnlyList<ConfigPanicCategory> Includes { get; init; } = DefaultIncludes;
}
