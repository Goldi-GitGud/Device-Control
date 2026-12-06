using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DeviceControl.App.Windows.Ui.Status;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Config;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.Theme;

public sealed class UiThemeApplierTests
{
    private const uint GrGdiObjects = 0;

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(nint hProcess, uint uiFlags);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [Fact]
    public void Apply_DarkLightAndSystemRestore_MapsSemanticColorsAndPreservesButtonTags()
    {
        StaTestRunner.Run(() =>
        {
            using var form = new Form();
            var _ = form.Handle; // Create native handle without showing modal dialog.

            var banner = new Panel
            {
                BackColor = SystemColors.Info,
                ForeColor = SystemColors.InfoText,
            };
            var bannerLabel = new Label
            {
                BackColor = SystemColors.Info,
                ForeColor = SystemColors.InfoText,
                Text = "Warning",
            };
            banner.Controls.Add(bannerLabel);

            var card = new Panel
            {
                BackColor = SystemColors.ControlLight,
                ForeColor = SystemColors.ControlText,
            };
            var mutedLabel = new Label
            {
                ForeColor = SystemColors.GrayText,
                Text = "Muted",
            };
            var activeBadge = new Label
            {
                BackColor = SystemColors.Highlight,
                ForeColor = SystemColors.HighlightText,
                Text = "Off",
            };
            var actionButton = new Button
            {
                Text = "Mute Mic",
                Tag = ConfigActionCatalog.DeviceActionId(Core.Models.ConfigDeviceKind.Microphone, Core.Models.ConfigActionVerb.Off),
            };
            var textBox = new TextBox { Text = "hello" };
            var comboBox = new ComboBox();
            var checkBox = new CheckBox { Text = "Enabled" };
            var listBox = new ListBox();
            var listView = new ListView();
            var grid = new DataGridView();
            var groupBox = new GroupBox { Text = "Group" };
            var statusStrip = new StatusStrip();
            statusStrip.Items.Add(new ToolStripStatusLabel("Ready"));

            card.Controls.AddRange(new Control[]
            {
                mutedLabel,
                activeBadge,
                actionButton,
                textBox,
                comboBox,
                checkBox,
                listBox,
                listView,
                grid,
                groupBox,
            });
            form.Controls.Add(banner);
            form.Controls.Add(card);
            form.Controls.Add(statusStrip);

            var baselineFormBack = form.BackColor;
            var baselineBannerBack = banner.BackColor;
            var baselineCardBack = card.BackColor;
            var baselineMutedFore = mutedLabel.ForeColor;
            var baselineBadgeBack = activeBadge.BackColor;
            var baselineBadgeFore = activeBadge.ForeColor;
            var baselineButtonFlat = actionButton.FlatStyle;

            // Apply Dark
            UiThemeApplier.Apply(form, UiTheme.Dark);

            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Background).ToArgb(), form.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.WarningBackground).ToArgb(), banner.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.WarningText).ToArgb(), bannerLabel.ForeColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Card).ToArgb(), card.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.MutedText).ToArgb(), mutedLabel.ForeColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Accent).ToArgb(), activeBadge.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.AccentText).ToArgb(), activeBadge.ForeColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.InputBackground).ToArgb(), textBox.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.InputBackground).ToArgb(), comboBox.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.InputBackground).ToArgb(), listBox.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.InputBackground).ToArgb(), listView.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Surface).ToArgb(), grid.BackgroundColor.ToArgb());
            Assert.Equal(FlatStyle.Flat, actionButton.FlatStyle);
            Assert.Equal("mic.off", actionButton.Tag);

            // Apply Light
            UiThemeApplier.Apply(form, UiTheme.Light);
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Light.Background).ToArgb(), form.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Light.Accent).ToArgb(), activeBadge.BackColor.ToArgb());
            Assert.Equal("mic.off", actionButton.Tag);

            // Restore System
            UiThemeApplier.Apply(form, UiTheme.SystemDefault);
            Assert.Equal(baselineFormBack.ToArgb(), form.BackColor.ToArgb());
            Assert.Equal(baselineBannerBack.ToArgb(), banner.BackColor.ToArgb());
            Assert.Equal(baselineCardBack.ToArgb(), card.BackColor.ToArgb());
            Assert.Equal(baselineMutedFore.ToArgb(), mutedLabel.ForeColor.ToArgb());
            Assert.Equal(baselineBadgeBack.ToArgb(), activeBadge.BackColor.ToArgb());
            Assert.Equal(baselineBadgeFore.ToArgb(), activeBadge.ForeColor.ToArgb());
            Assert.Equal(baselineButtonFlat, actionButton.FlatStyle);
            Assert.Equal("mic.off", actionButton.Tag);
        });
    }

    [Fact]
    public void Apply_OnStatusDashboardPage_PreservesDomainButtonTagsAndThemesRows()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new StatusDashboardPage(services);

            var panicButton = FindControlByName<Button>(page, "panicAllButton");
            var micOffButton = FindControlByName<Button>(page, "offButton_Microphone");
            Assert.NotNull(panicButton);
            Assert.NotNull(micOffButton);
            Assert.Equal(ConfigActionCatalog.PanicAll, panicButton!.Tag);
            Assert.Equal("mic.off", micOffButton!.Tag);

            UiThemeApplier.Apply(page, UiTheme.Dark);

            Assert.Equal(ConfigActionCatalog.PanicAll, panicButton.Tag);
            Assert.Equal("mic.off", micOffButton.Tag);
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Background).ToArgb(), page.BackColor.ToArgb());

            UiThemeApplier.Apply(page, UiTheme.SystemDefault);
            Assert.Equal(ConfigActionCatalog.PanicAll, panicButton.Tag);
            Assert.Equal("mic.off", micOffButton.Tag);
        });
    }

    [Fact]
    public void Apply_CustomFont_PreservesBoldStyleAndHeadingSizeBoostAndRestoresOriginalFont()
    {
        StaTestRunner.Run(() =>
        {
            using var form = new Form();
            var baselineBaseSize = form.Font.Size;
            var baselineFamily = form.Font.FontFamily.Name;

            using var headingFont = new Font(form.Font.FontFamily, baselineBaseSize + 2f, FontStyle.Bold);
            var headingLabel = new Label
            {
                Text = "Heading",
                Font = headingFont,
            };
            var bodyLabel = new Label
            {
                Text = "Body",
            };
            form.Controls.Add(headingLabel);
            form.Controls.Add(bodyLabel);

            var fontTheme = UiTheme.Dark with
            {
                FontFamily = "Consolas",
                FontSize = 12f,
            };

            UiThemeApplier.Apply(form, fontTheme);

            Assert.Equal("Consolas", form.Font.FontFamily.Name);
            Assert.Equal(12f, form.Font.Size, 1);
            Assert.Equal("Consolas", bodyLabel.Font.FontFamily.Name);
            Assert.Equal(12f, bodyLabel.Font.Size, 1);
            Assert.True(headingLabel.Font.Bold);
            Assert.Equal("Consolas", headingLabel.Font.FontFamily.Name);
            Assert.Equal(14f, headingLabel.Font.Size, 1);

            UiThemeApplier.Apply(form, UiTheme.SystemDefault);

            Assert.Equal(baselineFamily, form.Font.FontFamily.Name);
            Assert.Equal(baselineBaseSize, form.Font.Size, 1);
            Assert.Equal(baselineFamily, headingLabel.Font.FontFamily.Name);
            Assert.Equal(baselineBaseSize + 2f, headingLabel.Font.Size, 1);
            Assert.True(headingLabel.Font.Bold);
        });
    }

    [Fact]
    public void Apply_RepeatedAppliesAndDisposal_DoesNotLeakGdiHandles()
    {
        StaTestRunner.Run(() =>
        {
            var processHandle = GetCurrentProcess();

            // Warm up once before capturing baseline handle count.
            using (var warmup = new Form())
            {
                var _ = warmup.Handle;
                using var warmupBold = new Font(warmup.Font, FontStyle.Bold);
                warmup.Controls.Add(new Label { Font = warmupBold, Text = "Warmup" });
                UiThemeApplier.Apply(warmup, UiTheme.Dark with { FontSize = 11f });
            }

            var beforeGdi = GetGuiResources(processHandle, GrGdiObjects);

            using (var form = new Form())
            {
                var _ = form.Handle;
                using var titleFont = new Font(form.Font.FontFamily, form.Font.Size + 1.5f, FontStyle.Bold);
                var title = new Label { Text = "Title", Font = titleFont };
                var button = new Button { Text = "Save" };
                form.Controls.Add(title);
                form.Controls.Add(button);

                for (var i = 0; i < 60; i++)
                {
                    var theme = (i % 3) switch
                    {
                        0 => UiTheme.Dark with { FontFamily = "Consolas", FontSize = 11f + (i % 4) },
                        1 => UiTheme.Light with { FontSize = 10f + (i % 3) },
                        _ => UiTheme.SystemDefault,
                    };
                    UiThemeApplier.Apply(form, theme);
                }

                // Leave custom font active until form.Dispose() to also exercise Disposed cleanup.
                UiThemeApplier.Apply(form, UiTheme.Dark with { FontFamily = "Consolas", FontSize = 12f });
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            var afterGdi = GetGuiResources(processHandle, GrGdiObjects);

            // Allow a small WinForms handle tolerance while guaranteeing 60 iterations did not leak fonts.
            Assert.True(
                afterGdi <= beforeGdi + 8,
                $"Expected GDI handle count to stay bounded (before={beforeGdi}, after={afterGdi}).");
        });
    }

    [Fact]
    public void UpdateSemanticColors_AndUpdateSemanticForeColor_PreservesDarkPaletteAndRestoresUpdatedSystemColors()
    {
        StaTestRunner.Run(() =>
        {
            using var form = new Form();
            var _ = form.Handle;

            var badge = new Label
            {
                BackColor = SystemColors.Highlight,
                ForeColor = SystemColors.HighlightText,
                Text = "Off",
            };
            var statusLabel = new Label
            {
                ForeColor = SystemColors.ControlText,
                Text = "Active",
            };
            form.Controls.Add(badge);
            form.Controls.Add(statusLabel);

            UiThemeApplier.Apply(form, UiTheme.Dark);
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Accent).ToArgb(), badge.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.AccentText).ToArgb(), badge.ForeColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Text).ToArgb(), statusLabel.ForeColor.ToArgb());

            // Update semantic colors while Dark theme is active.
            UiThemeApplier.UpdateSemanticColors(badge, SystemColors.ControlLight, SystemColors.ControlText);
            UiThemeApplier.UpdateSemanticForeColor(statusLabel, SystemColors.GrayText);

            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Card).ToArgb(), badge.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Text).ToArgb(), badge.ForeColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.MutedText).ToArgb(), statusLabel.ForeColor.ToArgb());

            // Switching back to System restores the updated SystemColors cleanly.
            UiThemeApplier.Apply(form, UiTheme.SystemDefault);
            Assert.Equal(SystemColors.ControlLight.ToArgb(), badge.BackColor.ToArgb());
            Assert.Equal(SystemColors.ControlText.ToArgb(), badge.ForeColor.ToArgb());
            Assert.Equal(SystemColors.GrayText.ToArgb(), statusLabel.ForeColor.ToArgb());
        });
    }

    [Fact]
    public void UpdateSemanticColors_WhenUnthemed_AppliesSystemColorsDirectly()
    {
        StaTestRunner.Run(() =>
        {
            using var standalone = new Label
            {
                BackColor = SystemColors.Control,
                ForeColor = SystemColors.ControlText,
            };

            UiThemeApplier.UpdateSemanticColors(standalone, SystemColors.Info, SystemColors.InfoText);
            Assert.Equal(SystemColors.Info.ToArgb(), standalone.BackColor.ToArgb());
            Assert.Equal(SystemColors.InfoText.ToArgb(), standalone.ForeColor.ToArgb());

            UiThemeApplier.UpdateSemanticForeColor(standalone, SystemColors.GrayText);
            Assert.Equal(SystemColors.Info.ToArgb(), standalone.BackColor.ToArgb());
            Assert.Equal(SystemColors.GrayText.ToArgb(), standalone.ForeColor.ToArgb());
        });
    }

    [Fact]
    public void RefreshDynamicSubtree_ThemesNewControlsWithDarkFontAndDisposesOwnedFontsWithRoot()
    {
        StaTestRunner.Run(() =>
        {
            Font? trackedOwnedFont = null;
            using var initialHeadingFont = new Font("Segoe UI", 11f, FontStyle.Bold);

            using (var form = new Form())
            {
                var _ = form.Handle;
                var container = new Panel();
                form.Controls.Add(container);

                var customDark = UiTheme.Dark with
                {
                    FontFamily = "Consolas",
                    FontSize = 12f,
                };
                UiThemeApplier.Apply(form, customDark);

                var dynamicPanel = new Panel
                {
                    BackColor = SystemColors.ControlLight,
                    ForeColor = SystemColors.ControlText,
                };
                var dynamicBody = new Label
                {
                    Text = "Dynamic Body",
                };
                var dynamicHeading = new Label
                {
                    Text = "Dynamic Heading",
                    Font = initialHeadingFont,
                };
                dynamicPanel.Controls.Add(dynamicBody);
                dynamicPanel.Controls.Add(dynamicHeading);
                container.Controls.Add(dynamicPanel);

                UiThemeApplier.RefreshDynamicSubtree(container);

                Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Card).ToArgb(), dynamicPanel.BackColor.ToArgb());
                Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Card).ToArgb(), dynamicBody.BackColor.ToArgb());
                Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Text).ToArgb(), dynamicBody.ForeColor.ToArgb());
                Assert.Equal("Consolas", dynamicBody.Font.FontFamily.Name);
                Assert.Equal(12f, dynamicBody.Font.Size, 1);

                Assert.Equal("Consolas", dynamicHeading.Font.FontFamily.Name);
                Assert.True(dynamicHeading.Font.Bold);
                Assert.NotSame(initialHeadingFont, dynamicHeading.Font);
                trackedOwnedFont = dynamicHeading.Font;
            }

            // Disposing the root Form must dispose owned fonts created during RefreshDynamicSubtree.
            Assert.NotNull(trackedOwnedFont);
            Assert.Throws<ArgumentException>(() => _ = trackedOwnedFont!.Height);
        });
    }

    [Fact]
    public void RefreshDynamicSubtree_WhenPageWasThemedUnparentedThenParentedAndRootUpdated_UsesLatestRootTheme()
    {
        StaTestRunner.Run(() =>
        {
            using var form = new Form();
            using var page = new UserControl();

            UiThemeApplier.Apply(form, UiTheme.Dark);
            UiThemeApplier.Apply(page, UiTheme.Dark);

            form.Controls.Add(page);
            UiThemeApplier.Apply(form, UiTheme.Light);

            var dynamicLabel = new Label
            {
                ForeColor = SystemColors.GrayText,
                Text = "Dynamic",
            };
            page.Controls.Add(dynamicLabel);

            UiThemeApplier.RefreshDynamicSubtree(page);

            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Light.Background).ToArgb(), dynamicLabel.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Light.MutedText).ToArgb(), dynamicLabel.ForeColor.ToArgb());

            UiThemeApplier.UpdateSemanticColors(dynamicLabel, SystemColors.Highlight, SystemColors.HighlightText);
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Light.Accent).ToArgb(), dynamicLabel.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Light.AccentText).ToArgb(), dynamicLabel.ForeColor.ToArgb());

            UiThemeApplier.Apply(form, UiTheme.SystemDefault);
            Assert.Equal(SystemColors.Highlight.ToArgb(), dynamicLabel.BackColor.ToArgb());
            Assert.Equal(SystemColors.HighlightText.ToArgb(), dynamicLabel.ForeColor.ToArgb());
        });
    }

    [Fact]
    public void Apply_RepeatedSameCustomFontAndChildReparenting_NeverLeavesDisposedFontOnControls()
    {
        StaTestRunner.Run(() =>
        {
            var customFontTheme = UiTheme.Dark with
            {
                FontFamily = "Arial Rounded MT Bold",
                FontSize = 9.75f,
            };

            using var form = new Form();
            using var page = new UserControl();
            var label = new Label { Text = "Shortcut hint" };
            var button = new Button { Text = "Apply" };
            page.Controls.Add(label);
            page.Controls.Add(button);

            // Apply once unparented (page owns font), apply again (value equality must not dispose active font),
            // then reparent into form and apply on form (page's inherited font must reset cleanly first).
            UiThemeApplier.Apply(page, customFontTheme);
            UiThemeApplier.Apply(page, customFontTheme);

            Assert.True(page.Font.Height > 0);
            Assert.True(label.Font.Height > 0);

            form.Controls.Add(page);
            UiThemeApplier.Apply(form, customFontTheme);
            UiThemeApplier.RefreshDynamicSubtree(page);
            UiThemeApplier.Apply(form, customFontTheme);

            using var bmp = new Bitmap(32, 32);
            using var g = Graphics.FromImage(bmp);
            Assert.True(form.Font.Height > 0);
            Assert.True(page.Font.Height > 0);
            Assert.True(label.Font.Height > 0);
            Assert.True(button.Font.Height > 0);
            Assert.True(g.MeasureString(label.Text, label.Font).Width > 0);
            Assert.True(g.MeasureString(button.Text, button.Font).Width > 0);
        });
    }

    [Fact]
    public void Apply_DarkMode_EnablesOwnerDrawOnTablesAndDropDownsAndRestoresOnSystem()
    {
        StaTestRunner.Run(() =>
        {
            using var form = new Form();
            var listView = new ListView
            {
                View = View.Details,
                GridLines = true,
            };
            listView.Columns.Add("Hotkey", 120);
            listView.Columns.Add("Action", 120);
            listView.Items.Add(new ListViewItem(new[] { "Ctrl+Alt+M", "Lockdown All" }));

            var comboBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FormattingEnabled = true,
            };
            comboBox.Format += (_, e) =>
            {
                if (string.Equals(e.ListItem as string, "panic.all", StringComparison.Ordinal))
                {
                    e.Value = "Lockdown All";
                }
            };
            comboBox.Items.Add("panic.all");
            comboBox.SelectedIndex = 0;

            var grid = new DataGridView();
            grid.Columns.Add("Col", "Column");

            form.Controls.Add(listView);
            form.Controls.Add(comboBox);
            form.Controls.Add(grid);
            _ = form.Handle;
            _ = listView.Handle;
            _ = comboBox.Handle;
            _ = grid.Handle;

            UiThemeApplier.Apply(form, UiTheme.Dark);

            Assert.True(listView.OwnerDraw);
            Assert.Equal(DrawMode.OwnerDrawFixed, comboBox.DrawMode);
            Assert.True(comboBox.ItemHeight >= comboBox.Font.Height + 4);
            Assert.Equal("Lockdown All", comboBox.GetItemText(comboBox.Items[0]));
            Assert.Equal(
                ColorTranslator.FromHtml(UiTheme.Dark.Card).ToArgb(),
                grid.ColumnHeadersDefaultCellStyle.SelectionBackColor.ToArgb());
            Assert.Equal(DataGridViewHeaderBorderStyle.Single, grid.ColumnHeadersBorderStyle);

            UiThemeApplier.Apply(form, UiTheme.SystemDefault);

            Assert.False(listView.OwnerDraw);
            Assert.Equal(DrawMode.Normal, comboBox.DrawMode);
        });
    }

    [Fact]
    public void WarningAndErrorSemanticMarkerColors_MapToThemePaletteAndRestoreUnderSystem()
    {
        StaTestRunner.Run(() =>
        {
            using var form = new Form();
            var label = new Label { Text = "Status" };
            form.Controls.Add(label);

            UiThemeApplier.Apply(form, UiTheme.Dark);

            UiThemeApplier.UpdateSemanticForeColor(label, UiThemeApplier.WarningSemanticColor);
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.WarningText).ToArgb(), label.ForeColor.ToArgb());

            UiThemeApplier.UpdateSemanticForeColor(label, UiThemeApplier.ErrorSemanticColor);
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.ErrorText).ToArgb(), label.ForeColor.ToArgb());

            UiThemeApplier.Apply(form, UiTheme.Light);
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Light.ErrorText).ToArgb(), label.ForeColor.ToArgb());

            UiThemeApplier.UpdateSemanticForeColor(label, UiThemeApplier.WarningSemanticColor);
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Light.WarningText).ToArgb(), label.ForeColor.ToArgb());

            UiThemeApplier.Apply(form, UiTheme.SystemDefault);
            Assert.Equal(UiThemeApplier.WarningSemanticColor.ToArgb(), label.ForeColor.ToArgb());

            UiThemeApplier.UpdateSemanticForeColor(label, UiThemeApplier.ErrorSemanticColor);
            Assert.Equal(UiThemeApplier.ErrorSemanticColor.ToArgb(), label.ForeColor.ToArgb());
        });
    }

    private static T? FindControlByName<T>(Control root, string name)
        where T : Control
    {
        foreach (Control child in root.Controls)
        {
            if (child is T typed && string.Equals(child.Name, name, StringComparison.Ordinal))
            {
                return typed;
            }

            var nested = FindControlByName<T>(child, name);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
