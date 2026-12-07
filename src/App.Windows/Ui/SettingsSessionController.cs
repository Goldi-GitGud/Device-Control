using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui;

public sealed class SettingsSessionController : IDisposable
{
    private sealed class PageSlot
    {
        public PageSlot(SettingsPageRegistration registration, ISettingsPage? page)
        {
            Registration = registration;
            Page = page;
        }

        public SettingsPageRegistration Registration { get; }

        public ISettingsPage? Page { get; set; }
    }

    private readonly ISettingsHostServices services;
    private readonly IReadOnlyList<PageSlot> slots;
    private readonly IReadOnlyList<SettingsPageRegistration> pageRegistrations;

    private ISettingsPage? activePage;
    private ConfigDocument baselineConfig = new();
    private bool hasLoadedBaseline;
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

        var ordered = validated
            .OrderBy(page => page.SortOrder)
            .ThenBy(page => page.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(page => page.PageId, StringComparer.OrdinalIgnoreCase)
            .Select(page => new PageSlot(
                new SettingsPageRegistration(page.PageId, page.Title, page.SortOrder, () => page),
                page))
            .ToArray();

        this.services = services;
        slots = Array.AsReadOnly(ordered);
        pageRegistrations = Array.AsReadOnly(ordered.Select(slot => slot.Registration).ToArray());

        foreach (var slot in slots)
        {
            slot.Page!.DirtyChanged += OnPageDirtyChanged;
        }
    }

    public SettingsSessionController(ISettingsHostServices services, IReadOnlyList<SettingsPageRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(registrations);

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validated = new List<SettingsPageRegistration>(registrations.Count);

        foreach (var registration in registrations)
        {
            if (registration is null)
            {
                throw new ArgumentException("Pages collection cannot contain null entries.", nameof(registrations));
            }

            if (string.IsNullOrWhiteSpace(registration.PageId))
            {
                throw new ArgumentException("Every settings page must specify a non-empty PageId.", nameof(registrations));
            }

            if (!seenIds.Add(registration.PageId))
            {
                throw new ArgumentException(
                    $"Duplicate settings page id '{registration.PageId}'.",
                    nameof(registrations));
            }

            validated.Add(registration);
        }

        var ordered = validated
            .OrderBy(reg => reg.SortOrder)
            .ThenBy(reg => reg.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(reg => reg.PageId, StringComparer.OrdinalIgnoreCase)
            .Select(reg => new PageSlot(reg, page: null))
            .ToArray();

        this.services = services;
        slots = Array.AsReadOnly(ordered);
        pageRegistrations = Array.AsReadOnly(ordered.Select(slot => slot.Registration).ToArray());
    }

    public IReadOnlyList<SettingsPageRegistration> PageRegistrations => pageRegistrations;

    public IReadOnlyList<ISettingsPage> MaterializedPages =>
        Array.AsReadOnly(
            slots
                .Where(slot => slot.Page is not null)
                .Select(slot => slot.Page!)
                .ToArray());

    public IReadOnlyList<ISettingsPage> Pages
    {
        get
        {
            ThrowIfDisposed();

            var result = new ISettingsPage[slots.Count];
            for (var i = 0; i < slots.Count; i++)
            {
                result[i] = GetOrCreatePage(slots[i]);
            }

            return Array.AsReadOnly(result);
        }
    }

    public ISettingsPage? ActivePage => activePage;

    public ConfigDocument BaselineConfig => baselineConfig;

    public bool HasUnsavedChanges => slots.Any(slot => slot.Page is { IsDirty: true });

    public IReadOnlyList<ConfigError> LastErrors => lastErrors;

    public IReadOnlyList<string> LastWarnings => lastWarnings;

    public string? LastStatusMessage => lastStatusMessage;

    public event EventHandler? DirtyChanged;

    public event EventHandler? ActivePageChanged;

    public event EventHandler? StateChanged;

    public event Action<ISettingsPage>? PageMaterialized;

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

        hasLoadedBaseline = true;
        LoadPagesFromBaseline();

        if (activePage is null && slots.Count > 0)
        {
            SelectPage(slots[0].Registration.PageId);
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

        PageSlot? targetSlot = null;
        foreach (var slot in slots)
        {
            if (string.Equals(slot.Registration.PageId, pageId, StringComparison.OrdinalIgnoreCase))
            {
                targetSlot = slot;
                break;
            }
        }

        if (targetSlot is null)
        {
            return false;
        }

        if (activePage is not null && ReferenceEquals(activePage, targetSlot.Page))
        {
            return true;
        }

        var target = GetOrCreatePage(targetSlot);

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
        foreach (var slot in slots)
        {
            if (slot.Page is null)
            {
                continue;
            }

            var errors = slot.Page.ValidatePage();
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
        foreach (var slot in slots)
        {
            if (slot.Page is not null)
            {
                draft = slot.Page.ApplyToConfig(draft);
            }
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
        hasLoadedBaseline = true;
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

        foreach (var slot in slots)
        {
            if (slot.Page is not null)
            {
                slot.Page.DirtyChanged -= OnPageDirtyChanged;
            }
        }
    }

    private ISettingsPage GetOrCreatePage(PageSlot slot)
    {
        if (slot.Page is { } existing)
        {
            return existing;
        }

        var page = slot.Registration.Factory();
        if (page is null)
        {
            throw new InvalidOperationException(
                $"Page factory for '{slot.Registration.PageId}' returned null.");
        }

        if (!string.Equals(page.PageId, slot.Registration.PageId, StringComparison.OrdinalIgnoreCase))
        {
            page.Dispose();
            throw new InvalidOperationException(
                $"Page factory for '{slot.Registration.PageId}' returned page id '{page.PageId}'.");
        }

        slot.Page = page;
        page.DirtyChanged += OnPageDirtyChanged;

        if (hasLoadedBaseline)
        {
            suppressDirtyNotifications = true;
            try
            {
                page.LoadFromConfig(baselineConfig);
            }
            finally
            {
                suppressDirtyNotifications = false;
            }
        }

        PageMaterialized?.Invoke(page);
        return page;
    }

    private void LoadPagesFromBaseline()
    {
        suppressDirtyNotifications = true;
        try
        {
            foreach (var slot in slots)
            {
                slot.Page?.LoadFromConfig(baselineConfig);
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
