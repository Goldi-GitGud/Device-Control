namespace DeviceControl.Service.Windows.State;

public enum StateLoadStatus
{
    Absent = 0,

    Loaded = 1,

    Corrupt = 2,

    UnsupportedVersion = 3,

    Unreadable = 4,
}

public sealed record StateLoadResult
{
    public required StateLoadStatus Status { get; init; }

    public required StateDocument Document { get; init; }

    public string? Message { get; init; }

    public string? QuarantinePath { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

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
