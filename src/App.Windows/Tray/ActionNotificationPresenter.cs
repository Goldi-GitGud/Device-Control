using DeviceControl.App.Windows.Actions.Panic;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Status;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;

namespace DeviceControl.App.Windows.Tray;

public sealed class ActionNotificationPresenter : IActionObserver
{
    private readonly INotificationSink sink;

    public ActionNotificationPresenter(INotificationSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        this.sink = sink;
    }

    public static bool ShouldNotify(ActionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Failure != ActionFailureKind.SuppressedByRepeatGuard;
    }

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

    public static string TitleFor(string actionId) => "Device Control - " + actionId;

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
                ActionStatus.Ok => "Lockdown: Restored",
                ActionStatus.Partial => "Lockdown: Partial restore",
                _ => "Lockdown: Restore failed",
            };
        }

        if (ConfigActionCatalog.IsScreenAction(completed.ActionId)
            && !string.IsNullOrWhiteSpace(completed.Result.Detail))
        {
            return "Device Control - Privacy Curtain warning";
        }

        return TitleFor(completed.ActionId);
    }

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
