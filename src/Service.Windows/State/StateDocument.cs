using System.Text.Json.Serialization;

namespace DeviceControl.Service.Windows.State;

public sealed record StateDocument
{
    public int SchemaVersion { get; init; } = StateSchema.Version;

    public required DateTimeOffset WrittenAtUtc { get; init; }

    public required Guid AppInstanceId { get; init; }

    public IReadOnlyList<StateDeviceEntry> Devices { get; init; } = [];

    public IReadOnlyList<StateMechanismEntry> Mechanisms { get; init; } = [];

    public IReadOnlyList<StateFirewallRuleEntry> FirewallRules { get; init; } = [];

    [JsonIgnore]
    public bool IsEmpty =>
        Devices.Count == 0 && Mechanisms.Count == 0 && FirewallRules.Count == 0;

    public static StateDocument Empty { get; } = new()
    {
        // Both fields are stamped by the store before a write; they are required so a document
        // missing them cannot be loaded, not because these placeholder values mean anything.
        WrittenAtUtc = DateTimeOffset.UnixEpoch,
        AppInstanceId = Guid.Empty,
    };
}

public sealed record StateDeviceEntry
{
    public required string InstanceId { get; init; }

    public required string DeviceClass { get; init; }

    public required bool PriorEnabled { get; init; }

    public string? ActionId { get; init; }

    public bool PersistOnCleanExit { get; init; }

    public bool PersistOnReboot { get; init; }
}

public sealed record StateMechanismEntry
{
    public required string Mechanism { get; init; }

    public required string PriorState { get; init; }

    public string? ActionId { get; init; }

    public bool PersistOnCleanExit { get; init; }

    public bool PersistOnReboot { get; init; }
}

public sealed record StateFirewallRuleEntry
{
    public required string Name { get; init; }

    public required int Port { get; init; }

    public required string Direction { get; init; }

    public required string Protocol { get; init; }

    public string? ActionId { get; init; }
}
