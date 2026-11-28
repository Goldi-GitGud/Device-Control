using System.Drawing;
using System.Windows.Forms;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Ui;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui;

public sealed class SettingsFormTests
{
    [Fact]
    public void SettingsPageBase_SetsUniformDefaultsAndSuppressesDirtyDuringExecuteLoad()
    {
        StaTestRunner.Run(() =>
        {
            using var page = new SampleSettingsPage();

            Assert.Equal(AutoScaleMode.Dpi, page.AutoScaleMode);
            Assert.Equal(DockStyle.Fill, page.Dock);
            Assert.Equal(new Padding(12), page.Padding);
            Assert.Same(page, page.View);
            Assert.False(page.IsDirty);

            var dirtyEvents = 0;
            page.DirtyChanged += (_, _) => dirtyEvents++;

            page.LoadFromConfig(new ConfigDocument
            {
                Settings = new ConfigSettings { Autostart = true },
            });

            Assert.True(page.AutostartChecked);
            Assert.False(page.IsDirty);
            Assert.Equal(0, dirtyEvents);

            page.AutostartChecked = false;
            Assert.True(page.IsDirty);
            Assert.Equal(1, dirtyEvents);

            page.LoadFromConfig(new ConfigDocument
            {
                Settings = new ConfigSettings { Autostart = true },
            });
            Assert.False(page.IsDirty);
            Assert.Equal(2, dirtyEvents);
        });
    }

    [Fact]
    public void ShellInitialization_RendersOrderedNavListAcceptCancelAndCollapsedBanner()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var pageB = new StubSettingsPage("logs", "Logs", sortOrder: 2);
            using var pageA = new SampleSettingsPage("general", "General", sortOrder: 1);

            using var form = new SettingsForm(
                services,
                new ISettingsPage[] { pageB, pageA },
                confirmDiscard: (_, _) => true,
                ownsPages: false);

            form.Show();

            Assert.Equal("Device Control — Settings", form.Text);
            Assert.Equal(AutoScaleMode.Dpi, form.AutoScaleMode);
            Assert.Equal(new Size(760, 520), form.MinimumSize);
            Assert.Equal(new Size(920, 620), form.ClientSize);

            var navList = FindControl<ListBox>(form, c => c.AccessibleName == "Settings sections");
            Assert.NotNull(navList);
            Assert.False(navList!.IntegralHeight);
            Assert.Equal(2, navList.Items.Count);
            Assert.Equal("General", navList.Items[0]!.ToString());
            Assert.Equal("Logs", navList.Items[1]!.ToString());
            Assert.Equal(0, navList.SelectedIndex);

            var applyButton = FindButton(form, "Apply");
            var saveButton = FindButton(form, "Save");
            var cancelButton = FindButton(form, "Cancel");
            Assert.False(applyButton.Enabled);
            Assert.Same(saveButton, form.AcceptButton);
            Assert.Same(cancelButton, form.CancelButton);

            var banner = FindControl<Panel>(form, c => c.AccessibleName == "Settings status banner");
            Assert.NotNull(banner);
            Assert.False(banner!.Visible);

