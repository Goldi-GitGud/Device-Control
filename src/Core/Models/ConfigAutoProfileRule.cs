namespace DeviceControl.Core.Models;

public sealed record ConfigAutoProfileRule
{
    public const int MaxRules = 32;

    public const int MaxProcessLength = 128;

    public string Process { get; init; } = string.Empty;

    public string Profile { get; init; } = string.Empty;

    public bool RestoreOnExit { get; init; } = true;

    public static string NormalizeProcessKey(string? process)
    {
        if (string.IsNullOrWhiteSpace(process))
        {
            return string.Empty;
        }

        var trimmed = process.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed.ToLowerInvariant();
    }

    public static bool IsValidProcessName(string? process, out string error)
    {
        if (string.IsNullOrWhiteSpace(process))
        {
            error = "process name must not be empty";
            return false;
        }

        var trimmed = process.Trim();
        if (trimmed.Length > MaxProcessLength)
        {
            error = $"process name must be at most {MaxProcessLength} characters";
            return false;
        }

        for (var i = 0; i < trimmed.Length; i++)
        {
            var ch = trimmed[i];
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                error = "process name must not contain whitespace or control characters";
                return false;
            }

            if (ch is '/' or '\\' or ':' or '*' or '?')
            {
                error = "enter a process file name only (for example 'zoom.exe'), not a path or wildcard";
                return false;
            }
        }

        if (string.IsNullOrEmpty(NormalizeProcessKey(trimmed)))
        {
            error = "process name must not be empty";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
