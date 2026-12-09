using System.Drawing;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Tray;

public static class AppIcons
{
    private const string IdleResourceName = "DeviceControl.App.Windows.Assets.DeviceControl.ico";
    private const string CutResourceName = "DeviceControl.App.Windows.Assets.DeviceControlCut.ico";

    public static Icon LoadIdleTrayIcon() => LoadEmbeddedIcon(IdleResourceName, SystemInformation.SmallIconSize);

    public static Icon LoadCutTrayIcon() => LoadEmbeddedIcon(CutResourceName, SystemInformation.SmallIconSize);

    public static Icon LoadBalloonIcon() => LoadEmbeddedIcon(IdleResourceName, new Size(64, 64));

    public static Icon LoadWindowIcon() => LoadEmbeddedIcon(IdleResourceName, new Size(32, 32));

    public static bool HasActiveCut(
        ActionStatusSnapshot snapshot,
        bool privacyCurtainActive = false,
        bool hasPersistedOff = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (privacyCurtainActive || hasPersistedOff)
        {
            return true;
        }

        foreach (var status in snapshot.Families.Values)
        {
            if (status.State == VerifiedActionState.Off)
            {
                return true;
            }
        }

        return false;
    }

    private static Icon LoadEmbeddedIcon(string resourceName, Size size)
    {
        try
        {
            using var stream = typeof(AppIcons).Assembly.GetManifestResourceStream(resourceName);
            if (stream is not null)
            {
                return new Icon(stream, size);
            }
        }
        catch (Exception)
        {
        }

        return (Icon)SystemIcons.Application.Clone();
    }
}
