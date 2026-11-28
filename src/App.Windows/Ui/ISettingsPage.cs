using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui;

/// <summary>
/// Contract implemented by each section page hosted inside <see cref="SettingsForm"/>.
/// </summary>
public interface ISettingsPage : IDisposable
{
    /// <summary>Stable, unique identifier for this page (case-insensitive).</summary>
    string PageId { get; }

    /// <summary>Display title shown in the settings navigation list.</summary>
    string Title { get; }

    /// <summary>Primary sort key used when ordering pages in the navigation list.</summary>
    int SortOrder { get; }

    /// <summary>Root WinForms control rendered when this page is active.</summary>
    Control View { get; }

    /// <summary>True when the page holds unapplied user edits.</summary>
    bool IsDirty { get; }

    /// <summary>Raised whenever <see cref="IsDirty"/> changes.</summary>
    event EventHandler? DirtyChanged;

    /// <summary>Populates controls from <paramref name="document"/> and resets dirty state.</summary>
    void LoadFromConfig(ConfigDocument document);

    /// <summary>Validates page-local input before building a configuration draft.</summary>
    IReadOnlyList<ConfigError> ValidatePage();

    /// <summary>Applies this page's edits onto <paramref name="document"/> and returns the updated draft.</summary>
    ConfigDocument ApplyToConfig(ConfigDocument document);

    /// <summary>Called after this page becomes the active page in the shell.</summary>
    void OnNavigatedTo();

    /// <summary>Called before this page stops being the active page in the shell.</summary>
    void OnNavigatedFrom();
}

/// <summary>
/// Base <see cref="UserControl"/> implementation of <see cref="ISettingsPage"/> with uniform
/// DPI scaling, docking, padding, and clean dirty-state management.
/// </summary>
public abstract class SettingsPageBase : UserControl, ISettingsPage
{
    private readonly int uiThreadId = Environment.CurrentManagedThreadId;
    private bool isDirty;
    private int loadDepth;

    /// <summary>Initializes uniform WinForms defaults for settings pages.</summary>
    protected SettingsPageBase()
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        Dock = DockStyle.Fill;
        Padding = new Padding(12);
    }

    /// <summary>True when executing on the thread that created this page.</summary>
    protected bool IsUiThread => Environment.CurrentManagedThreadId == uiThreadId;

    /// <inheritdoc />
    public Control View => this;

    /// <inheritdoc />
    public abstract string PageId { get; }

    /// <inheritdoc />
    public abstract string Title { get; }

    /// <inheritdoc />
    public virtual int SortOrder => 0;

    /// <inheritdoc />
    public bool IsDirty => isDirty;

    /// <summary>True while <see cref="ExecuteLoad"/> is populating controls from configuration.</summary>
    protected bool IsLoading => loadDepth > 0;

    /// <inheritdoc />
    public event EventHandler? DirtyChanged;

    /// <inheritdoc />
    public abstract void LoadFromConfig(ConfigDocument document);

    /// <inheritdoc />
    public virtual IReadOnlyList<ConfigError> ValidatePage() => Array.Empty<ConfigError>();

    /// <inheritdoc />
    public virtual ConfigDocument ApplyToConfig(ConfigDocument document) => document;

    /// <inheritdoc />
    public virtual void OnNavigatedTo()
    {
    }

    /// <inheritdoc />
    public virtual void OnNavigatedFrom()
    {
    }

    /// <summary>
    /// Runs <paramref name="loadAction"/> while suppressing dirty notifications from control
    /// change events, then cleanly clears <see cref="IsDirty"/>.
    /// </summary>
    protected void ExecuteLoad(Action loadAction)
    {
        ArgumentNullException.ThrowIfNull(loadAction);

        loadDepth++;
        try
        {
            loadAction();
        }
        finally
        {
            loadDepth--;
        }

        SetDirty(false);
    }

    /// <summary>
    /// Updates <see cref="IsDirty"/> and raises <see cref="DirtyChanged"/> when the value changes.
    /// Dirtying calls (<paramref name="value"/> == true) are suppressed while <see cref="IsLoading"/> is true.
    /// </summary>
    protected void SetDirty(bool value)
    {
        if (loadDepth > 0 && value)
        {
            return;
        }

        if (isDirty == value)
        {
            return;
        }

        isDirty = value;
        OnDirtyChanged(EventArgs.Empty);
    }

    /// <summary>Raises <see cref="DirtyChanged"/>.</summary>
    protected virtual void OnDirtyChanged(EventArgs e) => DirtyChanged?.Invoke(this, e);

    /// <summary>
    /// Dispatches <paramref name="uiAction"/> to the UI thread without blocking, silently no-oping
    /// if the control is disposed, disposing, or detached without a handle on a background thread.
    /// </summary>
    protected void PostToUi(Action uiAction, Func<bool>? isDisposed = null)
    {
        ArgumentNullException.ThrowIfNull(uiAction);

        if (!TryBeginUiDispatch(isDisposed, out var requiresBeginInvoke))
        {
            return;
        }

        if (!requiresBeginInvoke)
        {
            uiAction();
            return;
        }

        try
        {
            BeginInvoke(() => InvokeIfAlive(uiAction, isDisposed));
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// Marshals <paramref name="uiAction"/> asynchronously onto the UI thread and resolves cleanly
    /// if the control is disposed or lacks a handle on a background thread.
    /// </summary>
    protected Task InvokeOnUiAsync(Action uiAction, Func<bool>? isDisposed = null)
    {
        ArgumentNullException.ThrowIfNull(uiAction);

        if (!TryBeginUiDispatch(isDisposed, out var requiresBeginInvoke))
        {
            return Task.CompletedTask;
        }

        if (!requiresBeginInvoke)
        {
            uiAction();
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            BeginInvoke(() =>
            {
                try
                {
                    InvokeIfAlive(uiAction, isDisposed);
                }
                finally
                {
                    tcs.TrySetResult();
                }
            });
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            tcs.TrySetResult();
        }

        return tcs.Task;
    }

    /// <summary>Formats a v1 hardware family enum value for user-facing display labels.</summary>
    protected static string FormatFamilyDisplayName(ConfigDeviceKind family) =>
        family switch
        {
            ConfigDeviceKind.Microphone => "Microphone",
            ConfigDeviceKind.Camera => "Camera",
            ConfigDeviceKind.Bluetooth => "Bluetooth",
            ConfigDeviceKind.Wifi => "WiFi",
            ConfigDeviceKind.Ethernet => "Ethernet",
            _ => family.ToString(),
        };

    private bool IsPageDisposed(Func<bool>? isDisposed)
        => IsDisposed || Disposing || (isDisposed?.Invoke() ?? false);

    private bool TryBeginUiDispatch(Func<bool>? isDisposed, out bool requiresBeginInvoke)
    {
        requiresBeginInvoke = false;
        if (IsPageDisposed(isDisposed))
        {
            return false;
        }

        if (InvokeRequired)
        {
            if (!IsHandleCreated)
            {
                return false;
            }

            requiresBeginInvoke = true;
            return true;
        }

        return IsHandleCreated || IsUiThread;
    }

    private void InvokeIfAlive(Action uiAction, Func<bool>? isDisposed)
    {
        if (!IsPageDisposed(isDisposed))
        {
            uiAction();
        }
    }
}
