namespace DeviceControl.Core;

public static class TextFormatting
{
    public static string Truncate(string text, int maxLength) =>
        Truncate(text, maxLength, "…", trimEnd: false);

    public static string Truncate(string text, int maxLength, string ellipsis, bool trimEnd = false)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        var slice = text.AsSpan(0, maxLength - ellipsis.Length);
        return trimEnd
            ? string.Concat(slice.TrimEnd(), ellipsis)
            : string.Concat(slice, ellipsis);
    }
}
