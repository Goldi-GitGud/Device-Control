using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DeviceControl.App.Windows.Ui.Theme;

public static partial class UiThemeApplier
{
    private static void ApplyNativeChrome(Control control, bool useDarkChrome)
    {
        var state = NativeThemeStates.GetOrCreateValue(control);
        state.UseDarkChrome = useDarkChrome;

        if (!state.Hooked)
        {
            state.Hooked = true;
            control.HandleCreated += OnControlHandleCreatedForNativeTheme;
        }

        if (control.IsHandleCreated)
        {
            ApplyNativeChromeCore(control, useDarkChrome);
        }
    }

    private static void OnControlHandleCreatedForNativeTheme(object? sender, EventArgs e)
    {
        if (sender is Control control && NativeThemeStates.TryGetValue(control, out var state))
        {
            state.AppliedHwnd = IntPtr.Zero;
            state.AppliedDarkChrome = null;
            ApplyNativeChromeCore(control, state.UseDarkChrome);
        }
    }

    private static void ApplyNativeChromeCore(Control control, bool useDarkChrome)
    {
        if (!OperatingSystem.IsWindows() || control.IsDisposed || control.Disposing || !control.IsHandleCreated)
        {
            return;
        }

        try
        {
            var hwnd = control.Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (NativeThemeStates.TryGetValue(control, out var state)
                && state.AppliedHwnd == hwnd
                && state.AppliedDarkChrome == useDarkChrome)
            {
                return;
            }

            if (control is ComboBox)
            {
                _ = SetWindowTheme(hwnd, useDarkChrome ? "DarkMode_CFD" : null, null);
                if (state is not null)
                {
                    state.AppliedHwnd = hwnd;
                    state.AppliedDarkChrome = useDarkChrome;
                }
                return;
            }

            _ = SetWindowTheme(hwnd, useDarkChrome ? "DarkMode_Explorer" : null, null);

            if (control is ListView)
            {
                var headerHwnd = SendMessage(hwnd, LvmGetHeader, IntPtr.Zero, IntPtr.Zero);
                if (headerHwnd != IntPtr.Zero)
                {
                    _ = SetWindowTheme(headerHwnd, useDarkChrome ? "DarkMode_ItemsView" : null, null);
                    _ = InvalidateRect(headerHwnd, IntPtr.Zero, true);
                }
            }

            if (state is not null)
            {
                state.AppliedHwnd = hwnd;
                state.AppliedDarkChrome = useDarkChrome;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            // Safe no-op when uxtheme dark mode APIs are unavailable.
        }
    }

    private static void ApplyDarkTitleBar(Control root, bool useDarkTitleBar)
    {
        if (!OperatingSystem.IsWindows() || root is not Form form || !form.IsHandleCreated)
        {
            return;
        }

        try
        {
            var hwnd = form.Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            var useDark = useDarkTitleBar ? 1 : 0;
            var hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
            if (hr != 0)
            {
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref useDark, sizeof(int));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            // Safe no-op when DWM is unavailable or window handle is shutting down.
        }
    }

    [LibraryImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DwmSetWindowAttribute(
        nint hwnd,
        int dwAttribute,
        ref int pvAttribute,
        int cbAttribute);

    [LibraryImport("uxtheme.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int SetWindowTheme(
        nint hwnd,
        string? pszSubAppName,
        string? pszSubIdList);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SendMessage(
        nint hWnd,
        int msg,
        nint wParam,
        nint lParam);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InvalidateRect(
        nint hWnd,
        nint lpRect,
        [MarshalAs(UnmanagedType.Bool)] bool bErase);
}
