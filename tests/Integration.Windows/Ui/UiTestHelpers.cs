using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Ui;
using DeviceControl.App.Windows.Ui.Devices;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.Integration.Windows.Ui;

internal static class StaTestRunner
{
    public static void Run(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        ExceptionDispatchInfo? captured = null;
        var thread = new Thread(() =>
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true,
            Name = "DeviceControl.UiTests.STA",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        captured?.Throw();
    }
}

internal sealed class TempUiDirectory : IDisposable
{
    public TempUiDirectory(string purpose)
    {
        Root = Path.Combine(
            Path.GetTempPath(),
            "devicecontrol-ui-tests-" + purpose + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathFor(string fileName) => Path.Combine(Root, fileName);

    public void Dispose()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }
}

internal sealed class StubSettingsPage : ISettingsPage
{
    private readonly Control view;
    private bool isDirty;

    public StubSettingsPage(string pageId, string title, int sortOrder = 0)
    {
        PageId = pageId;
        Title = title;
        SortOrder = sortOrder;
        view = new Panel { Name = $"panel_{pageId}" };
    }

    public string PageId { get; }

    public string Title { get; }

    public int SortOrder { get; }

    public Control View => view;

    public bool IsDirty => isDirty;

    public int LoadCount { get; private set; }

    public ConfigDocument? LastLoadedDocument { get; private set; }

    public int NavigatedToCount { get; private set; }

    public int NavigatedFromCount { get; private set; }

    public int ApplyCount { get; private set; }

    public bool IsDisposed { get; private set; }

    public IReadOnlyList<ConfigError> ValidationErrorsToReturn { get; set; } = Array.Empty<ConfigError>();

    public Func<ConfigDocument, ConfigDocument>? TransformOnApply { get; set; }

    public event EventHandler? DirtyChanged;

    public void LoadFromConfig(ConfigDocument document)
    {
        LoadCount++;
        LastLoadedDocument = document;
        SetDirty(false);
    }

    public IReadOnlyList<ConfigError> ValidatePage() => ValidationErrorsToReturn;

    public ConfigDocument ApplyToConfig(ConfigDocument document)
    {
        ApplyCount++;
        return TransformOnApply is not null ? TransformOnApply(document) : document;
    }

    public void OnNavigatedTo() => NavigatedToCount++;

    public void OnNavigatedFrom() => NavigatedFromCount++;

    public void SetDirty(bool value)
    {
        if (isDirty == value)
        {
            return;
        }

        isDirty = value;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    public int DirtySubscriberCount => DirtyChanged?.GetInvocationList().Length ?? 0;

    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        view.Dispose();
    }
}

internal sealed class SampleSettingsPage : SettingsPageBase
{
    private readonly CheckBox autostartCheckBox;

    public SampleSettingsPage(string pageId = "general", string title = "General", int sortOrder = 0)
    {
        PageId = pageId;
        Title = title;
        SortOrder = sortOrder;

        autostartCheckBox = new CheckBox
        {
            Text = "Start at logon",
            AutoSize = true,
        };
        autostartCheckBox.CheckedChanged += (_, _) => SetDirty(true);
        Controls.Add(autostartCheckBox);
    }

    public override string PageId { get; }

    public override string Title { get; }

    public override int SortOrder { get; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AutostartChecked
    {
        get => autostartCheckBox.Checked;
        set => autostartCheckBox.Checked = value;
    }

    public override void LoadFromConfig(ConfigDocument document)
    {
        ExecuteLoad(() => autostartCheckBox.Checked = document.Settings.Autostart);
    }

    public override ConfigDocument ApplyToConfig(ConfigDocument document) =>
        document with
        {
            Settings = document.Settings with
            {
                Autostart = autostartCheckBox.Checked,
            },
        };
}

internal sealed class FakeSettingsHostServices : ISettingsHostServices
{
    public string ConfigPath { get; set; } = @"C:\temp\config.json";

    public string AppLogDirectory { get; set; } = @"C:\temp\applogs";

    public string ServiceLogDirectory { get; set; } = @"C:\temp\servicelogs";

    public ActionStatusTracker StatusTracker { get; } = new();

    public bool IsPortableMode { get; set; }

    public IHotkeyConflictChecker ConflictChecker { get; set; } = new NoOpConflictChecker();

    public ConfigLoadResult LoadResultToReturn { get; set; } =
        ConfigLoader.Parse("{\"schemaVersion\":1}");

    public Func<ConfigDocument, ConfigLoadResult>? ValidateHandler { get; set; }

    public Func<ConfigDocument, SettingsSaveOutcome>? SaveAndReloadHandler { get; set; }

    public HardwareInventorySnapshot HardwareSnapshotToReturn { get; set; } = HardwareInventorySnapshot.Empty;

    public int LoadCount { get; private set; }

    public int ValidateCount { get; private set; }

    public int SaveAndReloadCount { get; private set; }

    public ConfigDocument? LastSavedDraft { get; private set; }

    public ConfigLoadResult LoadConfig()
    {
        LoadCount++;
        return LoadResultToReturn;
    }

    public ConfigLoadResult ValidateConfig(ConfigDocument draft)
    {
        ValidateCount++;
        return ValidateHandler is not null
            ? ValidateHandler(draft)
            : SettingsDocumentValidation.Validate(draft);
    }

    public SettingsSaveOutcome SaveAndReload(ConfigDocument draft)
    {
        SaveAndReloadCount++;
        LastSavedDraft = draft;

        if (SaveAndReloadHandler is not null)
        {
            return SaveAndReloadHandler(draft);
        }

        return SettingsSaveOutcome.Succeeded(
            new ConfigReloadResult(true, draft, Array.Empty<ConfigError>()) { HotkeysRunning = true });
    }

    public Task<ActionResult> RunActionAsync(string actionId, string trigger, CancellationToken cancellationToken) =>
        Task.FromResult(new ActionResult
        {
            ActionId = actionId,
            DeviceKey = actionId,
            Layer = ActionLayer.UserSession,
            Status = ActionStatus.Ok,
            Mechanism = "test",
            Duration = TimeSpan.Zero,
        });

    public ValueTask<RecoveryRestoreOutcome> RestoreAllAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(RecoveryRestoreOutcome.FromCounts(0, 0, 0, 0, null));

    public Task<HardwareInventorySnapshot> ProbeHardwareAsync(CancellationToken cancellationToken) =>
        Task.FromResult(HardwareSnapshotToReturn);

    private sealed class NoOpConflictChecker : IHotkeyConflictChecker
    {
        public HotkeyConflictReport Check(IEnumerable<HotkeyCombo> combos) => HotkeyConflictReport.Clean;
    }
}
