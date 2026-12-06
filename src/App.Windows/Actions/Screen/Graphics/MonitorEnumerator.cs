using System.Runtime.InteropServices;

namespace DeviceControl.App.Windows.Actions.Screen.Graphics;

internal sealed record MonitorDescriptor(
    nint HMonitor,
    string DeviceName,
    string FriendlyName,
    Rectangle Bounds,
    bool IsPrimary);

internal static unsafe class MonitorEnumerator
{
    private const uint MonitorInfoFPrimary = 0x00000001;

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, nint lprcMonitor, nint dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoExW
    {
        public int CbSize;
        public Win32Rect RcMonitor;
        public Win32Rect RcWork;
        public uint DwFlags;
        public fixed char SzDevice[32];
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(
        nint hdc,
        nint lprcClip,
        MonitorEnumProc lpfnEnum,
        nint dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint hMonitor, MonitorInfoExW* lpmi);

    internal static IReadOnlyList<MonitorDescriptor> Enumerate()
    {
        var raw = new List<(nint Handle, string DeviceName, Rectangle Bounds, bool IsPrimary)>();

        MonitorEnumProc callback = (hMon, _, _, _) =>
        {
            var info = new MonitorInfoExW
            {
                CbSize = sizeof(MonitorInfoExW),
            };

            if (GetMonitorInfoW(hMon, &info))
            {
                var deviceSpan = new ReadOnlySpan<char>(info.SzDevice, 32);
                var nullIdx = deviceSpan.IndexOf('\0');
                var deviceName = (nullIdx >= 0 ? deviceSpan.Slice(0, nullIdx) : deviceSpan).ToString().Trim();
                if (string.IsNullOrEmpty(deviceName))
                {
                    deviceName = $@"\\.\DISPLAY{raw.Count + 1}";
                }

                var bounds = new Rectangle(
                    info.RcMonitor.Left,
                    info.RcMonitor.Top,
                    Math.Max(1, info.RcMonitor.Right - info.RcMonitor.Left),
                    Math.Max(1, info.RcMonitor.Bottom - info.RcMonitor.Top));
                var isPrimary = (info.DwFlags & MonitorInfoFPrimary) != 0;
                raw.Add((hMon, deviceName, bounds, isPrimary));
            }

            return true;
        };

        _ = EnumDisplayMonitors(0, 0, callback, 0);
        GC.KeepAlive(callback);

        raw.Sort(static (a, b) =>
        {
            var primaryCmp = b.IsPrimary.CompareTo(a.IsPrimary);
            if (primaryCmp != 0)
            {
                return primaryCmp;
            }

            var leftCmp = a.Bounds.Left.CompareTo(b.Bounds.Left);
            if (leftCmp != 0)
            {
                return leftCmp;
            }

            return a.Bounds.Top.CompareTo(b.Bounds.Top);
        });

        var result = new List<MonitorDescriptor>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
        {
            var entry = raw[i];
            var primaryPrefix = entry.IsPrimary ? "Primary, " : string.Empty;
            var friendlyName = $"Display {i + 1} ({primaryPrefix}{entry.Bounds.Width}x{entry.Bounds.Height})";
            result.Add(new MonitorDescriptor(
                entry.Handle,
                entry.DeviceName,
                friendlyName,
                entry.Bounds,
                entry.IsPrimary));
        }

        return result;
    }

    internal static MonitorDescriptor? ResolveMonitor(
        IReadOnlyList<MonitorDescriptor> monitors,
        string? preferredDeviceName)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        if (monitors.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(preferredDeviceName))
        {
            var trimmed = preferredDeviceName.Trim();
            foreach (var monitor in monitors)
            {
                if (string.Equals(monitor.DeviceName, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return monitor;
                }
            }
        }

        foreach (var monitor in monitors)
        {
            if (monitor.IsPrimary)
            {
                return monitor;
            }
        }

        return monitors[0];
    }
}
