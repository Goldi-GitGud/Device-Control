using System.ComponentModel;
using System.Text;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Panic;

public sealed partial class PanicPage : SettingsPageBase
{
    private static readonly CategoryDefinition[] CategoryDefinitions =
    {
        new(
            ConfigPanicCategory.Mic,
            "&Microphone",
            "Microphone",
            "Mutes all active audio capture endpoints in the user session (mic.off)."),
        new(
            ConfigPanicCategory.Camera,
            "&Camera",
            "Camera",
            "Disables camera and USB video imaging devices via the LocalSystem service (camera.off)."),
        new(
            ConfigPanicCategory.Bluetooth,
            "&Bluetooth",
            "Bluetooth",
            "Turns off Bluetooth radios in the user session (bluetooth.off)."),
        new(
            ConfigPanicCategory.Wifi,
            "&WiFi",
            "WiFi",
            "Disables physical WiFi adapters via the LocalSystem service (wifi.off; cuts wireless network connectivity)."),
        new(
            ConfigPanicCategory.Ethernet,
            "&Ethernet",
            "Ethernet",
            "Disables physical Ethernet adapters via the LocalSystem service (ethernet.off; cuts wired network connectivity)."),
    };

    private static readonly ProfileTargetDefinition[] ProfileTargetDefinitions =
    {
        new(ConfigProfileTarget.Mic, "Microphone (mic.off)"),
        new(ConfigProfileTarget.Camera, "Camera (camera.off)"),
        new(ConfigProfileTarget.Bluetooth, "Bluetooth (bluetooth.off)"),
        new(ConfigProfileTarget.Wifi, "WiFi (wifi.off)"),
        new(ConfigProfileTarget.Ethernet, "Ethernet (ethernet.off)"),
        new(ConfigProfileTarget.Screen, "Privacy Curtain (screen.off)"),
    };

    private readonly ISettingsHostServices services;
    private readonly Dictionary<ConfigPanicCategory, CheckBox> categoryCheckBoxes = new();
    private readonly HashSet<ConfigPanicCategory> loadedCategories = new();
    private readonly List<ConfigProfile> loadedProfiles = new();
    private readonly List<ConfigProfile> profiles = new();
    private readonly HashSet<string> existingActionIds = new(StringComparer.Ordinal);
    private readonly Font headingFont;

    private readonly StackPanel rootLayout;
    private readonly Panel connectivityWarningBanner;
    private readonly Panel emptySelectionBanner;
    private readonly Button resetDefaultsButton;

    private ListView profilesListView = null!;
    private TextBox profileNameTextBox = null!;
    private TextBox profileIdTextBox = null!;
    private CheckedListBox profileTargetsCheckedList = null!;
    private Button addProfileButton = null!;
    private Button updateProfileButton = null!;
    private Button removeProfileButton = null!;
    private Button addMeetingPresetButton = null!;
    private Button runProfileButton = null!;
    private Label profileValidationLabel = null!;

    private CancellationTokenSource? profileRunCts;
    private bool suppressCategoryChangeEvents;
    private bool suppressProfileInputEvents;
    private bool profileIdEditedManually;
    private bool isRunningProfile;

    public PanicPage(ISettingsHostServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.services = services;
        headingFont = new Font(Font, FontStyle.Bold);
        UiFactory.EnableDoubleBuffering(this);

        SuspendLayout();

        rootLayout = new StackPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Spacing = 10,
            Margin = new Padding(0),
            Padding = new Padding(0, 0, 4, 0),
        };
        rootLayout.SuspendLayout();

        var titleLabel = UiFactory.Label(
            "Lockdown Membership",
            font: headingFont,
            margin: new Padding(0, 0, 0, 2),
            accessibleName: "Lockdown section heading");
        rootLayout.Controls.Add(titleLabel);

        var introLabel = UiFactory.Label(
            "Select the device families turned off when Lockdown runs. Recorded devices are restored by End Lockdown / Restore All, when the app exits cleanly, or automatically by the LocalSystem service after a crash or reboot.",
            margin: new Padding(0),
            accessibleName: "Lockdown section description");
        rootLayout.Controls.Add(introLabel);

        connectivityWarningBanner = CreateBannerPanel(
            name: "connectivityWarningBanner",
            accessibleName: "Connectivity warning banner",
            text: "Warning: Including WiFi or Ethernet will cut active network connectivity when Lockdown runs. Use End Lockdown / Restore All or exit the app cleanly so the LocalSystem service restores your network adapters.",
            labelAccessibleName: "Connectivity warning message");
        rootLayout.Controls.Add(connectivityWarningBanner);

        emptySelectionBanner = CreateBannerPanel(
            name: "emptySelectionBanner",
            accessibleName: "Empty lockdown selection note",
            text: "Note: No device families are selected. This configuration is valid, and Lockdown will have no enabled categories to turn off.",
            labelAccessibleName: "Empty lockdown selection message");
        rootLayout.Controls.Add(emptySelectionBanner);

        rootLayout.Controls.Add(BuildCategoriesGroup());

