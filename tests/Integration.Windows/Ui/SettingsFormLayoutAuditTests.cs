using System.Drawing;
using System.Windows.Forms;
using DeviceControl.App.Windows.Ui;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Config;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui;

public sealed class SettingsFormLayoutAuditTests
{
    private static readonly string[] PageIds =
    [
        "status",
        "shortcuts",
        "panic",
        "hardware",
        "logs",
        "service",
        "appearance",
    ];

    private const string SampleConfigJson = """
        {
          "schemaVersion": 1,
          "settings": {
            "logging": { "level": "info" },
            "autostart": false,
            "panic": { "includes": [ "mic", "camera", "bluetooth", "wifi", "ethernet" ] }
          },
          "actions": [
            { "id": "mic.toggle", "type": "device", "device": "auto" },
            { "id": "camera.toggle", "type": "device", "device": "auto" },
            { "id": "panic.all", "type": "panic" },
            { "id": "launch.notepad", "type": "launch", "executable": "C:\\Windows\\System32\\notepad.exe", "arguments": [] },
            { "id": "audio.notify", "type": "audio", "file": "C:\\Windows\\Media\\Windows Notify System Generic.wav" }
          ],
          "triggers": [
            { "hotkey": "Ctrl+Alt+M", "action": "mic.toggle" },
            { "hotkey": "Ctrl+Alt+C", "action": "camera.toggle" },
            { "hotkey": "Ctrl+Alt+Shift+P", "action": "panic.all" }
          ]
        }
        """;

