using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui;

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

    public IReadOnlyList<ISettingsPage> Pages => pages;

    public ISettingsPage? ActivePage => activePage;

    public ConfigDocument BaselineConfig => baselineConfig;

    public bool HasUnsavedChanges => pages.Any(page => page.IsDirty);

    public IReadOnlyList<ConfigError> LastErrors => lastErrors;

    public IReadOnlyList<string> LastWarnings => lastWarnings;

    public string? LastStatusMessage => lastStatusMessage;

    public event EventHandler? DirtyChanged;

    public event EventHandler? ActivePageChanged;

    public event EventHandler? StateChanged;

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
