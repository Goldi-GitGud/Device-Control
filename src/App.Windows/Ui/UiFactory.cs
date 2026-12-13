using System.Reflection;
using System.Runtime.InteropServices;

namespace DeviceControl.App.Windows.Ui;

internal static partial class UiFactory
{
    private const int WmSetRedraw = 0x000B;
    private const uint RdwInvalidate = 0x0001;
    private const uint RdwErase = 0x0004;
    private const uint RdwAllChildren = 0x0080;
    private const uint RdwFrame = 0x0400;

    private static readonly PropertyInfo? DoubleBufferedProperty =
        typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic);

    internal static void SuspendLayoutRecursive(Control root)
    {
        root.SuspendLayout();
        foreach (Control child in root.Controls)
        {
            SuspendLayoutRecursive(child);
        }
    }

    internal static void ResumeLayoutRecursive(Control root, bool performLayout)
    {
        foreach (Control child in root.Controls)
        {
            ResumeLayoutRecursive(child, performLayout: false);
        }

        root.ResumeLayout(performLayout: false);
        if (performLayout)
        {
            PerformLayoutRecursive(root);
        }
    }

    internal static void PerformLayoutRecursive(Control root)
    {
        root.PerformLayout();
        foreach (Control child in root.Controls)
        {
            if (child.HasChildren)
            {
                PerformLayoutRecursive(child);
            }
        }
    }

    internal static void EnableDoubleBuffering(Control control)
    {
        DoubleBufferedProperty?.SetValue(control, true);
    }

    internal static void SetRedraw(Control control, bool enabled)
    {
        if (!OperatingSystem.IsWindows() || control.IsDisposed || control.Disposing || !control.IsHandleCreated)
        {
            return;
        }

        var handle = control.Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        _ = SendMessage(handle, WmSetRedraw, enabled ? 1 : 0, IntPtr.Zero);
        if (enabled)
        {
            _ = RedrawWindow(handle, IntPtr.Zero, IntPtr.Zero, RdwInvalidate | RdwErase | RdwAllChildren | RdwFrame);
        }
    }

    internal static Label Label(
        string text,
        Font? font = null,
        Color? foreColor = null,
        DockStyle dock = DockStyle.None,
        AnchorStyles anchor = AnchorStyles.Left,
        Padding? margin = null,
        string? accessibleName = null,
        bool autoSize = true,
        bool useMnemonic = false)
    {
        var label = new Label
        {
            Text = text,
            AutoSize = autoSize,
            UseMnemonic = useMnemonic,
            Margin = margin ?? new Padding(0),
        };
        if (dock != DockStyle.None)
        {
            label.Dock = dock;
        }
        else
        {
            label.Anchor = anchor;
        }
        if (font is not null)
        {
            label.Font = font;
        }

        if (foreColor.HasValue)
        {
            label.ForeColor = foreColor.Value;
        }

        if (!string.IsNullOrEmpty(accessibleName))
        {
            label.AccessibleName = accessibleName;
        }

        return label;
    }

    internal static Button Button(
        string text,
        string accessibleName,
        EventHandler onClick,
        Size? minSize = null,
        Padding? margin = null,
        AnchorStyles anchor = AnchorStyles.Left,
        int? tabIndex = null,
        string? name = null)
    {
        var button = new Button
        {
            Text = text,
            AccessibleName = accessibleName,
            AutoSize = true,
            Anchor = anchor,
            Margin = margin ?? new Padding(0, 0, 8, 0),
        };
        if (minSize.HasValue)
        {
            button.MinimumSize = minSize.Value;
        }

        if (tabIndex.HasValue)
        {
            button.TabIndex = tabIndex.Value;
        }

        if (!string.IsNullOrEmpty(name))
        {
            button.Name = name;
        }

        button.Click += onClick;
        return button;
    }

    internal static CheckBox CheckBox(
        string text,
        string accessibleName,
        EventHandler? onCheckedChanged = null,
        Padding? margin = null,
        object? tag = null,
        string? name = null,
        Color? foreColor = null)
    {
        var checkBox = new CheckBox
        {
            Text = text,
            AccessibleName = accessibleName,
            AutoSize = true,
            Margin = margin ?? new Padding(0),
            Tag = tag,
        };
        if (!string.IsNullOrEmpty(name))
        {
            checkBox.Name = name;
        }

        if (foreColor.HasValue)
        {
            checkBox.ForeColor = foreColor.Value;
        }

        if (onCheckedChanged is not null)
        {
            checkBox.CheckedChanged += onCheckedChanged;
        }

        return checkBox;
    }

    internal static Panel NoticeBanner(
        string text,
        string panelAccessibleName,
        string labelAccessibleName,
        out Label label,
        Padding? margin = null,
        Padding? padding = null,
        bool visible = true)
    {
        label = new Label
        {
            Text = text,
            AutoSize = true,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            Margin = new Padding(0),
            AccessibleName = labelAccessibleName,
        };

        var panel = new BannerPanel
        {
            AutoSize = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            Margin = margin ?? new Padding(0, 0, 0, 6),
            Padding = padding ?? new Padding(10, 8, 10, 8),
            Visible = visible,
            AccessibleName = panelAccessibleName,
        };
        panel.SuspendLayout();
        panel.Controls.Add(label);
        panel.ResumeLayout(performLayout: false);
        return panel;
    }

    internal sealed class RefreshGate : IDisposable
    {
        private CancellationTokenSource? activeCts;
        private long generation;

        internal long CurrentGeneration => generation;

        internal (CancellationTokenSource LocalCts, CancellationToken Token, long Generation) Begin(
            CancellationToken externalToken = default)
        {
            Cancel();
            generation++;
            var next = externalToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(externalToken)
                : new CancellationTokenSource();
            activeCts = next;
            return (next, next.Token, generation);
        }

        internal bool IsInvalidated(CancellationTokenSource localCts, long tokenGeneration) =>
            localCts.IsCancellationRequested || tokenGeneration != generation;

        internal void Release(CancellationTokenSource localCts)
        {
            if (ReferenceEquals(activeCts, localCts))
            {
                activeCts = null;
            }

            localCts.Dispose();
        }

        internal void Cancel()
        {
            var existing = activeCts;
            activeCts = null;
            if (existing is null)
            {
                return;
            }

            try
            {
                existing.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose() => Cancel();
    }

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SendMessage(nint hWnd, int msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RedrawWindow(nint hWnd, nint lprcUpdate, nint hrgnUpdate, uint flags);
}
