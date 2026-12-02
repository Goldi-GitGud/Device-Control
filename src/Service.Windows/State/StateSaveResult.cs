namespace DeviceControl.Service.Windows.State;

public sealed record StateSaveResult
{
    public required bool Succeeded { get; init; }

    public bool RemovedFile { get; init; }

    public string? Message { get; init; }

    public static StateSaveResult Ok(string? message = null, bool removedFile = false) =>
        new() { Succeeded = true, Message = message, RemovedFile = removedFile };

    public static StateSaveResult Failure(string message) =>
        new() { Succeeded = false, Message = message };
}

public sealed record StateUpdateResult
{
    public required StateLoadResult Loaded { get; init; }

    public StateSaveResult? Saved { get; init; }

    public bool IsRefused => Saved is null;
}
