using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui;

/// <summary>
/// WinForms-free session controller managing page ordering, navigation lifecycle,
/// dirty state tracking, validation, save/reload, and discard semantics.
/// </summary>
public sealed class SettingsSessionController : IDisposable
{
    private readonly ISettingsHostServices services;
    private readonly IReadOnlyList<ISettingsPage> pages;

    private ISettingsPage? activePage;
    private ConfigDocument baselineConfig = new();
    private IReadOnlyList<ConfigError> lastErrors = Array.Empty<ConfigError>();
    private IReadOnlyList<string> lastWarnings = Array.Empty<string>();
    private string? lastStatusMessage;
    private bool suppressDirtyNotifications;
    private int disposed;

    /// <summary>
    /// Initializes the controller, validating and sorting <paramref name="pages"/>.
    /// </summary>
    public SettingsSessionController(ISettingsHostServices services, IReadOnlyList<ISettingsPage> pages)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(pages);

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validated = new List<ISettingsPage>(pages.Count);

        foreach (var page in pages)
        {
            if (page is null)
            {
                throw new ArgumentException("Pages collection cannot contain null entries.", nameof(pages));
            }

            if (string.IsNullOrWhiteSpace(page.PageId))
            {
                throw new ArgumentException("Every settings page must specify a non-empty PageId.", nameof(pages));
            }

            if (!seenIds.Add(page.PageId))
            {
                throw new ArgumentException(
                    $"Duplicate settings page id '{page.PageId}'.",
                    nameof(pages));
            }

            validated.Add(page);
        }

        this.services = services;
        this.pages = Array.AsReadOnly(
            validated
                .OrderBy(page => page.SortOrder)
                .ThenBy(page => page.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(page => page.PageId, StringComparer.OrdinalIgnoreCase)
                .ToArray());

        foreach (var page in this.pages)
        {
            page.DirtyChanged += OnPageDirtyChanged;
        }
    }

    /// <summary>Ordered settings pages managed by this session.</summary>
    public IReadOnlyList<ISettingsPage> Pages => pages;

    /// <summary>Currently selected page, or null if none is selected.</summary>
    public ISettingsPage? ActivePage => activePage;

    /// <summary>Last successfully loaded or saved configuration document.</summary>
    public ConfigDocument BaselineConfig => baselineConfig;

    /// <summary>True when any page holds unapplied edits.</summary>
    public bool HasUnsavedChanges => pages.Any(page => page.IsDirty);

    /// <summary>Validation, save, load, or reload errors from the last operation.</summary>
    public IReadOnlyList<ConfigError> LastErrors => lastErrors;

    /// <summary>Warnings returned by the last successful reload.</summary>
    public IReadOnlyList<string> LastWarnings => lastWarnings;

    /// <summary>Human-readable summary of the last operation, if any.</summary>
    public string? LastStatusMessage => lastStatusMessage;

    /// <summary>Raised when dirty state changes across the session.</summary>
    public event EventHandler? DirtyChanged;

    /// <summary>Raised when <see cref="ActivePage"/> changes.</summary>
    public event EventHandler? ActivePageChanged;

