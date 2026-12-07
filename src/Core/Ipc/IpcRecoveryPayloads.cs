namespace DeviceControl.Core.Ipc;

public enum IpcRestoreMode
{
    ManualForceAll = 0,

    CleanExit = 1,
}

public sealed record IpcRestorePayload
{
    public required IpcRestoreMode Mode { get; init; }
}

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

    public bool PersistOnCleanExit { get; init; }

    public bool PersistOnReboot { get; init; }
}

public sealed record IpcRecoveryStatePayload
{
    public required bool RestorePending { get; init; }

    public required int PendingCount { get; init; }

    public required bool StateUsable { get; init; }

    public int PersistedCount { get; init; }

    public IReadOnlyList<string> PersistedFamilies { get; init; } = [];
}

public sealed record IpcRestoreResultPayload
{
    public required int Restored { get; init; }

    public required int Skipped { get; init; }

    public required int Failed { get; init; }

    public required int Remaining { get; init; }

    public required bool StateWritten { get; init; }

    public string? RefusalReason { get; init; }

    public int Persisted { get; init; }
}

public sealed record IpcFamilyPersistence
{
    public bool StayOffOnCleanExit { get; init; }

    public bool StayOffAfterCrashOrReboot { get; init; }
}

public sealed record IpcSyncPersistencePayload
{
    public IpcFamilyPersistence? Mic { get; init; }

    public IpcFamilyPersistence? Camera { get; init; }

    public IpcFamilyPersistence? Bluetooth { get; init; }

    public IpcFamilyPersistence? Wifi { get; init; }

    public IpcFamilyPersistence? Ethernet { get; init; }
}
