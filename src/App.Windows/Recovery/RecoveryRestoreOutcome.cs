namespace DeviceControl.App.Windows.Recovery;

public sealed record RecoveryRestoreOutcome
{
    public required bool Answered { get; init; }

    public required bool CompletedFully { get; init; }

    public int Restored { get; init; }

    public int Skipped { get; init; }

    public int Failed { get; init; }

    public int Remaining { get; init; }

    public int Persisted { get; init; }

    public string? Message { get; init; }

    public static RecoveryRestoreOutcome Unavailable(string message) =>
        new() { Answered = false, CompletedFully = false, Message = message };

    public static RecoveryRestoreOutcome FromCounts(
        int restored,
        int skipped,
        int failed,
        int remaining,
        string? refusal,
        int persisted = 0) =>
        new()
        {
            Answered = true,
            CompletedFully = refusal is null && failed == 0 && remaining == 0,
            Restored = restored,
            Skipped = skipped,
            Failed = failed,
            Remaining = remaining,
            Persisted = persisted,
            Message = refusal,
        };

    public string Describe()
    {
        if (!Answered)
        {
            return Message ?? "The Device Control service did not answer.";
        }

        if (CompletedFully && Skipped == 0)
        {
            var suffix = string.IsNullOrWhiteSpace(Message) ? string.Empty : " " + Message;
            return $"Restored {Restored} change(s); nothing is left to restore.{suffix}";
        }

        var parts = new List<string> { $"Restored {Restored}" };
        var otherSkipped = Math.Max(0, Skipped - Persisted);
        if (otherSkipped > 0)
        {
            parts.Add("skipped " + otherSkipped);
        }

        if (Persisted > 0)
        {
            parts.Add("kept off (persisted) " + Persisted);
        }

        if (Failed > 0)
        {
            parts.Add("failed " + Failed);
        }

        var actionableRemaining = Math.Max(0, Remaining - Persisted);
        if (actionableRemaining > 0)
        {
            parts.Add("still recorded " + actionableRemaining);
        }

        var detail = Message is null ? string.Empty : " " + Message;
        return string.Join(", ", parts) + "." + detail;
    }
}
