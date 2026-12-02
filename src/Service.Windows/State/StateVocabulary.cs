namespace DeviceControl.Service.Windows.State;

public static class StateVocabulary
{
    public const string Mic = "mic";

    public const string Camera = "camera";

    public const string Bluetooth = "bluetooth";

    public const string Wifi = "wifi";

    public const string Ethernet = "ethernet";

    public const string Microphone = "microphone";

    public const string On = "on";

    public const string Off = "off";

    public const string Muted = "muted";

    public const string Unmuted = "unmuted";

    public const string In = "in";

    public const string Out = "out";

    public const string Tcp = "tcp";

    public const string Udp = "udp";

    public const int MaximumKeyLength = 64;

    public static bool IsWellFormedKey(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaximumKeyLength)
        {
            return false;
        }

        var previousWasHyphen = true;
        foreach (var character in value)
        {
            if (character == '-')
            {
                if (previousWasHyphen)
                {
                    return false;
                }

                previousWasHyphen = true;
                continue;
            }

            var isLowerLetter = character is >= 'a' and <= 'z';
            if (previousWasHyphen)
            {
                // A key must start with a letter, and a hyphen must be followed by one.
                if (!isLowerLetter)
                {
                    return false;
                }
            }
            else if (!isLowerLetter && character is not (>= '0' and <= '9'))
            {
                return false;
            }

            previousWasHyphen = false;
        }

        return !previousWasHyphen;
    }
}
