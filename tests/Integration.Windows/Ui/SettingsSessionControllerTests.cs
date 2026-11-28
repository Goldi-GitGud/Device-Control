using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Ui;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui;

public sealed class SettingsSessionControllerTests
{
    [Fact]
    public void Constructor_OrdersPagesBySortOrderThenTitleThenPageIdOrdinalIgnoreCase()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var p1 = new StubSettingsPage("z-id", "Alpha", sortOrder: 2);
            using var p2 = new StubSettingsPage("b-id", "beta", sortOrder: 1);
            using var p3 = new StubSettingsPage("a-id", "Beta", sortOrder: 1);
            using var p4 = new StubSettingsPage("first", "Alpha", sortOrder: 1);

            using var controller = new SettingsSessionController(services, new ISettingsPage[] { p1, p2, p3, p4 });

            Assert.Equal(
                new[] { "first", "a-id", "b-id", "z-id" },
                controller.Pages.Select(p => p.PageId).ToArray());
        });
    }

    [Fact]
    public void Constructor_RejectsBlankNullAndDuplicatePageIds()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();

            Assert.Throws<ArgumentException>(() =>
                new SettingsSessionController(services, new ISettingsPage[] { null! }));

            using var blank = new StubSettingsPage("  ", "Blank");
            Assert.Throws<ArgumentException>(() =>
                new SettingsSessionController(services, new ISettingsPage[] { blank }));

            using var a = new StubSettingsPage("Shortcuts", "Shortcuts");
            using var b = new StubSettingsPage("shortcuts", "Duplicate");
            Assert.Throws<ArgumentException>(() =>
                new SettingsSessionController(services, new ISettingsPage[] { a, b }));
        });
    }

    [Fact]
    public void Load_AndSelectPage_ManagesNavigationLifecycle()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var first = new StubSettingsPage("general", "General", 0);
            using var second = new StubSettingsPage("logs", "Logs", 1);
            using var controller = new SettingsSessionController(services, new ISettingsPage[] { second, first });

            var activeChanges = 0;
            controller.ActivePageChanged += (_, _) => activeChanges++;

            controller.Load();

            Assert.Same(first, controller.ActivePage);
            Assert.Equal(1, first.LoadCount);
            Assert.Equal(1, second.LoadCount);
            Assert.Equal(1, first.NavigatedToCount);
            Assert.Equal(0, first.NavigatedFromCount);
            Assert.Equal(1, activeChanges);

            // Selecting already-active page is a no-op returning true.
            Assert.True(controller.SelectPage("GENERAL"));
            Assert.Equal(1, first.NavigatedToCount);
            Assert.Equal(0, first.NavigatedFromCount);
            Assert.Equal(1, activeChanges);

            // Selecting another page transitions OnNavigatedFrom -> OnNavigatedTo.
            Assert.True(controller.SelectPage("logs"));
            Assert.Same(second, controller.ActivePage);
            Assert.Equal(1, first.NavigatedFromCount);
            Assert.Equal(1, second.NavigatedToCount);
            Assert.Equal(2, activeChanges);

            // Unknown or blank page id returns false without changing active page.
            Assert.False(controller.SelectPage("missing"));
            Assert.False(controller.SelectPage(" "));
            Assert.Same(second, controller.ActivePage);
        });
    }

    [Fact]
    public void Load_WhenConfigFailsToLoad_FallsBackToDefaultConfigAndRecordsErrors()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices
            {
                LoadResultToReturn = ConfigLoader.Parse("{ bad json"),
            };

            using var page = new StubSettingsPage("general", "General");
            using var controller = new SettingsSessionController(services, new ISettingsPage[] { page });

            controller.Load();

            Assert.NotEmpty(controller.LastErrors);
            Assert.False(string.IsNullOrWhiteSpace(controller.LastStatusMessage));
            Assert.Equal(ConfigDocument.CurrentSchemaVersion, controller.BaselineConfig.SchemaVersion);
            Assert.Equal(1, page.LoadCount);
            Assert.Equal(controller.BaselineConfig, page.LastLoadedDocument);
        });
    }

    [Fact]
    public void Apply_WhenPageValidationFails_BlocksSaveAndPreservesDirtyEdits()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new StubSettingsPage("shortcuts", "Shortcuts")
            {
                ValidationErrorsToReturn = new[] { new ConfigError("$.triggers[0].hotkey", "hotkey is required") },
            };
            using var controller = new SettingsSessionController(services, new ISettingsPage[] { page });

            controller.Load();
            page.SetDirty(true);

            var outcome = controller.Apply();

            Assert.False(outcome.IsSuccess);
            Assert.Single(outcome.ValidationErrors);
            Assert.Equal(0, services.ValidateCount);
            Assert.Equal(0, services.SaveAndReloadCount);
            Assert.True(controller.HasUnsavedChanges);
            Assert.Single(controller.LastErrors);
            Assert.Contains("hotkey is required", controller.LastStatusMessage, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Apply_WhenSchemaValidationFails_BlocksSaveAndPreservesDirtyEdits()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new StubSettingsPage("shortcuts", "Shortcuts")
            {
                TransformOnApply = doc => doc with
                {
                    Triggers = new[] { new ConfigTrigger { Hotkey = "NotAKey", Action = "mic.off" } },
                },
            };
            using var controller = new SettingsSessionController(services, new ISettingsPage[] { page });

            controller.Load();
            page.SetDirty(true);

            var outcome = controller.Apply();

            Assert.False(outcome.IsSuccess);
            Assert.NotEmpty(outcome.ValidationErrors);
            Assert.Equal(1, services.ValidateCount);
            Assert.Equal(0, services.SaveAndReloadCount);
            Assert.True(controller.HasUnsavedChanges);
            Assert.NotEmpty(controller.LastErrors);
        });
    }

    [Fact]
    public void Apply_WhenSuccessful_FoldsPagesSavesReloadsClearsDirtyAndSurfacesWarnings()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices
            {
                SaveAndReloadHandler = draft => SettingsSaveOutcome.Succeeded(
                    new ConfigReloadResult(true, draft, Array.Empty<ConfigError>())
                    {
                        HotkeysRunning = true,
                        Warnings = new[] { "Ctrl+Alt+M is already in use by another app." },
                    }),
            };

            using var p1 = new StubSettingsPage("p1", "Page 1", 0)
            {
                TransformOnApply = doc => doc with
                {
                    Settings = doc.Settings with { Autostart = true },
                },
            };
            using var p2 = new StubSettingsPage("p2", "Page 2", 1)
            {
                TransformOnApply = doc => doc with
                {
                    Triggers = new[] { new ConfigTrigger { Hotkey = "Ctrl+Alt+M", Action = "mic.toggle" } },
                },
            };
            using var controller = new SettingsSessionController(services, new ISettingsPage[] { p1, p2 });

            controller.Load();

            var dirtyEvents = 0;
            controller.DirtyChanged += (_, _) => dirtyEvents++;

            p1.SetDirty(true);
            Assert.True(controller.HasUnsavedChanges);
            Assert.Equal(1, dirtyEvents);

            var outcome = controller.Apply();

            Assert.True(outcome.IsSuccess);
            Assert.Equal(1, services.SaveAndReloadCount);
            Assert.NotNull(services.LastSavedDraft);
            Assert.True(services.LastSavedDraft!.Settings.Autostart);
            Assert.Single(services.LastSavedDraft.Triggers);
            Assert.False(controller.HasUnsavedChanges);
            Assert.Equal(2, dirtyEvents);
            Assert.Empty(controller.LastErrors);
            Assert.Single(controller.LastWarnings);
            Assert.Contains("warning", controller.LastStatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.True(controller.BaselineConfig.Settings.Autostart);
        });
    }

    [Fact]
    public void DiscardChanges_ReloadsBaselineClearsErrorsAndDirtyState()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new StubSettingsPage("general", "General")
            {
                ValidationErrorsToReturn = new[] { new ConfigError("$", "broken") },
            };
            using var controller = new SettingsSessionController(services, new ISettingsPage[] { page });

            controller.Load();
            page.SetDirty(true);
            controller.Apply();
            Assert.NotEmpty(controller.LastErrors);

            var dirtyEvents = 0;
            controller.DirtyChanged += (_, _) => dirtyEvents++;

            controller.DiscardChanges();

            Assert.False(controller.HasUnsavedChanges);
            Assert.Empty(controller.LastErrors);
            Assert.Equal(1, dirtyEvents);
            Assert.Equal(2, page.LoadCount);
            Assert.Contains("discarded", controller.LastStatusMessage, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Dispose_UnsubscribesPageDirtyHandlersWithoutDisposingPages()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var page = new StubSettingsPage("general", "General");
            var controller = new SettingsSessionController(services, new ISettingsPage[] { page });

            Assert.Equal(1, page.DirtySubscriberCount);

            controller.Dispose();
            controller.Dispose();

            Assert.Equal(0, page.DirtySubscriberCount);
            Assert.False(page.IsDisposed);
        });
    }
}
