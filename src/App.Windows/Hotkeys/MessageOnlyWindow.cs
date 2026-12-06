using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DeviceControl.App.Windows.Hotkeys;

internal sealed class MessageOnlyWindow : IDisposable
{
    private const string ClassName = "DeviceControl.App.Windows.Hotkeys.MessageWindow";

    private static readonly Win32.WndProcDelegate WindowProc = StaticWindowProc;
    private static readonly ConcurrentDictionary<IntPtr, MessageOnlyWindow> LiveWindows = new();
    private static readonly object ClassLock = new();
    private static bool classRegistered;

    private readonly Action<IntPtr>? onRawInput;
    private readonly Action? onSyncMouse;
    private IntPtr handle;

    internal MessageOnlyWindow(Action<IntPtr>? onRawInput, Action? onSyncMouse = null)
    {
        this.onRawInput = onRawInput;
        this.onSyncMouse = onSyncMouse;
    }

    internal IntPtr Handle => handle;

    internal void Create()
    {
        if (handle != IntPtr.Zero)
        {
            throw new InvalidOperationException("The message window is already created.");
        }

        EnsureClassRegistered();
        var instance = Win32.GetModuleHandle(null);
        var created = Win32.CreateWindowEx(
            0,
            ClassName,
            string.Empty,
            0,
            0,
            0,
            0,
            0,
            Win32.HwndMessage,
            IntPtr.Zero,
            instance,
            IntPtr.Zero);

        if (created == IntPtr.Zero)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not create the hotkey message window.");
        }

        handle = created;
        LiveWindows[created] = this;
    }

    internal void Destroy()
    {
        var current = handle;
        if (current == IntPtr.Zero)
        {
            return;
        }

        handle = IntPtr.Zero;
        LiveWindows.TryRemove(current, out _);
        Win32.DestroyWindow(current);
    }

    public void Dispose()
    {
        Destroy();
        GC.SuppressFinalize(this);
    }

    private static void EnsureClassRegistered()
    {
        lock (ClassLock)
        {
            if (classRegistered)
            {
                return;
            }

            var windowClass = new Win32.WndClassEx
            {
                Size = (uint)Marshal.SizeOf<Win32.WndClassEx>(),
                WndProc = Marshal.GetFunctionPointerForDelegate(WindowProc),
                Instance = Win32.GetModuleHandle(null),
                ClassName = ClassName,
            };

            if (Win32.RegisterClassEx(ref windowClass) == 0)
            {
                var error = Marshal.GetLastWin32Error();
                if (error != Win32.ErrorClassAlreadyExists)
                {
                    throw new Win32Exception(error, "Could not register the hotkey message window class.");
                }
            }

            classRegistered = true;
        }
    }

    private static IntPtr StaticWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (LiveWindows.TryGetValue(hWnd, out var window))
        {
            return window.HandleMessage(hWnd, msg, wParam, lParam);
        }

        return Win32.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private IntPtr HandleMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == Win32.WmInput)
        {
            onRawInput?.Invoke(lParam);
        }
        else if (msg == Win32.WmAppSyncMouse)
        {
            onSyncMouse?.Invoke();
            return IntPtr.Zero;
        }

        // WM_INPUT must reach DefWindowProc so the raw input buffer is released.
        return Win32.DefWindowProc(hWnd, msg, wParam, lParam);
    }
}
