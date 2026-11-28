namespace DeviceControl.Service.Windows.State;

/// <summary>The outcome of writing or deleting the state file.</summary>
/// <remarks>
/// A failed write is reported, never thrown. The state file is a safety record: a caller that
/// cannot write it needs to log and continue, not take the service down.
/// </remarks>
public sealed record StateSaveResult
{
    /// <summary>True when the file now reflects the document, or was deleted.</summary>
    public required bool Succeeded { get; init; }

    /// <summary>True when the write removed the file because nothing was left to restore.</summary>
    public bool RemovedFile { get; init; }

    /// <summary>Operator-facing explanation, or null.</summary>
    public string? Message { get; init; }

    /// <summary>The write succeeded.</summary>
    public static StateSaveResult Ok(string? message = null, bool removedFile = false) =>
        new() { Succeeded = true, Message = message, RemovedFile = removedFile };

    /// <summary>The write failed and the previous file, if any, is untouched.</summary>
    public static StateSaveResult Failure(string message) =>
        new() { Succeeded = false, Message = message };
}

/// <summary>The outcome of one read-modify-write of the state file.</summary>
public sealed record StateUpdateResult
{
    /// <summary>What the store found before the update.</summary>
    public required StateLoadResult Loaded { get; init; }

    /// <summary>
    /// What happened to the file, or null when the update was refused before running. Null
    /// means the callback was not invoked and nothing on disk changed.
    /// </summary>
    public StateSaveResult? Saved { get; init; }

    /// <summary>True when the update did not run because the existing file must not be replaced.</summary>
    public bool IsRefused => Saved is null;
}
