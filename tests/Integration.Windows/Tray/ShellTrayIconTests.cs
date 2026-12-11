using System.Reflection;
using System.Runtime.InteropServices;
using DeviceControl.App.Windows.Tray;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class ShellTrayIconTests
{
    [Fact]
    public void Every_declared_entry_point_exists_in_its_library()
    {
        var declared = typeof(ShellTrayIcon.NativeMethods)
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(method => new
            {
                Method = method,
                Import = method.GetCustomAttribute<DllImportAttribute>(),
            })
            .Where(candidate => candidate.Import is not null)
            .Select(candidate => new
            {
                candidate.Method.Name,
                Library = candidate.Import!.Value,
                EntryPoint = string.IsNullOrEmpty(candidate.Import.EntryPoint)
                    ? candidate.Method.Name
                    : candidate.Import.EntryPoint!,
            })
            .ToArray();

        Assert.Equal(4, declared.Length);

        foreach (var entry in declared)
        {
            Assert.True(NativeLibrary.TryLoad(entry.Library, out var library), $"Failed to load {entry.Library}.");
            try
            {
                Assert.True(
                    NativeLibrary.TryGetExport(library, entry.EntryPoint, out _),
                    $"Missing {entry.Library}!{entry.EntryPoint} for {entry.Name}.");
            }
            finally
            {
                NativeLibrary.Free(library);
            }
        }
    }

    [Fact]
    public void BuildBalloonData_SetsLargeCustomIconAndFallbackTitleAndTruncatesBounds()
    {
        var fakeIconHandle = new IntPtr(0x123456);
        var longTitle = new string('T', 100);
        var longBody = new string('B', 400);

        var data = ShellTrayIcon.BuildBalloonData(
            new IntPtr(42),
            1,
            longTitle,
            longBody,
            fakeIconHandle);

        Assert.Equal(Marshal.SizeOf<ShellTrayIcon.NativeMethods.NotifyIconData>(), data.cbSize);
        Assert.Equal(new IntPtr(42), data.hWnd);
        Assert.Equal(1, data.uID);
        Assert.Equal(fakeIconHandle, data.hBalloonIcon);
        Assert.Equal(0x00000004 | 0x00000020, data.dwInfoFlags);
        Assert.Equal(TrayNotifier.MaxTitleLength, data.szInfoTitle.Length);
        Assert.Equal(TrayNotifier.MaxMessageLength, data.szInfo.Length);

        var fallback = ShellTrayIcon.BuildBalloonData(
            new IntPtr(42),
            1,
            "   ",
            "Body",
            IntPtr.Zero);
        Assert.Equal("Device Control", fallback.szInfoTitle);
        Assert.Equal(0x00000001, fallback.dwInfoFlags);
        Assert.Equal(IntPtr.Zero, fallback.hBalloonIcon);
    }

    [Fact]
    public void ResolveIconFlags_IncludesShowTipForVersion4Only()
    {
        var v4 = ShellTrayIcon.ResolveIconFlags(version4: true);
        Assert.True((v4 & ShellTrayIcon.NifShowTip) != 0);
        Assert.True((v4 & 0x00000004) != 0);

        var legacy = ShellTrayIcon.ResolveIconFlags(version4: false);
        Assert.True((legacy & ShellTrayIcon.NifShowTip) == 0);
        Assert.True((legacy & 0x00000004) != 0);
    }

    [Fact]
    public void BuildBalloonData_PreservesShowTipAndTruncatesTooltipInVersion4()
    {
        var longTip = new string('H', 160);
        var data = ShellTrayIcon.BuildBalloonData(
            new IntPtr(42),
            1,
            "Mic muted",
            "Status: Success",
            new IntPtr(0x1234),
            tooltip: longTip,
            version4: true);

        Assert.True((data.uFlags & 0x00000010) != 0);
        Assert.True((data.uFlags & 0x00000004) != 0);
        Assert.True((data.uFlags & ShellTrayIcon.NifShowTip) != 0);
        Assert.Equal(127, data.szTip.Length);
        Assert.EndsWith("…", data.szTip, StringComparison.Ordinal);

        var legacy = ShellTrayIcon.BuildBalloonData(
            new IntPtr(42),
            1,
            "Mic muted",
            "Status: Success",
            IntPtr.Zero,
            tooltip: null,
            version4: false);

        Assert.True((legacy.uFlags & ShellTrayIcon.NifShowTip) == 0);
        Assert.True((legacy.uFlags & 0x00000004) == 0);
    }
}
