using System.Text;
using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows.Actions.Panic;

/// <summary>
/// Formats <c>panic.all</c> <see cref="ActionResult"/> outcomes into concise titles and body text
/// suited for Windows tray balloon notifications.
/// </summary>
public static class PanicNotificationFormatter
{
    /// <summary>Default maximum length for tray balloon body text.</summary>
    public const int DefaultMaxBodyLength = 240;

    /// <summary>Formats both the balloon title and body for a panic outcome.</summary>
    public static (string Title, string Body) FormatBalloon(
        ActionResult result,
        int maxBodyLength = DefaultMaxBodyLength) =>
        (FormatTitle(result), FormatBody(result, maxBodyLength));

    /// <summary>Formats a short tray balloon title reflecting the overall panic outcome.</summary>
    public static string FormatTitle(ActionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Status == ActionStatus.Ok)
        {
            return "Panic: All off";
        }

        if (result.Status == ActionStatus.Partial)
        {
            return "Panic: Partial off";
        }

        return result.Failure switch
        {
            ActionFailureKind.SuppressedByRepeatGuard => "Panic: Suppressed",
            ActionFailureKind.TimedOut => "Panic: Timed out",
            ActionFailureKind.Cancelled => "Panic: Cancelled",
            _ => "Panic: Failed",
        };
    }

    /// <summary>
    /// Formats per-member outcomes into a concise tray balloon body bounded by <paramref name="maxLength"/>.
    /// </summary>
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

        return Truncate(raw, maxLength);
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
            ActionStatus.Partial => "Panic cut completed partially.",
            _ => "Panic cut failed.",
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
