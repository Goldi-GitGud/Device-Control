using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Status;

public static partial class ActionStatusFormatter
{
    public const int MaxTraySummaryLength = 63;

    private const int MaxHighlightedFailedItems = 4;

    [GeneratedRegex(@"^(?:MIC|CAMERA|WIFI|ETHERNET|BLUETOOTH|VCAM|OBS)\s+(?:off|on|toggle)\s+\([^)]+\)(?::\s*)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HandlerPrefixRegex();

    [GeneratedRegex(@"^(muted|unmuted)\s+(\d+)/(\d+)\s+endpoint\(s\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndpointFractionRegex();

    [GeneratedRegex(@"^(?:off|on)\s+(\d+)/(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RadioFractionRegex();

    [GeneratedRegex(@"^(\d+)\s+(disabled|enabled)(?:\.)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceCountStateRegex();

    [GeneratedRegex(@"\b(\d+)/(\d+)\s+(\w+)\(s\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FractionPluralRegex();

    public static string FormatTraySummary(ActionStatusSnapshot snapshot, bool privacyCurtainActive = false)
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

        if (privacyCurtainActive)
        {
            allOn = false;
            offFamilies.Add("Screen");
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

    public static string FormatNotification(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        var result = completed.Result;
        var builder = new StringBuilder();
        builder.Append(FormatStatusLine(completed.ActionId, result));

        var summary = BuildReadableSummary(completed.ActionId, result);
        if (!string.IsNullOrWhiteSpace(summary))
        {
            builder.Append('\n');
            builder.Append(summary);
        }

        AppendItemFailureHighlights(builder, result);
        return builder.ToString();
    }

    private static string FormatStatusLine(string actionId, ActionResult result)
    {
        if (result.Failure == ActionFailureKind.SuppressedByRepeatGuard)
        {
            return "Status: Suppressed";
        }

        if (result.Status == ActionStatus.Ok
            && ConfigActionCatalog.IsScreenAction(actionId)
            && !string.IsNullOrWhiteSpace(result.Detail))
        {
            return "Status: Warning";
        }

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
            ActionFailureKind.TimedOut => "Status: Timed out",
            ActionFailureKind.Cancelled => "Status: Cancelled",
            _ => "Status: Failed",
        };
    }

    private static string BuildReadableSummary(string actionId, ActionResult result)
    {
        var body = string.IsNullOrWhiteSpace(result.Message)
            ? string.Empty
            : StripHandlerPrefix(result.Message!);

        if (string.IsNullOrWhiteSpace(body) && !string.IsNullOrWhiteSpace(result.VerifiedState))
        {
            body = FormatPhraseForAction(actionId, result.VerifiedState!);
        }
        else if (!string.IsNullOrWhiteSpace(body))
        {
            body = FormatPhraseForAction(actionId, body);
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            body = actionId;
        }

        body = CapitalizeFirst(body.Trim());

        if (!string.IsNullOrWhiteSpace(result.Detail))
        {
            var detail = result.Detail.Trim();
            if (!body.Contains(detail, StringComparison.OrdinalIgnoreCase))
            {
                body += " (" + detail + ")";
            }
        }

        return body;
    }

    private static string StripHandlerPrefix(string message) =>
        HandlerPrefixRegex().Replace(message.Trim(), string.Empty).Trim();

    private static string FormatPhraseForAction(string actionId, string text)
    {
        var trimmed = text.Trim();

        var epMatch = EndpointFractionRegex().Match(trimmed);
        if (epMatch.Success)
        {
            var state = epMatch.Groups[1].Value.ToLowerInvariant();
            var numerator = epMatch.Groups[2].Value;
            var denominator = epMatch.Groups[3].Value;
            var unit = denominator == "1" ? "endpoint" : "endpoints";
            return $"{numerator}/{denominator} {unit} {state}";
        }

        var radioMatch = RadioFractionRegex().Match(trimmed);
        if (radioMatch.Success)
        {
            var state = trimmed.StartsWith("on", StringComparison.OrdinalIgnoreCase) ? "enabled" : "disabled";
            var numerator = radioMatch.Groups[1].Value;
            var denominator = radioMatch.Groups[2].Value;
            var unit = denominator == "1" ? "radio" : "radios";
            return $"{numerator}/{denominator} {unit} {state}";
        }

        var deviceCountMatch = DeviceCountStateRegex().Match(trimmed);
        if (deviceCountMatch.Success)
        {
            var count = int.Parse(deviceCountMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var state = deviceCountMatch.Groups[2].Value.ToLowerInvariant();
            var noun = ResolveDeviceNoun(actionId, plural: count != 1);
            return $"{count} {noun} {state}";
        }

        trimmed = FractionPluralRegex().Replace(trimmed, m =>
        {
            var numerator = m.Groups[1].Value;
            var denominator = m.Groups[2].Value;
            var singular = m.Groups[3].Value;
            var unit = denominator == "1" ? singular : singular + "s";
            return $"{numerator}/{denominator} {unit}";
        });

        return trimmed;
    }

    private static string ResolveDeviceNoun(string actionId, bool plural)
    {
        if (actionId.StartsWith("camera.", StringComparison.OrdinalIgnoreCase))
        {
            return plural ? "cameras" : "camera";
        }

        if (actionId.StartsWith("vcam.", StringComparison.OrdinalIgnoreCase))
        {
            return plural ? "virtual cameras" : "virtual camera";
        }

        if (actionId.StartsWith("wifi.", StringComparison.OrdinalIgnoreCase))
        {
            return plural ? "WiFi adapters" : "WiFi adapter";
        }

        if (actionId.StartsWith("ethernet.", StringComparison.OrdinalIgnoreCase))
        {
            return plural ? "Ethernet adapters" : "Ethernet adapter";
        }

        if (actionId.StartsWith("bluetooth.", StringComparison.OrdinalIgnoreCase))
        {
            return plural ? "radios" : "radio";
        }

        return plural ? "devices" : "device";
    }

    private static string CapitalizeFirst(string value)
    {
        if (value.Length == 0 || !char.IsLetter(value[0]) || char.IsUpper(value[0]))
        {
            return value;
        }

        return char.ToUpperInvariant(value[0]) + value[1..];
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

        builder.Append(CultureInfo.InvariantCulture, $"\n{okCount}/{result.Items.Count} ok · Failed: ");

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
