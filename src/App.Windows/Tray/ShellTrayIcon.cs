using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DeviceControl.App.Windows.Tray;

public sealed partial class ShellTrayIcon : IBalloonSurface, IDisposable
{
    private const int WmApp = 0x8000;
    private const int WmTrayCallback = WmApp + 1;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;

    private const int NimAdd = 0x00000000;
    private const int NimModify = 0x00000001;
    private const int NimDelete = 0x00000002;
    private const int NimSetVersion = 0x00000004;

    private const int NifMessage = 0x00000001;
    private const int NifIcon = 0x00000002;
    private const int NifTip = 0x00000004;
    private const int NifInfo = 0x00000010;
    internal const int NifShowTip = 0x00000080;

    private const int NiifInfo = 0x00000001;
    private const int NiifUser = 0x00000004;
    private const int NiifLargeIcon = 0x00000020;

    private const int NotifyIconVersion4 = 4;
    private const int TrayIconId = 1;
    private const int MaxTipLength = 127;

    private readonly CallbackWindow window;
    private readonly uint taskbarCreatedMessage;

    private Icon? icon;
    private Icon? balloonIcon;
    private string text = string.Empty;
    private ContextMenuStrip? contextMenuStrip;
    private bool visible;
    private bool added;
    private bool usingVersion4;
    private int disposed;

    public ShellTrayIcon()
    {
        taskbarCreatedMessage = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        window = new CallbackWindow(this);
    }

    public Icon? Icon
    {
        get => icon;
        set
        {
            icon = value;
            if (visible && added)
            {
                ModifyCore();
            }
        }
    }

    public Icon? BalloonIcon
    {
        get => balloonIcon;
        set => balloonIcon = value;
    }

    public string Text
    {
        get => text;
        set
        {
            text = value ?? string.Empty;
            if (visible && added)
            {
                ModifyCore();
            }
        }
    }

    public ContextMenuStrip? ContextMenuStrip
    {
        get => contextMenuStrip;
        set => contextMenuStrip = value;
    }

    public bool Visible
    {
        get => visible;
        set
        {
            if (visible == value && (!value || added))
            {
                return;
            }

            visible = value;
            if (value)
            {
                AddOrUpdateCore();
            }
            else
            {
                DeleteCore();
            }
        }
    }

    public bool IsVisible => visible && Volatile.Read(ref disposed) == 0;

    public event EventHandler? DoubleClick;

    public void Show(string title, string message)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(title);
        message ??= string.Empty;

        if (!visible)
        {
            throw new InvalidOperationException("Tray icon is not visible.");
        }

        if (!added && !AddOrUpdateCore())
        {
            throw new Win32Exception("Tray icon could not be registered with the shell.");
        }

        var data = BuildBalloonData(
            window.Handle,
            TrayIconId,
            title,
            message,
            balloonIcon?.Handle ?? IntPtr.Zero,
            tooltip: text,
            version4: usingVersion4);

        if (!NativeMethods.ShellNotifyIcon(NimModify, ref data))
        {
            throw new InvalidOperationException("Shell_NotifyIconW failed to display balloon notification.");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        visible = false;
        DeleteCore();
        window.DestroyOwnedHandle();
        contextMenuStrip = null;
        icon = null;
        balloonIcon = null;
    }

    internal static int ResolveIconFlags(bool version4) =>
        NifMessage | NifIcon | NifTip | (version4 ? NifShowTip : 0);

    internal static NativeMethods.NotifyIconData BuildBalloonData(
        IntPtr windowHandle,
        int iconId,
        string title,
        string message,
        IntPtr balloonIconHandle,
        string? tooltip = null,
        bool version4 = true)
    {
        var effectiveTitle = string.IsNullOrWhiteSpace(title) ? "Device Control" : title.Trim();
        var flags = NifInfo;
        if (version4)
        {
            flags |= NifShowTip;
        }

        if (tooltip is not null)
        {
            flags |= NifTip;
        }

        var data = new NativeMethods.NotifyIconData
        {
            cbSize = Marshal.SizeOf<NativeMethods.NotifyIconData>(),
            hWnd = windowHandle,
            uID = iconId,
            uFlags = flags,
            szTip = tooltip is null ? string.Empty : Truncate(tooltip, MaxTipLength),
            szInfoTitle = Truncate(effectiveTitle, TrayNotifier.MaxTitleLength),
            szInfo = Truncate(message ?? string.Empty, TrayNotifier.MaxMessageLength),
            uTimeoutOrVersion = TrayNotifier.BalloonTimeoutMilliseconds,
        };

        if (balloonIconHandle != IntPtr.Zero)
        {
            data.dwInfoFlags = NiifUser | NiifLargeIcon;
            data.hBalloonIcon = balloonIconHandle;
        }
        else
        {
            data.dwInfoFlags = NiifInfo;
        }

        return data;
    }