            var hostPanel = FindControl<Panel>(form, c => c.AccessibleName == "Settings page host");
            Assert.NotNull(hostPanel);
            Assert.Single(hostPanel!.Controls);
            Assert.Same(pageA.View, hostPanel.Controls[0]);
        });
    }

    [Fact]
    public void NavigationAndDirtyState_UpdateActiveViewTitleAndApplyButton()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var pageA = new SampleSettingsPage("general", "General", sortOrder: 1);
            using var pageB = new StubSettingsPage("logs", "Logs", sortOrder: 2);

            using var form = new SettingsForm(
                services,
                new ISettingsPage[] { pageA, pageB },
                confirmDiscard: (_, _) => true,
                ownsPages: false);

            var hostPanel = FindControl<Panel>(form, c => c.AccessibleName == "Settings page host")!;
            var applyButton = FindButton(form, "Apply");

            Assert.True(form.SelectPage("logs"));
            Assert.Same(pageB, form.Controller.ActivePage);
            Assert.Single(hostPanel.Controls);
            Assert.Same(pageB.View, hostPanel.Controls[0]);
            Assert.False(pageA.IsDisposed);

            pageA.AutostartChecked = true;

            Assert.True(form.Controller.HasUnsavedChanges);
            Assert.Equal("Device Control — Settings *", form.Text);
            Assert.True(applyButton.Enabled);

            form.ReloadFromHost();

            Assert.False(form.Controller.HasUnsavedChanges);
            Assert.Equal("Device Control — Settings", form.Text);
            Assert.False(applyButton.Enabled);
        });
    }

    [Fact]
    public void TryApply_ShowsBannerOnValidationErrorAndWarningsOnSuccess()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices
            {
                SaveAndReloadHandler = draft => SettingsSaveOutcome.Succeeded(
                    new ConfigReloadResult(true, draft, Array.Empty<ConfigError>())
                    {
                        HotkeysRunning = true,
                        Warnings = new[] { "Ctrl+Alt+B is already registered by another app." },
                    }),
            };
            using var page = new StubSettingsPage("shortcuts", "Shortcuts")
            {
                ValidationErrorsToReturn = new[] { new ConfigError("$.triggers[0].hotkey", "invalid combo") },
            };

            using var form = new SettingsForm(
                services,
                new ISettingsPage[] { page },
                confirmDiscard: (_, _) => true,
                ownsPages: false);

            form.Show();

            var banner = FindControl<Panel>(form, c => c.AccessibleName == "Settings status banner")!;
            var bannerLabel = FindControl<Label>(form, c => c.AccessibleName == "Settings banner message")!;

            page.SetDirty(true);
            var failed = form.TryApply();

            Assert.False(failed.IsSuccess);
            Assert.True(banner.Visible);
            Assert.Contains("invalid combo", bannerLabel.Text, StringComparison.Ordinal);
            Assert.True(form.Controller.HasUnsavedChanges);

            page.ValidationErrorsToReturn = Array.Empty<ConfigError>();
            var succeeded = form.TryApply();

            Assert.True(succeeded.IsSuccess);
            Assert.True(banner.Visible);
            Assert.Contains("Ctrl+Alt+B", bannerLabel.Text, StringComparison.Ordinal);
            Assert.False(form.Controller.HasUnsavedChanges);
        });
    }

    [Fact]
    public void TryCancelAndClose_PromptsWhenDirtyAndRespectsDeclineVsConfirm()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new SampleSettingsPage();
            var allowDiscard = false;
            var promptCount = 0;

            using var form = new SettingsForm(
                services,
                new ISettingsPage[] { page },
                confirmDiscard: (_, _) =>
                {
                    promptCount++;
                    return allowDiscard;
                },
                ownsPages: false);

            form.Show();
            page.AutostartChecked = true;

            Assert.False(form.TryCancelAndClose());
            Assert.Equal(1, promptCount);
            Assert.True(form.Visible);
            Assert.True(form.Controller.HasUnsavedChanges);

            allowDiscard = true;
            Assert.True(form.TryCancelAndClose());
            Assert.Equal(2, promptCount);
            Assert.False(form.Visible);
            Assert.False(page.IsDirty);
        });
    }

    [Fact]
    public void TrySaveAndClose_AppliesSavesAndClosesForm()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new SampleSettingsPage();
            var promptCount = 0;

            using var form = new SettingsForm(
                services,
                new ISettingsPage[] { page },
                confirmDiscard: (_, _) =>
                {
                    promptCount++;
                    return true;
                },
                ownsPages: false);

            form.Show();
            page.AutostartChecked = true;

            Assert.True(form.TrySaveAndClose());
            Assert.Equal(0, promptCount);
            Assert.Equal(1, services.SaveAndReloadCount);
            Assert.False(form.Visible);
        });
    }

    [Fact]
    public void Dispose_RespectsOwnsPagesFlag()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            var ownedPage = new StubSettingsPage("owned", "Owned");
            var externalPage = new StubSettingsPage("external", "External");

            var formOwning = new SettingsForm(
                services,
                new ISettingsPage[] { ownedPage },
                confirmDiscard: (_, _) => true,
                ownsPages: true);
            formOwning.Dispose();

            Assert.True(ownedPage.IsDisposed);
            Assert.Equal(0, ownedPage.DirtySubscriberCount);

            var formNotOwning = new SettingsForm(
                services,
                new ISettingsPage[] { externalPage },
                confirmDiscard: (_, _) => true,
                ownsPages: false);
            formNotOwning.Dispose();

            Assert.False(externalPage.IsDisposed);
            Assert.Equal(0, externalPage.DirtySubscriberCount);
            externalPage.Dispose();
        });
    }

    [Fact]
    public void UserClosingAndNavigationListSelection_BehaveCorrectly()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var pageA = new SampleSettingsPage("general", "General", sortOrder: 1);
            using var pageB = new StubSettingsPage("logs", "Logs", sortOrder: 2);
            var allowClose = false;
            var prompts = 0;

            using var form = new SettingsForm(
                services,
                new ISettingsPage[] { pageA, pageB },
                confirmDiscard: (_, _) =>
                {
                    prompts++;
                    return allowClose;
                },
                ownsPages: false);

            form.Show();
            var navList = FindControl<ListBox>(form, c => c.AccessibleName == "Settings sections")!;
            navList.SelectedIndex = 1;
            Assert.Same(pageB, form.Controller.ActivePage);

            pageA.AutostartChecked = true;
            form.Close();

            Assert.Equal(1, prompts);
            Assert.True(form.Visible);
            Assert.True(form.Controller.HasUnsavedChanges);

            allowClose = true;
            form.Close();

            Assert.Equal(2, prompts);
            Assert.False(form.Visible);
            Assert.False(pageA.IsDirty);
        });
    }

    private static Button FindButton(Control root, string accessibleName)
    {
        var button = FindControl<Button>(root, c => c.AccessibleName == accessibleName);
        Assert.NotNull(button);
        return button!;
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
