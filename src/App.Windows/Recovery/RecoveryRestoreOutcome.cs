namespace DeviceControl.App.Windows.Recovery;

/// <summary>
/// What happened when the app asked the service to restore everything.
/// </summary>
/// <remarks>
/// <see cref="CompletedFully"/> is deliberately strict: an unanswered request, a typed refusal,
/// a failed restorer, or an entry left behind all mean the app cannot claim the machine was put
/// back. The caller uses that to decide whether a local undo is still needed before exit.
/// </remarks>
public sealed record RecoveryRestoreOutcome
{
    /// <summary>True when the service answered at all.</summary>
    public required bool Answered { get; init; }

    /// <summary>True when nothing was refused, failed, or left recorded.</summary>
    public required bool CompletedFully { get; init; }

    /// <summary>Entries whose prior state is back.</summary>
    public int Restored { get; init; }

    /// <summary>Entries this build could not act on.</summary>
    public int Skipped { get; init; }

    /// <summary>Entries a restorer tried and failed to restore.</summary>
    public int Failed { get; init; }

    /// <summary>Entries still recorded after the pass.</summary>
    public int Remaining { get; init; }

    /// <summary>Operator-facing explanation, or null.</summary>
    public string? Message { get; init; }

    /// <summary>The service could not be reached or refused the request.</summary>
    public static RecoveryRestoreOutcome Unavailable(string message) =>
        new() { Answered = false, CompletedFully = false, Message = message };

    /// <summary>The service answered with an honest, partial result.</summary>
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

    /// <summary>A line suitable for a tray balloon or the CLI.</summary>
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