    private bool AddOrUpdateCore()
    {
        if (Volatile.Read(ref disposed) != 0 || window.Handle == IntPtr.Zero)
        {
            return false;
        }

        if (added)
        {
            return ModifyCore();
        }

        var data = BuildIconData(NifMessage | NifIcon | NifTip);
        if (!NativeMethods.ShellNotifyIcon(NimAdd, ref data))
        {
            return false;
        }

        added = true;

        var versionData = new NativeMethods.NotifyIconData
        {
            cbSize = Marshal.SizeOf<NativeMethods.NotifyIconData>(),
            hWnd = window.Handle,
            uID = TrayIconId,
            uTimeoutOrVersion = NotifyIconVersion4,
        };
        usingVersion4 = NativeMethods.ShellNotifyIcon(NimSetVersion, ref versionData);
        if (usingVersion4)
        {
            // NOTIFYICON_VERSION_4 suppresses standard tooltips until NIF_SHOWTIP is applied via NIM_MODIFY.
            _ = ModifyCore();
        }

        return true;
    }

    private bool ModifyCore()
    {
        if (Volatile.Read(ref disposed) != 0 || !added || window.Handle == IntPtr.Zero)
        {
            return false;
        }

        var data = BuildIconData(ResolveIconFlags(usingVersion4));
        return NativeMethods.ShellNotifyIcon(NimModify, ref data);
    }

    private void DeleteCore()
    {
        if (!added || window.Handle == IntPtr.Zero)
        {
            added = false;
            return;
        }

        var data = new NativeMethods.NotifyIconData
        {
            cbSize = Marshal.SizeOf<NativeMethods.NotifyIconData>(),
            hWnd = window.Handle,
            uID = TrayIconId,
        };
        _ = NativeMethods.ShellNotifyIcon(NimDelete, ref data);
        added = false;
        usingVersion4 = false;
    }

    private NativeMethods.NotifyIconData BuildIconData(int flags) =>
        new()
        {
            cbSize = Marshal.SizeOf<NativeMethods.NotifyIconData>(),
            hWnd = window.Handle,
            uID = TrayIconId,
            uFlags = flags,
            uCallbackMessage = WmTrayCallback,
            hIcon = icon?.Handle ?? IntPtr.Zero,
            szTip = Truncate(text, MaxTipLength),
        };

    private void HandleWindowMessage(ref Message m)
    {
        if (taskbarCreatedMessage != 0 && m.Msg == (int)taskbarCreatedMessage)
        {
            added = false;
            if (visible && Volatile.Read(ref disposed) == 0)
            {
                AddOrUpdateCore();
            }

            return;
        }

        if (m.Msg != WmTrayCallback || Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        var notificationMsg = unchecked((int)(m.LParam.ToInt64() & 0xFFFF));
        if (notificationMsg == WmLButtonDblClk)
        {
            DoubleClick?.Invoke(this, EventArgs.Empty);
            return;
        }

        var shouldOpenMenu = usingVersion4
            ? notificationMsg == WmContextMenu
            : notificationMsg is WmContextMenu or WmRButtonUp;
        if (shouldOpenMenu)
        {
            ShowContextMenu();
        }
    }

    private void ShowContextMenu()
    {
        var menu = contextMenuStrip;
        if (menu is null || menu.IsDisposed || window.Handle == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.SetForegroundWindow(window.Handle);
        menu.Show(Cursor.Position);
        NativeMethods.PostMessage(window.Handle, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..(maxLength - 1)] + "…";

    private sealed class CallbackWindow : NativeWindow
    {
        private readonly ShellTrayIcon owner;

        public CallbackWindow(ShellTrayIcon owner)
        {
            this.owner = owner;
            CreateHandle(new CreateParams
            {
                Caption = "DeviceControl.ShellTrayIcon",
            });
        }

        protected override void WndProc(ref Message m)
        {
            owner.HandleWindowMessage(ref m);
            base.WndProc(ref m);
        }

        public void DestroyOwnedHandle()
        {
            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
            }
        }
    }

    internal static partial class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct NotifyIconData
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uID;
            public int uFlags;
            public int uCallbackMessage;
            public IntPtr hIcon;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;

            public int dwState;
            public int dwStateMask;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;

            public int uTimeoutOrVersion;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;

            public int dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ShellNotifyIcon(int dwMessage, ref NotifyIconData lpData);

        [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
        internal static partial uint RegisterWindowMessage(string lpString);

        [LibraryImport("user32.dll", EntryPoint = "SetForegroundWindow")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool SetForegroundWindow(IntPtr hWnd);

        [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    }
}
