using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui;

public interface ISettingsPage : IDisposable
{
    string PageId { get; }

    string Title { get; }

    int SortOrder { get; }

    Control View { get; }

    bool IsDirty { get; }

    event EventHandler? DirtyChanged;

    void LoadFromConfig(ConfigDocument document);

    IReadOnlyList<ConfigError> ValidatePage();

    ConfigDocument ApplyToConfig(ConfigDocument document);

    void OnNavigatedTo();

    void OnNavigatedFrom();
}

public sealed class SettingsPageRegistration
{
    public SettingsPageRegistration(
        string pageId,
        string title,
        int sortOrder,
        Func<ISettingsPage> factory)
    {
        if (string.IsNullOrWhiteSpace(pageId))
        {
            throw new ArgumentException("Every settings page must specify a non-empty PageId.", nameof(pageId));
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("Every settings page must specify a non-empty Title.", nameof(title));
        }

        ArgumentNullException.ThrowIfNull(factory);

        PageId = pageId;
        Title = title;
        SortOrder = sortOrder;
        Factory = factory;
    }

    public string PageId { get; }

    public string Title { get; }

    public int SortOrder { get; }

    internal Func<ISettingsPage> Factory { get; }
}

public abstract class SettingsPageBase : UserControl, ISettingsPage
{
    private readonly int uiThreadId = Environment.CurrentManagedThreadId;
    private bool isDirty;
    private int loadDepth;

    protected SettingsPageBase()
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        Dock = DockStyle.Fill;
        Padding = new Padding(12);
    }

    protected bool IsUiThread => Environment.CurrentManagedThreadId == uiThreadId;

    public Control View => this;

    public abstract string PageId { get; }

    public abstract string Title { get; }

    public virtual int SortOrder => 0;

    public bool IsDirty => isDirty;

    protected bool IsLoading => loadDepth > 0;

    public event EventHandler? DirtyChanged;

    public abstract void LoadFromConfig(ConfigDocument document);

    public virtual IReadOnlyList<ConfigError> ValidatePage() => Array.Empty<ConfigError>();

    public virtual ConfigDocument ApplyToConfig(ConfigDocument document) => document;

    public virtual void OnNavigatedTo()
    {
    }

    public virtual void OnNavigatedFrom()
    {
    }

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

    protected virtual void OnDirtyChanged(EventArgs e) => DirtyChanged?.Invoke(this, e);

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
