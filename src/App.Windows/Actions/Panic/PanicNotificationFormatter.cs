using System.Text;
using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows.Actions.Panic;

public static class PanicNotificationFormatter
{
    public const int DefaultMaxBodyLength = 240;

    public static (string Title, string Body) FormatBalloon(
        ActionResult result,
        int maxBodyLength = DefaultMaxBodyLength) =>
        (FormatTitle(result), FormatBody(result, maxBodyLength));

    public static string FormatTitle(ActionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Status == ActionStatus.Ok)
        {
            return "Lockdown: All off";
        }

        if (result.Status == ActionStatus.Partial)
        {
            return "Lockdown: Partial off";
        }

        return result.Failure switch
        {
            ActionFailureKind.SuppressedByRepeatGuard => "Lockdown: Suppressed",
            ActionFailureKind.TimedOut => "Lockdown: Timed out",
            ActionFailureKind.Cancelled => "Lockdown: Cancelled",
            _ => "Lockdown: Failed",
        };
    }

    public static string FormatBody(ActionResult result, int maxLength = DefaultMaxBodyLength)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (maxLength < 16)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxLength),
                maxLength,
                "Maximum balloon body length must be at least 16 characters.");
        }

        string raw;
        if (result.Items.Count == 0)
        {
            raw = FormatWithoutItems(result);
        }
        else
        {
            raw = FormatWithItems(result);
        }

        var statusLine = FormatStatusLine(result);
        return Truncate(statusLine + "\n" + raw, maxLength);
    }

    private static string FormatStatusLine(ActionResult result)
    {
        if (result.Status == ActionStatus.Ok)
        {
            return "Status: Success";
        }

        if (result.Status == ActionStatus.Partial)
        {
            return "Status: Partial";
        }

        return result.Failure switch
        {
            ActionFailureKind.SuppressedByRepeatGuard => "Status: Suppressed",
            ActionFailureKind.TimedOut => "Status: Timed out",
            ActionFailureKind.Cancelled => "Status: Cancelled",
            _ => "Status: Failed",
        };
    }

    private static string FormatWithoutItems(ActionResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.Message))
        {
            return result.Message;
        }

        if (!string.IsNullOrWhiteSpace(result.VerifiedState))
        {
            return result.VerifiedState;
        }

        return result.Status switch
        {
            ActionStatus.Ok => "All configured devices are off.",
            ActionStatus.Partial => "Lockdown cut completed partially.",
            _ => "Lockdown cut failed.",
        };
    }

    private static string FormatWithItems(ActionResult result)
    {
        var okLabels = new List<string>(result.Items.Count);
        var issueSummaries = new List<string>();

        foreach (var item in result.Items)
        {
            var label = FormatItemLabel(item.ItemId);
            if (item.Status == ActionStatus.Ok)
            {
                okLabels.Add(label);
            }
            else
            {
                var reason = FormatIssueReason(item);
                issueSummaries.Add($"{label} ({reason})");
            }
        }

        var total = result.Items.Count;
        if (issueSummaries.Count == 0)
        {
            return $"All off ({okLabels.Count}/{total}): {string.Join(", ", okLabels)}.";
        }

        var sb = new StringBuilder();
        sb.Append(okLabels.Count).Append('/').Append(total).Append(" off");
        if (okLabels.Count > 0)
        {
            sb.Append(" [").Append(string.Join(", ", okLabels)).Append(']');
        }

        sb.Append(". Issues: ").Append(string.Join(", ", issueSummaries)).Append('.');
        return sb.ToString();
    }

    private static string FormatItemLabel(string itemId) =>
        itemId switch
        {
            "mic.off" => "Mic",
            "camera.off" => "Camera",
            "bluetooth.off" => "Bluetooth",
            "wifi.off" => "WiFi",
            "ethernet.off" => "Ethernet",
            _ => itemId,
        };

    private static string FormatIssueReason(ActionItemResult item)
    {
        if (item.Status == ActionStatus.Partial)
        {
            return !string.IsNullOrWhiteSpace(item.VerifiedState) ? item.VerifiedState : "partial";
        }

        if (!string.IsNullOrWhiteSpace(item.Message))
        {
            return item.Message.TrimEnd('.');
        }

        return "failed";
    }

    private static string Truncate(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        const string ellipsis = "...";
        return string.Concat(text.AsSpan(0, maxLength - ellipsis.Length).TrimEnd(), ellipsis);
    }
}
