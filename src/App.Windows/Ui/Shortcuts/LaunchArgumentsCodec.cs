using System.Text;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

/// <summary>
/// Lossless formatter and parser for <see cref="Core.Models.ConfigAction.Arguments"/>
/// inside a single-line WinForms text box.
/// </summary>
internal static class LaunchArgumentsCodec
{
    internal static string Format(IReadOnlyList<string>? arguments)
    {
        if (arguments is null || arguments.Count == 0)
        {
            return string.Empty;
        }

        var parts = new string[arguments.Count];
        for (var i = 0; i < arguments.Count; i++)
        {
            parts[i] = QuoteIfNeeded(arguments[i]);
        }

        return string.Join(' ', parts);
    }

    internal static bool TryParse(
        string? text,
        out IReadOnlyList<string>? arguments,
        out string? error)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            arguments = null;
            error = null;
            return true;
        }

        var parsed = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];

            if (inQuotes)
            {
                if (ch == '\\' && i + 1 < text.Length && text[i + 1] is '"' or '\\')
                {
                    current.Append(text[i + 1]);
                    i++;
                    continue;
                }

                if (ch == '"')
                {
                    inQuotes = false;
                    continue;
                }

                current.Append(ch);
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (hasToken)
                {
                    parsed.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }

                continue;
            }

            hasToken = true;
            if (ch == '"')
            {
                inQuotes = true;
                continue;
            }

            current.Append(ch);
        }

        if (inQuotes)
        {
            arguments = null;
            error = "arguments contain an unclosed quotation mark";
            return false;
        }

        if (hasToken)
        {
            parsed.Add(current.ToString());
        }

        arguments = parsed.Count == 0 ? null : parsed.ToArray();
        error = null;
        return true;
    }

    private static string QuoteIfNeeded(string argument)
    {
        if (argument.Length == 0)
        {
            return "\"\"";
        }

        var needsQuotes = false;
        foreach (var ch in argument)
        {
            if (char.IsWhiteSpace(ch) || ch == '"')
            {
                needsQuotes = true;
                break;
            }
        }

        if (!needsQuotes)
        {
            return argument;
        }

        var builder = new StringBuilder(argument.Length + 4);
        builder.Append('"');
        foreach (var ch in argument)
        {
            if (ch is '"' or '\\')
            {
                builder.Append('\\');
            }

            builder.Append(ch);
        }

        builder.Append('"');
        return builder.ToString();
    }
}
