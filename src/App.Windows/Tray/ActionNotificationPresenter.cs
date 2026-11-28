using DeviceControl.App.Windows.Actions.Panic;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Status;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;

namespace DeviceControl.App.Windows.Tray;

/// <summary>
/// Turns dispatcher completions into tray notifications.
/// <para>
/// Repeat-guard suppressions and member actions fanned out by <c>panic.all</c> are ignored:
/// repeat-guard suppressions change no state, and panic members are summarized together in one
/// composite <c>panic.all</c> balloon. Every other outcome is reported, including failures,
/// because a failed action must never look like a success.
/// </para>
/// </summary>
public sealed class ActionNotificationPresenter : IActionObserver
{
    private readonly INotificationSink sink;

    /// <summary>Creates a presenter that writes to <paramref name="sink"/>.</summary>
    public ActionNotificationPresenter(INotificationSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        this.sink = sink;
    }

    /// <summary>True when a result should produce a user-visible notification.</summary>
    public static bool ShouldNotify(ActionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Failure != ActionFailureKind.SuppressedByRepeatGuard;
    }

    /// <summary>True when a completion should produce a user-visible notification.</summary>
    public static bool ShouldNotify(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        if (!ShouldNotify(completed.Result))
        {
            return false;
        }

        // Prevent a 5-balloon storm during panic.all; the composite panic.all balloon reports all members.
        if (string.Equals(completed.Trigger, AppHost.PanicTrigger, StringComparison.Ordinal)
            && !string.Equals(completed.ActionId, ConfigActionCatalog.PanicAll, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    /// <summary>Builds the notification title for an action id.</summary>
    public static string TitleFor(string actionId) => "Device Control - " + actionId;

    /// <summary>Builds the notification title for a completion.</summary>
    public static string TitleFor(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        if (string.Equals(completed.ActionId, ConfigActionCatalog.PanicAll, StringComparison.Ordinal))
        {
            return PanicNotificationFormatter.FormatTitle(completed.Result);
        }

        if (string.Equals(completed.ActionId, ConfigActionCatalog.PanicRestore, StringComparison.Ordinal))
        {
            return completed.Result.Status switch
            {
                ActionStatus.Ok => "Unpanic: Restored",
                ActionStatus.Partial => "Unpanic: Partial restore",
                _ => "Unpanic: Restore failed",
            };
        }

        return TitleFor(completed.ActionId);
    }

    /// <summary>Builds the notification body for a completion.</summary>
    public static string BuildMessage(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        if (string.Equals(completed.ActionId, ConfigActionCatalog.PanicAll, StringComparison.Ordinal))
        {
            return PanicNotificationFormatter.FormatBody(completed.Result);
        }

        if (string.Equals(completed.ActionId, ConfigActionCatalog.PanicRestore, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(completed.Result.Message))
        {
            return completed.Result.Message;
        }

        return ActionStatusFormatter.FormatNotification(completed);
    }

    /// <inheritdoc />
    public void OnCompleted(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        if (!ShouldNotify(completed))
        {
            return;
        }

        try
        {
            sink.Show(TitleFor(completed), BuildMessage(completed));
        }
        catch (Exception)
        {
            // Observers must never break dispatch.
        }
    }
}
