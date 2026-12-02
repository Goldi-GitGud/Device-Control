namespace DeviceControl.Core.Ipc;

public sealed record IpcHeartbeatPayload
{
    public required Guid AppInstanceId { get; init; }
}

public sealed record IpcRecordPayload
{
    public required string ActionId { get; init; }

    public required string Mechanism { get; init; }

    public required string PriorState { get; init; }

    public required bool RestoreRequired { get; init; }
}

public sealed record IpcRecoveryStatePayload
{
    public required bool RestorePending { get; init; }

    public required int PendingCount { get; init; }

    public required bool StateUsable { get; init; }
}

public sealed record IpcRestoreResultPayload
{
    public required int Restored { get; init; }

    public required int Skipped { get; init; }

    public required int Failed { get; init; }

    public required int Remaining { get; init; }

    public required bool StateWritten { get; init; }

    public string? RefusalReason { get; init; }
}
