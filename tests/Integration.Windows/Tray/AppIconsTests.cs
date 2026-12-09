using System.Drawing;
using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class AppIconsTests
{
    [Fact]
    public void EmbeddedIcons_LoadWithDistinctTealAndRedPalettes()
    {
        using var idle = AppIcons.LoadIdleTrayIcon();
        using var cut = AppIcons.LoadCutTrayIcon();
        using var window = AppIcons.LoadWindowIcon();
        using var balloon = AppIcons.LoadBalloonIcon();

        Assert.True(idle.Width >= 16 && idle.Height >= 16);
        Assert.True(cut.Width >= 16 && cut.Height >= 16);
        Assert.True(window.Width >= 16 && window.Height >= 16);
        Assert.True(balloon.Width >= 48 && balloon.Height >= 48);

        var (idleR, idleG, idleB) = AverageColoredRgb(idle);
        var (cutR, cutG, cutB) = AverageColoredRgb(cut);

        Assert.True(idleG > idleR + 40 && idleB > idleR + 40, $"Expected teal idle icon, got RGB({idleR},{idleG},{idleB}).");
        Assert.True(cutR > cutG + 40 && cutR > cutB + 40, $"Expected red cut icon, got RGB({cutR},{cutG},{cutB}).");
    }

    [Fact]
    public void HasActiveCut_ReflectsOffFamiliesAndPrivacyCurtain()
    {
        Assert.False(AppIcons.HasActiveCut(ActionStatusSnapshot.Empty));
        Assert.True(AppIcons.HasActiveCut(ActionStatusSnapshot.Empty, privacyCurtainActive: true));

        var allOn = SnapshotWith(ConfigDeviceKind.Microphone, VerifiedActionState.On);
        Assert.False(AppIcons.HasActiveCut(allOn));

        var micOff = SnapshotWith(ConfigDeviceKind.Microphone, VerifiedActionState.Off);
        Assert.True(AppIcons.HasActiveCut(micOff));
    }

    private static ActionStatusSnapshot SnapshotWith(ConfigDeviceKind target, VerifiedActionState state)
    {
        var dict = new Dictionary<ConfigDeviceKind, DeviceFamilyStatus>(ActionStatusSnapshot.Empty.Families);
        dict[target] = new DeviceFamilyStatus(target, state);
        return new ActionStatusSnapshot(dict);
    }

    private static (double R, double G, double B) AverageColoredRgb(Icon icon)
    {
        using var bmp = icon.ToBitmap();
        double r = 0, g = 0, b = 0;
        var count = 0;

        for (var y = 0; y < bmp.Height; y++)
        {
            for (var x = 0; x < bmp.Width; x++)
            {
                var px = bmp.GetPixel(x, y);
                if (px.A < 128)
                {
                    continue;
                }

                // Exclude white DC lettering so background color dominates cleanly.
                if (px.R > 220 && px.G > 220 && px.B > 220)
                {
                    continue;
                }

                r += px.R;
                g += px.G;
                b += px.B;
                count++;
            }
        }

        Assert.True(count > 10, $"Expected colored pixels in {bmp.Width}x{bmp.Height} icon, found {count}.");
        return (r / count, g / count, b / count);
    }
}
