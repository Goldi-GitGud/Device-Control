namespace DeviceControl.Service.Windows.State;

/// <summary>What <see cref="StateStore.LoadAsync"/> found on disk.</summary>
public enum StateLoadStatus
{
    /// <summary>No state file: nothing to restore. The normal case on a fresh install.</summary>
    Absent = 0,

    /// <summary>A schema version 1 document was read.</summary>
    Loaded = 1,

    /// <summary>
    /// The file could not be understood. It has been quarantined and the caller continues
    /// with an empty document; <see cref="StateLoadResult.QuarantinePath"/> names the copy.
    /// </summary>
    Corrupt = 2,

    /// <summary>
    /// A newer build wrote the file. It was left untouched and must not be replaced: guessing
    /// at a schema this build does not know could destroy a restore record it cannot read.
    /// </summary>
    UnsupportedVersion = 3,

    /// <summary>
    /// The file exists but could not be read, or could not be moved out of the way after a
    /// corruption. Nothing has been modified, so it must not be overwritten either.
    /// </summary>
    Unreadable = 4,
}

/// <summary>
/// The outcome of loading the state file, including the document the caller should act on.
/// </summary>
/// <remarks>
/// <see cref="Document"/> is always safe to read: it is empty for
/// <see cref="StateLoadStatus.Absent"/> and <see cref="StateLoadStatus.Corrupt"/>. Only
/// <see cref="IsUsable"/> decides whether the caller may write the file back.
/// </remarks>
public sealed record StateLoadResult
{
    /// <summary>What was found.</summary>
    public required StateLoadStatus Status { get; init; }

    /// <summary>
    /// The document to work with. Empty when nothing usable was on disk. For
    /// <see cref="StateLoadStatus.UnsupportedVersion"/> and
    /// <see cref="StateLoadStatus.Unreadable"/> this is empty too, but the file must not be
    /// replaced.
    /// </summary>
    public required StateDocument Document { get; init; }

    /// <summary>Operator-facing explanation, or null when there is nothing to explain.</summary>
    public string? Message { get; init; }

    /// <summary>Where the unusable file was moved, when a quarantine succeeded.</summary>
    public string? QuarantinePath { get; init; }

    /// <summary>Entries dropped or folded together while loading, one line each.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>True when writing the state back cannot destroy a record this build cannot read.</summary>
    public bool IsUsable =>
        Status is StateLoadStatus.Absent or StateLoadStatus.Loaded or StateLoadStatus.Corrupt;

    internal static StateLoadResult Absent() =>
        new() { Status = StateLoadStatus.Absent, Document = StateDocument.Empty };

    internal static StateLoadResult Loaded(StateDocument document, IReadOnlyList<string> warnings) =>
        new() { Status = StateLoadStatus.Loaded, Document = document, Warnings = warnings };

    internal static StateLoadResult Corrupt(string message, string? quarantinePath) =>
        new()
        {
            Status = StateLoadStatus.Corrupt,
            Document = StateDocument.Empty,
            Message = message,
            QuarantinePath = quarantinePath,
        };

    internal static StateLoadResult UnsupportedVersion(string message) =>
        new()
        {
            Status = StateLoadStatus.UnsupportedVersion,
            Document = StateDocument.Empty,
            Message = message,
        };

    internal static StateLoadResult Unreadable(string message) =>
        new()
        {
            Status = StateLoadStatus.Unreadable,
            Document = StateDocument.Empty,
            Message = message,
        };
}
