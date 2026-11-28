namespace DeviceControl.Service.Windows.State;

/// <summary>
/// The mechanism and class keys used by the state file, and the shape rule every key follows.
/// </summary>
/// <remarks>
/// <para>
/// <b>Keys are strings, not enums, on purpose.</b> A build must be able to read a file written
/// by a newer build without destroying it: an entry whose key this build does not know is kept
/// and reported as skipped, never deleted. A closed enum would make that impossible, because
/// the whole document would fail to deserialise.
/// </para>
/// <para>
/// A key is a lowercase token such as <c>mic</c>, <c>bluetooth</c> or <c>microphone</c>.
/// <see cref="IsWellFormedKey"/> is the structural check applied at load; deciding what a key
/// means is the restorer registry's job, at restore time.
/// </para>
/// </remarks>
public static class StateVocabulary
{
    /// <summary>Microphone, always an L1 endpoint mute (decision 7).</summary>
    public const string Mic = "mic";

    /// <summary>Camera, an L2 device disable.</summary>
    public const string Camera = "camera";

    /// <summary>Bluetooth radio, an L1 radio state.</summary>
    public const string Bluetooth = "bluetooth";

    /// <summary>WiFi adapter, an L2 device disable.</summary>
    public const string Wifi = "wifi";

    /// <summary>Ethernet adapter, an L2 device disable.</summary>
    public const string Ethernet = "ethernet";

    /// <summary>Capture endpoint class, as opposed to the <see cref="Mic"/> mechanism.</summary>
    public const string Microphone = "microphone";

    /// <summary>Prior state: the radio or feature was on.</summary>
    public const string On = "on";

    /// <summary>Prior state: the radio or feature was off.</summary>
    public const string Off = "off";

    /// <summary>Prior state: the endpoint was muted.</summary>
    public const string Muted = "muted";

    /// <summary>Prior state: the endpoint was unmuted.</summary>
    public const string Unmuted = "unmuted";

    /// <summary>Firewall rule direction towards the machine.</summary>
    public const string In = "in";

    /// <summary>Firewall rule direction away from the machine.</summary>
    public const string Out = "out";

    /// <summary>Firewall rule protocol.</summary>
    public const string Tcp = "tcp";

    /// <summary>Firewall rule protocol.</summary>
    public const string Udp = "udp";

    /// <summary>Longest key the schema accepts.</summary>
    public const int MaximumKeyLength = 64;

    /// <summary>
    /// Structural check for a key: lowercase, starts with a letter, then letters, digits and
    /// single hyphens.
    /// </summary>
    /// <remarks>
    /// A key that fails this check is a malformed entry, not an unknown one: an unknown
    /// mechanism is kept, a malformed one is dropped at load with a warning.
    /// </remarks>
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