    /// <summary>Raised when session errors, warnings, status, or dirty state update.</summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Loads configuration from <see cref="ISettingsHostServices.LoadConfig"/> and populates all pages.
    /// When loading fails, falls back to a default <see cref="ConfigDocument"/> so the user can recover.
    /// </summary>
    public void Load()
    {
        ThrowIfDisposed();

        var wasDirty = HasUnsavedChanges;
        var load = services.LoadConfig();

        if (load.IsSuccess)
        {
            baselineConfig = load.Config!;
            lastErrors = Array.Empty<ConfigError>();
            lastWarnings = Array.Empty<string>();
            lastStatusMessage = null;
        }
        else
        {
            baselineConfig = new ConfigDocument();
            lastErrors = load.Errors;
            lastWarnings = Array.Empty<string>();
            lastStatusMessage = FormatFailureSummary("Failed to load configuration.", load.Errors);
        }

        LoadPagesFromBaseline();

        if (activePage is null && pages.Count > 0)
        {
            SelectPage(pages[0].PageId);
        }

        if (wasDirty != HasUnsavedChanges)
        {
            DirtyChanged?.Invoke(this, EventArgs.Empty);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Navigates to the page identified by <paramref name="pageId"/>.
    /// </summary>
    public bool SelectPage(string pageId)
    {
        ThrowIfDisposed();

        if (string.IsNullOrWhiteSpace(pageId))
        {
            return false;
        }

        ISettingsPage? target = null;
        foreach (var page in pages)
        {
            if (string.Equals(page.PageId, pageId, StringComparison.OrdinalIgnoreCase))
            {
                target = page;
                break;
            }
        }

        if (target is null)
        {
            return false;
        }

        if (ReferenceEquals(activePage, target))
        {
            return true;
        }

        activePage?.OnNavigatedFrom();
        activePage = target;
        activePage.OnNavigatedTo();
        ActivePageChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Validates all pages, validates the folded draft against Core schema rules, saves to disk,
    /// and reloads the running host. Preserves user edits on any failure.
    /// </summary>
    public SettingsSaveOutcome Apply()
    {
        ThrowIfDisposed();

        var pageErrors = new List<ConfigError>();
        foreach (var page in pages)
        {
            var errors = page.ValidatePage();
            if (errors is { Count: > 0 })
            {
                pageErrors.AddRange(errors);
            }
        }

        if (pageErrors.Count > 0)
        {
            lastErrors = pageErrors.ToArray();
            lastWarnings = Array.Empty<string>();
            lastStatusMessage = FormatFailureSummary("Please fix validation errors before saving.", lastErrors);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return SettingsSaveOutcome.ValidationFailed(lastErrors, lastStatusMessage);
        }

        var draft = baselineConfig;
        foreach (var page in pages)
        {
            draft = page.ApplyToConfig(draft);
        }

        var validation = services.ValidateConfig(draft);
        if (!validation.IsSuccess)
        {
            lastErrors = validation.Errors;
            lastWarnings = Array.Empty<string>();
            lastStatusMessage = FormatFailureSummary("Configuration validation failed.", lastErrors);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return SettingsSaveOutcome.ValidationFailed(lastErrors, lastStatusMessage);
        }

        var outcome = services.SaveAndReload(draft);
        if (!outcome.IsSuccess)
        {
            lastErrors = outcome.ValidationErrors;
            lastWarnings = outcome.Warnings;
            lastStatusMessage = outcome.ErrorMessage
                ?? FormatFailureSummary("Failed to save configuration.", outcome.ValidationErrors);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return outcome;
        }

        var wasDirty = HasUnsavedChanges;
        baselineConfig = outcome.ReloadResult?.Config ?? validation.Config!;
        LoadPagesFromBaseline();
        lastErrors = Array.Empty<ConfigError>();
        lastWarnings = outcome.Warnings;
        lastStatusMessage = outcome.Warnings.Count > 0
            ? $"Settings saved with {outcome.Warnings.Count} warning(s)."
            : "Settings saved and reloaded.";

        if (wasDirty != HasUnsavedChanges)
        {
            DirtyChanged?.Invoke(this, EventArgs.Empty);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return outcome;
    }

    /// <summary>
    /// Reverts all pages back to <see cref="BaselineConfig"/> and clears validation errors.
    /// </summary>
    public void DiscardChanges()
    {
        ThrowIfDisposed();

        var wasDirty = HasUnsavedChanges;
        LoadPagesFromBaseline();
        lastErrors = Array.Empty<ConfigError>();
        lastWarnings = Array.Empty<string>();
        lastStatusMessage = "Unsaved changes discarded.";

        if (wasDirty != HasUnsavedChanges)
        {
            DirtyChanged?.Invoke(this, EventArgs.Empty);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        foreach (var page in pages)
        {
            page.DirtyChanged -= OnPageDirtyChanged;
        }
    }

    private void LoadPagesFromBaseline()
    {
        suppressDirtyNotifications = true;
        try
        {
            foreach (var page in pages)
            {
                page.LoadFromConfig(baselineConfig);
            }
        }
        finally
        {
            suppressDirtyNotifications = false;
        }
    }

    private void OnPageDirtyChanged(object? sender, EventArgs e)
    {
        if (suppressDirtyNotifications || Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        DirtyChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string FormatFailureSummary(string prefix, IReadOnlyList<ConfigError> errors)
    {
        if (errors.Count == 0)
        {
            return prefix;
        }

        return prefix + " " + string.Join("; ", errors.Select(error => error.ToString()));
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
    }
}
