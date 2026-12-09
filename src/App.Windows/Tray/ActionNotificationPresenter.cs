using System.Globalization;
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

        var actionId = completed.ActionId;
        var result = completed.Result;

        if (string.Equals(actionId, ConfigActionCatalog.PanicAll, StringComparison.Ordinal))
        {
            return PanicNotificationFormatter.FormatTitle(result);
        }

        if (string.Equals(actionId, ConfigActionCatalog.PanicRestore, StringComparison.Ordinal))
        {
            return result.Status switch
            {
                ActionStatus.Ok => "Lockdown: Restored",
                ActionStatus.Partial => "Lockdown: Partial restore",
                _ => "Lockdown: Restore failed",
            };
        }

        if (string.Equals(result.Mechanism, "not-implemented", StringComparison.Ordinal))
        {
            return "Action unavailable";
        }

        if (actionId.StartsWith(ConfigActionCatalog.ProfileActionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var profileName = HumanizeSlug(actionId[ConfigActionCatalog.ProfileActionPrefix.Length..]);
            return result.Status == ActionStatus.Ok
                ? $"Profile: {profileName}"
                : $"Profile: {profileName} {FailureSuffix(result)}";
        }

        if (ConfigActionCatalog.IsScreenAction(actionId))
        {
            if (result.Status == ActionStatus.Ok)
            {
                if (!string.IsNullOrWhiteSpace(result.Detail))
                {
                    return "Privacy Curtain warning";
                }

                return IsOnState(result.VerifiedState, actionId, offMeansActive: false)
                    ? "Privacy Curtain on"
                    : "Privacy Curtain off";
            }

            return "Privacy Curtain " + FailureSuffix(result);
        }

        if (actionId.StartsWith("mic.", StringComparison.OrdinalIgnoreCase))
        {
            if (result.Status == ActionStatus.Ok)
            {
                return FormatMicTitle(actionId, result.VerifiedState);
            }

            return "Mic " + FailureSuffix(result);
        }

        if (actionId.StartsWith("camera.", StringComparison.OrdinalIgnoreCase))
        {
            return result.Status == ActionStatus.Ok
                ? "Camera " + ResolveOnOffWord(actionId, result.VerifiedState)
                : "Camera " + FailureSuffix(result);
        }

        if (actionId.StartsWith("vcam.", StringComparison.OrdinalIgnoreCase))
        {
            return result.Status == ActionStatus.Ok
                ? "Virtual camera " + ResolveOnOffWord(actionId, result.VerifiedState)
                : "Virtual camera " + FailureSuffix(result);
        }

        if (actionId.StartsWith("bluetooth.", StringComparison.OrdinalIgnoreCase))
        {
            return result.Status == ActionStatus.Ok
                ? "Bluetooth " + ResolveOnOffWord(actionId, result.VerifiedState)
                : "Bluetooth " + FailureSuffix(result);
        }

        if (actionId.StartsWith("wifi.", StringComparison.OrdinalIgnoreCase))
        {
            return result.Status == ActionStatus.Ok
                ? "WiFi " + ResolveOnOffWord(actionId, result.VerifiedState)
                : "WiFi " + FailureSuffix(result);
        }

        if (actionId.StartsWith("ethernet.", StringComparison.OrdinalIgnoreCase))
        {
            return result.Status == ActionStatus.Ok
                ? "Ethernet " + ResolveOnOffWord(actionId, result.VerifiedState)
                : "Ethernet " + FailureSuffix(result);
        }

        if (actionId.StartsWith("obs.privacy.", StringComparison.OrdinalIgnoreCase))
        {
            if (result.Status == ActionStatus.Ok)
            {
                var active = !string.IsNullOrWhiteSpace(result.VerifiedState)
                    ? result.VerifiedState.Contains("privacy", StringComparison.OrdinalIgnoreCase)
                    : actionId.EndsWith(".off", StringComparison.OrdinalIgnoreCase);
                return active ? "OBS privacy on" : "OBS privacy off";
            }

            return "OBS privacy " + FailureSuffix(result);
        }

        if (actionId.StartsWith("launch.", StringComparison.OrdinalIgnoreCase))
        {
            return result.Status == ActionStatus.Ok
                ? "Launched " + HumanizeSlug(actionId["launch.".Length..])
                : "Launch " + FailureSuffix(result);
        }

        if (actionId.StartsWith("audio.", StringComparison.OrdinalIgnoreCase))
        {
            return result.Status == ActionStatus.Ok
                ? "Audio: " + HumanizeSlug(actionId["audio.".Length..])
                : "Audio " + FailureSuffix(result);
        }

        return TitleFor(actionId);
    }

    public static string BuildMessage(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        if (string.Equals(completed.ActionId, ConfigActionCatalog.PanicAll, StringComparison.Ordinal))
        {
            return PanicNotificationFormatter.FormatBody(completed.Result);
        }

        if (string.Equals(completed.ActionId, ConfigActionCatalog.PanicRestore, StringComparison.Ordinal))
        {
            var statusLine = completed.Result.Status switch
            {
                ActionStatus.Ok => "Status: Success",
                ActionStatus.Partial => "Status: Partial",
                _ when completed.Result.Failure == ActionFailureKind.TimedOut => "Status: Timed out",
                _ when completed.Result.Failure == ActionFailureKind.Cancelled => "Status: Cancelled",
                _ => "Status: Failed",
            };

            var detail = !string.IsNullOrWhiteSpace(completed.Result.Message)
                ? completed.Result.Message.Trim()
                : !string.IsNullOrWhiteSpace(completed.Result.VerifiedState)
                    ? completed.Result.VerifiedState.Trim()
                    : "Restore complete.";

            return statusLine + "\n" + detail;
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

    private static string FormatMicTitle(string actionId, string? verifiedState)
    {
        if (!string.IsNullOrWhiteSpace(verifiedState))
        {
            var trimmed = verifiedState.Trim();
            if (trimmed.StartsWith("unmuted", StringComparison.OrdinalIgnoreCase))
            {
                return "Mic unmuted";
            }

            if (trimmed.StartsWith("muted", StringComparison.OrdinalIgnoreCase))
            {
                return "Mic muted";
            }

            if (trimmed.Contains("no active", StringComparison.OrdinalIgnoreCase))
            {
                return "Mic";
            }
        }

        if (actionId.EndsWith(".on", StringComparison.OrdinalIgnoreCase))
        {
            return "Mic unmuted";
        }

        if (actionId.EndsWith(".off", StringComparison.OrdinalIgnoreCase))
        {
            return "Mic muted";
        }

        return "Mic updated";
    }

    private static bool IsOnState(string? verifiedState, string actionId, bool offMeansActive)
    {
        if (!string.IsNullOrWhiteSpace(verifiedState))
        {
            var trimmed = verifiedState.Trim();
            if (trimmed.Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                return !offMeansActive;
            }

            if (trimmed.Equals("on", StringComparison.OrdinalIgnoreCase))
            {
                return offMeansActive;
            }
        }

        return actionId.EndsWith(".off", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveOnOffWord(string actionId, string? verifiedState)
    {
        if (!string.IsNullOrWhiteSpace(verifiedState))
        {
            var trimmed = verifiedState.Trim();
            if (trimmed.Contains("disabled", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("off", StringComparison.OrdinalIgnoreCase))
            {
                return "off";
            }

            if (trimmed.Contains("enabled", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("on", StringComparison.OrdinalIgnoreCase))
            {
                return "on";
            }
        }

        if (actionId.EndsWith(".off", StringComparison.OrdinalIgnoreCase))
        {
            return "off";
        }

        if (actionId.EndsWith(".on", StringComparison.OrdinalIgnoreCase))
        {
            return "on";
        }

        return "updated";
    }

    private static string FailureSuffix(ActionResult result)
    {
        if (result.Status == ActionStatus.Partial)
        {
            return "partial";
        }

        return result.Failure switch
        {
            ActionFailureKind.TimedOut => "timed out",
            ActionFailureKind.Cancelled => "cancelled",
            ActionFailureKind.SuppressedByRepeatGuard => "suppressed",
            _ => "failed",
        };
    }

    private static string HumanizeSlug(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Action";
        }

        var parts = raw
            .Replace('-', ' ')
            .Replace('_', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return raw;
        }

        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(parts[i]);
        }

        return string.Join(' ', parts);
    }
}
