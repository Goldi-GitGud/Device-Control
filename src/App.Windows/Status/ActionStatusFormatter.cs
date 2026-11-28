using System.Globalization;
using System.Text;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Status;

/// <summary>
/// Deterministic presentation formatters for verified device status snapshots and action completions.
/// </summary>
public static class ActionStatusFormatter
{
    /// <summary>Maximum length accepted by the Windows tray tooltip.</summary>
    public const int MaxTraySummaryLength = 63;

    private const int MaxHighlightedFailedItems = 4;

    /// <summary>
    /// Formats a compact summary highlighting families currently verified <see cref="VerifiedActionState.Off"/>
    /// or reporting recent failures, bounded to <see cref="MaxTraySummaryLength"/>.
    /// </summary>
    public static string FormatTraySummary(ActionStatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var offFamilies = new List<string>();
        var failedFamilies = new List<string>();
        var allOn = true;

        foreach (var family in ActionStatusSnapshot.V1Families)
        {
            var status = snapshot.Families.TryGetValue(family, out var found)
                ? found
                : DeviceFamilyStatus.Unknown(family);

            if (status.State != VerifiedActionState.On)
            {
                allOn = false;
            }

            var label = ShortFamilyName(family);
            if (status.State == VerifiedActionState.Off)
            {
                offFamilies.Add(label);
            }

            if (status.LastStatus is ActionStatus.Failed or ActionStatus.Partial)
            {
                failedFamilies.Add(label);
            }
        }

        string summary;
        if (offFamilies.Count > 0 && failedFamilies.Count > 0)
        {
            summary = $"Off: {string.Join(", ", offFamilies)} | Failed: {string.Join(", ", failedFamilies)}";
        }
        else if (offFamilies.Count > 0)
        {
            summary = $"Off: {string.Join(", ", offFamilies)}";
        }
        else if (failedFamilies.Count > 0)
        {
            summary = $"Failed: {string.Join(", ", failedFamilies)}";
        }
        else if (snapshot.LastPanic?.Result.Status is ActionStatus.Failed or ActionStatus.Partial)
        {
            summary = $"Failed: {snapshot.LastPanic.ActionId}";
        }
        else if (allOn)
        {
            summary = "Devices: all on";
        }
        else
        {
            summary = "Devices: none off";
        }

        return Truncate(summary, MaxTraySummaryLength);
    }

    /// <summary>
    /// Formats a deterministic notification body including action id, mechanism, verified state,
    /// duration, warnings/failures, and per-item failure highlights for partial or failed outcomes.
    /// </summary>
    public static string FormatNotification(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        var result = completed.Result;
        var builder = new StringBuilder();

        builder.Append(completed.ActionId);
        builder.Append(' ');
        builder.Append(StatusLabel(result));

        if (!string.IsNullOrWhiteSpace(result.Mechanism))
        {
            builder.Append(" [");
            builder.Append(result.Mechanism.Trim());
            builder.Append(']');
        }

        builder.Append(" (");
        var needComma = false;

        if (result.Failure is not null)
        {
            builder.Append(result.Failure.Value);
            needComma = true;
        }

        var stateLabel = string.IsNullOrWhiteSpace(result.VerifiedState)
            ? "unverified"
            : result.VerifiedState.Trim();
        if (needComma)
        {
            builder.Append(", ");
        }

        builder.Append("state: ");
        builder.Append(stateLabel);
        builder.Append(", ");
        builder.Append(FormatDuration(completed.Duration));
        builder.Append(')');

        AppendTextSection(builder, result.Message, result.Detail);
        AppendItemFailureHighlights(builder, result);

        return builder.ToString();
    }

    private static void AppendTextSection(StringBuilder builder, string? message, string? detail)
    {
        var hasMessage = !string.IsNullOrWhiteSpace(message);
        var hasDetail = !string.IsNullOrWhiteSpace(detail);

        if (!hasMessage && !hasDetail)
        {
            return;
        }

        builder.Append(": ");
        if (hasMessage)
        {
            var trimmedMessage = message!.Trim();
            builder.Append(trimmedMessage);

            if (hasDetail)
            {
                var trimmedDetail = detail!.Trim();
                if (!trimmedMessage.Contains(trimmedDetail, StringComparison.OrdinalIgnoreCase))
                {
                    builder.Append(" (");
                    builder.Append(trimmedDetail);
                    builder.Append(')');
                }
            }
        }
        else
        {
            builder.Append(detail!.Trim());
        }
    }

    private static void AppendItemFailureHighlights(StringBuilder builder, ActionResult result)
    {
        if (result.Status == ActionStatus.Ok || result.Items.Count == 0)
        {
            return;
        }

        var failedItems = new List<ActionItemResult>();
        var okCount = 0;
        foreach (var item in result.Items)
        {
            if (item.Status == ActionStatus.Ok)
            {
                okCount++;
            }
            else
            {
                failedItems.Add(item);
            }
        }

        if (failedItems.Count == 0)
        {
            return;
        }

        builder.Append(CultureInfo.InvariantCulture, $" | {okCount}/{result.Items.Count} ok; failed: ");

        var shown = Math.Min(failedItems.Count, MaxHighlightedFailedItems);
        for (var i = 0; i < shown; i++)
        {
            if (i > 0)
            {
                builder.Append("; ");
            }

            var item = failedItems[i];
            builder.Append(item.ItemId);

            var reason = !string.IsNullOrWhiteSpace(item.Message)
                ? item.Message.Trim()
                : !string.IsNullOrWhiteSpace(item.Detail)
                    ? item.Detail.Trim()
                    : item.Status.ToString();

            builder.Append(" (");
            builder.Append(reason);
            builder.Append(')');
        }

        if (failedItems.Count > shown)
        {
            builder.Append(CultureInfo.InvariantCulture, $"; +{failedItems.Count - shown} more");
        }
    }

    private static string StatusLabel(ActionResult result)
    {
        if (result.Failure == ActionFailureKind.SuppressedByRepeatGuard)
        {
            return "suppressed";
        }

        return result.Status switch
        {
            ActionStatus.Ok => "ok",
            ActionStatus.Partial => "partial",
            _ => "failed",
        };
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        if (duration.TotalSeconds >= 1.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{duration.TotalSeconds:0.##} s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(duration.TotalMilliseconds):0} ms");
    }

    private static string ShortFamilyName(ConfigDeviceKind family) =>
        family switch
        {
            ConfigDeviceKind.Microphone => "Mic",
            ConfigDeviceKind.Camera => "Cam",
            ConfigDeviceKind.Bluetooth => "BT",
            ConfigDeviceKind.Wifi => "WiFi",
            ConfigDeviceKind.Ethernet => "Eth",
            _ => family.ToString(),
        };

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";
}
