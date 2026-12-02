namespace DeviceControl.App.Windows.Recovery;

public sealed record RecoveryRestoreOutcome
{
    public required bool Answered { get; init; }

    public required bool CompletedFully { get; init; }

    public int Restored { get; init; }

    public int Skipped { get; init; }

    public int Failed { get; init; }

    public int Remaining { get; init; }

    public string? Message { get; init; }

    public static RecoveryRestoreOutcome Unavailable(string message) =>
        new() { Answered = false, CompletedFully = false, Message = message };

    public static RecoveryRestoreOutcome FromCounts(
        int restored,
        int skipped,
        int failed,
        int remaining,
        string? refusal) =>
        new()
        {
            Answered = true,
            CompletedFully = refusal is null && failed == 0 && remaining == 0,
            Restored = restored,
            Skipped = skipped,
            Failed = failed,
            Remaining = remaining,
            Message = refusal,
        };

    public string Describe()
    {
        if (!Answered)
        {
            return Message ?? "The Device Control service did not answer.";
        }

        if (CompletedFully)
        {
            return $"Restored {Restored} change(s); nothing is left to restore.";
        }

        var parts = new List<string> { $"Restored {Restored}" };
        if (Skipped > 0)
        {
            parts.Add("skipped " + Skipped);
        }

        if (Failed > 0)
        {
            parts.Add("failed " + Failed);
        }

        if (Remaining > 0)
        {
            parts.Add("still recorded " + Remaining);
        }

        var detail = Message is null ? string.Empty : " " + Message;
        return string.Join(", ", parts) + "." + detail;
    }
}