        resetDefaultsButton = UiFactory.Button(
            "&Reset to Defaults",
            "Reset to Defaults",
            OnResetDefaultsClicked,
            minSize: new Size(136, 28),
            margin: new Padding(0),
            tabIndex: CategoryDefinitions.Length,
            name: "resetDefaultsButton");
        rootLayout.Controls.Add(resetDefaultsButton);

        rootLayout.Controls.Add(BuildProfilesGroup());
        rootLayout.Controls.Add(BuildAutoProfilesGroup());

        Controls.Add(rootLayout);

        ApplyDefaultsWithoutDirty();
        RefreshAutoProfileChoices();
        UpdateProfileButtonStates();
        UpdateProfileValidationLabel(null);
        UpdateAutoProfileButtons();
        UpdateAutoProfileStatusLabel(null);
        UiFactory.ResumeLayoutRecursive(this, performLayout: false);
    }

    public override string PageId => "panic";

    public override string Title => "Lockdown";

    public override int SortOrder => 30;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<ConfigPanicCategory> SelectedCategories => GetSelectedCategories();

    public override void LoadFromConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var includes = document.Settings?.Panic?.Includes ?? ConfigPanic.DefaultIncludes;
        ExecuteLoad(() =>
        {
            loadedCategories.Clear();
            foreach (var category in includes)
            {
                if (categoryCheckBoxes.ContainsKey(category))
                {
                    loadedCategories.Add(category);
                }
            }

            SetCheckedCategories(loadedCategories);
            UpdateInlineBanners();

            existingActionIds.Clear();
            foreach (var action in document.Actions)
            {
                if (!string.IsNullOrWhiteSpace(action.Id))
                {
                    existingActionIds.Add(action.Id);
                }
            }

            loadedProfiles.Clear();
            profiles.Clear();
            foreach (var profile in document.GetProfiles())
            {
                var copy = profile with
                {
                    Includes = Array.AsReadOnly((profile.Includes ?? Array.Empty<ConfigProfileTarget>()).ToArray()),
                };
                loadedProfiles.Add(copy);
                profiles.Add(copy);
            }

            RefreshProfilesListView(profiles.Count > 0 ? 0 : -1);
            if (profiles.Count == 0)
            {
                ClearProfileDraftInputs();
            }

            UpdateProfileButtonStates();
            UpdateProfileValidationLabel(null);
            LoadAutoProfilesFromConfig(document);
        });
    }

    public override IReadOnlyList<ConfigError> ValidatePage()
    {
        var errors = new List<ConfigError>();
        var seenIds = new Dictionary<string, int>(StringComparer.Ordinal);

        for (var i = 0; i < profiles.Count; i++)
        {
            var profile = profiles[i];
            var basePath = $"$.profiles[{i}]";
            var idPath = $"{basePath}.id";
            if (ConfigValidationRules.ValidateActionId(profile.Id, idPath, errors))
            {
                if (!ConfigActionCatalog.IsProfileActionId(profile.Id))
                {
                    errors.Add(new ConfigError(
                        idPath,
                        $"profile id '{profile.Id}' must start with '{ConfigActionCatalog.ProfileActionPrefix}'"));
                }
                else if (ConfigActionCatalog.IsBuiltIn(profile.Id))
                {
                    errors.Add(new ConfigError(idPath, $"'{profile.Id}' is reserved for a built-in action"));
                }
                else if (seenIds.TryGetValue(profile.Id, out var first))
                {
                    errors.Add(new ConfigError(
                        idPath,
                        $"duplicate profile id '{profile.Id}' (first declared at $.profiles[{first}].id)"));
                }
                else if (existingActionIds.Contains(profile.Id))
                {
                    errors.Add(new ConfigError(
                        idPath,
                        $"profile id '{profile.Id}' conflicts with an existing action id"));
                }
                else
                {
                    seenIds.Add(profile.Id, i);
                }
            }

            var namePath = $"{basePath}.name";
            if (string.IsNullOrWhiteSpace(profile.Name))
            {
                errors.Add(new ConfigError(namePath, "must not be empty"));
            }
            else if (profile.Name.Length > ConfigActionCatalog.MaxProfileNameLength)
            {
                errors.Add(new ConfigError(
                    namePath,
                    $"must be at most {ConfigActionCatalog.MaxProfileNameLength} characters"));
            }
            else if (profile.Name.Any(char.IsControl))
            {
                errors.Add(new ConfigError(namePath, "must not contain control characters"));
            }

            if (profile.Includes.Count == 0)
            {
                errors.Add(new ConfigError($"{basePath}.includes", "must include at least one target"));
            }
        }

        ValidateAutoProfileRules(errors);
        return errors;
    }

    public override ConfigDocument ApplyToConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var settings = document.Settings ?? new ConfigSettings();
        var panic = settings.Panic ?? new ConfigPanic();

        return document with
        {
            Settings = settings with
            {
                Panic = panic with
                {
                    Includes = Array.AsReadOnly(GetSelectedCategories()),
                },
            },
            Profiles = profiles.Count == 0
                ? null
                : Array.AsReadOnly(profiles.Select(static p => p with
                {
                    Includes = Array.AsReadOnly(p.Includes.ToArray()),
                }).ToArray()),
            AutoProfiles = autoProfileRules.Count == 0
                ? null
                : Array.AsReadOnly(autoProfileRules.Select(static r => r with { }).ToArray()),
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            profileRunCts?.Cancel();
            profileRunCts?.Dispose();
            profileRunCts = null;

            resetDefaultsButton.Click -= OnResetDefaultsClicked;

            foreach (var checkBox in categoryCheckBoxes.Values)
            {
                checkBox.CheckedChanged -= OnCategoryCheckedChanged;
            }

            profilesListView.SelectedIndexChanged -= OnProfileSelectionChanged;
            profileNameTextBox.TextChanged -= OnProfileNameChanged;
            profileIdTextBox.TextChanged -= OnProfileIdChanged;
            profileTargetsCheckedList.ItemCheck -= OnProfileTargetItemCheck;
            addProfileButton.Click -= OnAddProfileClicked;
            updateProfileButton.Click -= OnUpdateProfileClicked;
            removeProfileButton.Click -= OnRemoveProfileClicked;
            addMeetingPresetButton.Click -= OnAddMeetingPresetClicked;
            runProfileButton.Click -= OnRunProfileClicked;
            DisposeAutoProfileHandlers();

            headingFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private void ApplyDefaultsWithoutDirty()
    {
        ExecuteLoad(() =>
        {
            loadedCategories.Clear();
            foreach (var category in ConfigPanic.DefaultIncludes)
            {
                if (categoryCheckBoxes.ContainsKey(category))
                {
                    loadedCategories.Add(category);
                }
            }

            SetCheckedCategories(loadedCategories);
            UpdateInlineBanners();
        });
    }

    private void SetCheckedCategories(IEnumerable<ConfigPanicCategory> categories)
    {
        var target = new HashSet<ConfigPanicCategory>(categories);
        foreach (var (category, checkBox) in categoryCheckBoxes)
        {
            checkBox.Checked = target.Contains(category);
        }
    }

    private ConfigPanicCategory[] GetSelectedCategories()
    {
        var selected = new List<ConfigPanicCategory>(CategoryDefinitions.Length);
        foreach (var definition in CategoryDefinitions)
        {
            if (categoryCheckBoxes.TryGetValue(definition.Category, out var checkBox) && checkBox.Checked)
            {
                selected.Add(definition.Category);
            }
        }

        return selected.ToArray();
    }

    private void OnCategoryCheckedChanged(object? sender, EventArgs e)
    {
        if (IsLoading || suppressCategoryChangeEvents)
        {
            return;
        }

        UpdateInlineBanners();
        UpdateDirtyState();
    }

    private void OnResetDefaultsClicked(object? sender, EventArgs e)
    {
        suppressCategoryChangeEvents = true;
        try
        {
            SetCheckedCategories(ConfigPanic.DefaultIncludes);
        }
        finally
        {
            suppressCategoryChangeEvents = false;
        }

        UpdateInlineBanners();
        UpdateDirtyState();
    }

    private void UpdateInlineBanners()
    {
        var wifiChecked = categoryCheckBoxes[ConfigPanicCategory.Wifi].Checked;
        var ethernetChecked = categoryCheckBoxes[ConfigPanicCategory.Ethernet].Checked;
        var showConnectivity = wifiChecked || ethernetChecked;

        var anyChecked = false;
        foreach (var checkBox in categoryCheckBoxes.Values)
        {
            if (checkBox.Checked)
            {
                anyChecked = true;
                break;
            }
        }

        var showEmpty = !anyChecked;
        var changed = connectivityWarningBanner.Visible != showConnectivity || emptySelectionBanner.Visible != showEmpty;
        connectivityWarningBanner.Visible = showConnectivity;
        emptySelectionBanner.Visible = showEmpty;
        if (changed && IsHandleCreated)
        {
            rootLayout.PerformLayout();
        }
    }

    private void UpdateDirtyState()
    {
        var dirty = ProfilesDifferFromLoaded() || AutoProfilesDifferFromLoaded();
        if (!dirty)
        {
            foreach (var (category, checkBox) in categoryCheckBoxes)
            {
                if (checkBox.Checked != loadedCategories.Contains(category))
                {
                    dirty = true;
                    break;
                }
            }
        }

        SetDirty(dirty);
    }

    private bool ProfilesDifferFromLoaded()
    {
        if (profiles.Count != loadedProfiles.Count)
        {
            return true;
        }

        for (var i = 0; i < profiles.Count; i++)
        {
            var a = profiles[i];
            var b = loadedProfiles[i];
            if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal)
                || !string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                || !a.Includes.SequenceEqual(b.Includes))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record CategoryDefinition(
        ConfigPanicCategory Category,
        string Text,
        string AccessibleName,
        string Description);

    private sealed record ProfileTargetDefinition(
        ConfigProfileTarget Target,
        string Label);
}