    [Theory]
    [InlineData("Dark", 1160, 760, 2)]
    [InlineData("Dark", 860, 580, 2)]
    [InlineData("Light", 1160, 760, 1)]
    public void CreateDefault_AllPagesMaintainCleanLayoutAndScrollbars(string presetName, int width, int height, int passes)
    {
        StaTestRunner.Run(() =>
        {
            using var tempDir = new TempUiDirectory($"layout-audit-{presetName}-{width}x{height}");
            var themePath = tempDir.PathFor("theme.json");
            var theme = string.Equals(presetName, "Dark", StringComparison.Ordinal) ? UiTheme.Dark : UiTheme.Light;
            UiThemeStore.Save(themePath, theme);

            var services = new FakeSettingsHostServices
            {
                ConfigPath = tempDir.PathFor("config.json"),
                AppLogDirectory = tempDir.PathFor("applogs"),
                ServiceLogDirectory = tempDir.PathFor("servicelogs"),
                LoadResultToReturn = ConfigLoader.Parse(SampleConfigJson),
            };

            using var form = SettingsForm.CreateDefault(services, (_, _) => true, themePath);
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-32000, -32000);
            form.ClientSize = new Size(width, height);
            form.Show();
            Application.DoEvents();

            var hostPanel = FindControl<Panel>(form, static c => c.AccessibleName == "Settings page host");
            Assert.NotNull(hostPanel);

            var issues = new List<string>();
            for (var pass = 1; pass <= passes; pass++)
            {
                foreach (var pageId in PageIds)
                {
                    Assert.True(form.SelectPage(pageId), $"Failed to select page '{pageId}' on pass {pass}.");
                    Application.DoEvents();
                    AuditActivePage(hostPanel!, pageId, pass, theme.IsDark, issues);
                }
            }

            form.Close();
            Assert.True(issues.Count == 0, $"Layout audit failures ({presetName} {width}x{height}):\n" + string.Join("\n", issues));
        });
    }

    private static void AuditActivePage(Panel hostPanel, string pageId, int pass, bool isDark, List<string> issues)
    {
        var prefix = $"[{pageId} pass {pass}]";
        var visiblePages = hostPanel.Controls.OfType<SettingsPageBase>().Where(static p => p.Visible).ToList();
        if (visiblePages.Count != 1)
        {
            issues.Add($"{prefix} Expected 1 visible SettingsPageBase, found {visiblePages.Count}.");
            return;
        }

        var page = visiblePages[0];
        var hostClient = hostPanel.ClientSize;
        if (Math.Abs(page.Width - hostClient.Width) > 2 || Math.Abs(page.Height - hostClient.Height) > 2)
        {
            issues.Add($"{prefix} Page size {page.Size} does not fill host ClientSize {hostClient}.");
        }

        InspectControlTree(page, isDark, prefix, issues);
    }

    private static void InspectControlTree(Control control, bool isDark, string prefix, List<string> issues)
    {
        if (!control.Visible)
        {
            return;
        }

        var hasContent = control is not Label lbl || !string.IsNullOrEmpty(lbl.Text);
        if (hasContent && (control.Width <= 0 || control.Height <= 0))
        {
            issues.Add($"{prefix} Zero-sized visible control {Describe(control)} Bounds={control.Bounds}.");
        }

        InspectParentFit(control, prefix, issues);

        if (control is ScrollableControl { AutoScroll: true } scSelf
            && scSelf.AutoScrollMinSize.Height > scSelf.ClientSize.Height
            && !scSelf.VerticalScroll.Visible)
        {
            issues.Add($"{prefix} Missing vertical scrollbar on {Describe(control)}: AutoScrollMinHeight={scSelf.AutoScrollMinSize.Height}, ClientHeight={scSelf.ClientSize.Height}.");
        }

        if (isDark && control is GroupBox gb && gb.ForeColor.GetBrightness() <= 0.5f)
        {
            issues.Add($"{prefix} Dark-mode GroupBox caption too dark on {Describe(gb)}: ForeColor={gb.ForeColor}.");
        }

        if (control is StackPanel or RowPanel)
        {
            CheckSiblingOverlaps(control, prefix, issues);
        }

        foreach (Control child in control.Controls)
        {
            InspectControlTree(child, isDark, prefix, issues);
        }
    }

    private static void InspectParentFit(Control control, string prefix, List<string> issues)
    {
        var parent = control.Parent;
        if (parent is null)
        {
            return;
        }

        if (control is Label lbl && !string.IsNullOrEmpty(lbl.Text) && lbl.Right > parent.ClientSize.Width + 6)
        {
            issues.Add($"{prefix} Horizontal label overflow {Describe(lbl)}: Right={lbl.Right}, ParentWidth={parent.ClientSize.Width}.");
        }
        else if (control is Button or ComboBox or TextBox or CheckBox)
        {
            var effectiveWidth = parent is ScrollableControl { AutoScroll: true } sc && sc.AutoScrollMinSize.Width > sc.ClientSize.Width
                ? sc.AutoScrollMinSize.Width
                : parent.ClientSize.Width;
            if (control.Right > effectiveWidth + 2)
            {
                issues.Add($"{prefix} Horizontal control overflow {Describe(control)}: Right={control.Right}, ParentWidth={effectiveWidth}.");
            }
        }

        if (parent is ScrollableControl { AutoScroll: true } scParent)
        {
            var scrollableHeight = Math.Max(scParent.ClientSize.Height, scParent.AutoScrollMinSize.Height);
            if (control.Bottom > scrollableHeight + 2)
            {
                issues.Add($"{prefix} Vertical AutoScroll overflow {Describe(control)}: Bottom={control.Bottom}, ScrollableHeight={scrollableHeight}.");
            }
        }
        else if (control.Bottom > parent.ClientSize.Height + 2)
        {
            issues.Add($"{prefix} Vertical overflow {Describe(control)}: Bottom={control.Bottom}, ParentHeight={parent.ClientSize.Height}.");
        }
    }

    private static void CheckSiblingOverlaps(Control container, string prefix, List<string> issues)
    {
        var visibleChildren = container.Controls
            .Cast<Control>()
            .Where(static c => c.Visible && c.Width > 0 && c.Height > 0)
            .ToList();

        for (var i = 0; i < visibleChildren.Count; i++)
        {
            for (var j = i + 1; j < visibleChildren.Count; j++)
            {
                if (visibleChildren[i].Bounds.IntersectsWith(visibleChildren[j].Bounds))
                {
                    issues.Add($"{prefix} Overlapping siblings in {Describe(container)}: {Describe(visibleChildren[i])} ({visibleChildren[i].Bounds}) vs {Describe(visibleChildren[j])} ({visibleChildren[j].Bounds}).");
                }
            }
        }
    }

    private static string Describe(Control control)
    {
        var id = !string.IsNullOrEmpty(control.Name) ? control.Name : control.Text;
        return string.IsNullOrEmpty(id) ? control.GetType().Name : $"{control.GetType().Name}({id})";
    }

    private static T? FindControl<T>(Control root, Func<T, bool> predicate) where T : Control
    {
        foreach (Control child in root.Controls)
        {
            if (child is T typed && predicate(typed))
            {
                return typed;
            }

            var nested = FindControl(child, predicate);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
