namespace DeviceControl.Core.Devices;

public static class VirtualCameraMatcher
{
    private static readonly HashSet<string> VirtualServiceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "droidcam",
        "droidcamvideo",
        "manycam",
        "mcvidrv",
        "iriunwebcam",
        "iriun",
        "xsplitvcam",
        "splitcam",
        "snapcamera",
        "camo",
        "epoccam",
        "elgatovcam",
        "nvbroadcast",
        "obs-virtualcam",
        "prismvirtualcam",
        "ivcam",
        "vcam",
        "unitycapture",
        "altercam",
        "youcam",
        "chromacam",
        "finecam",
        "e2esoftvcam",
    };

    private static readonly string[] VirtualDescriptionTokens =
    {
        "virtual camera",
        "virtual cam",
        "obs virtual",
        "obs-camera",
        "droidcam",
        "iriun webcam",
        "manycam",
        "snap camera",
        "xsplit vcam",
        "epoccam",
        "elgato virtual",
        "splitcam",
        "ivcam",
        "finecam",
        "chromacam",
        "prism virtual",
        "unity video capture",
        "camo camera",
        "nvidia broadcast",
    };

    private static readonly string[] ExcludedDescriptionTokens =
    {
        "scanner",
        "wia",
        "fax",
        "printer",
        "microphone",
        "mic array",
        "speaker",
        "headset",
        "headphone",
        "audio endpoint",
        "line in",
        "midi",
        "high definition audio",
        "realtek audio",
        "hdmi audio",
        "virtual audio",
    };

    public static bool IsVirtualCamera(
        string? instanceId,
        string? serviceName,
        string? description,
        bool isCameraClass)
    {
        var trimmedService = serviceName?.Trim() ?? string.Empty;
        if (trimmedService.Length > 0 && VirtualServiceNames.Contains(trimmedService))
        {
            return true;
        }

        var trimmedDescription = description?.Trim() ?? string.Empty;
        if (ContainsAnyToken(trimmedDescription, ExcludedDescriptionTokens))
        {
            return false;
        }

        if (ContainsAnyToken(trimmedDescription, VirtualDescriptionTokens))
        {
            return true;
        }

        if (isCameraClass && !string.IsNullOrWhiteSpace(instanceId))
        {
            var trimmedId = instanceId.TrimStart();
            if (trimmedId.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase)
                || trimmedId.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsVirtualCameraInAuxiliaryClass(
        string? instanceId,
        string? serviceName,
        string? description) =>
        IsVirtualCamera(instanceId, serviceName, description, isCameraClass: false);

    private static bool ContainsAnyToken(string text, string[] tokens)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var token in tokens)
        {
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
