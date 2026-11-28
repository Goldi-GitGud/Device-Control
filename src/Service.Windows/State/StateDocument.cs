using System.Text.Json.Serialization;

namespace DeviceControl.Service.Windows.State;

/// <summary>
/// The whole contents of <c>state.json</c>: everything the app changed and what it was before.
/// </summary>
/// <remarks>
/// <para>
/// Field names, semantics and validation rules are fixed by <c>docs/state-schema.md</c> and
/// decision 9 in <c>TASKS.md</c>. Changing this shape needs a new
/// <see cref="StateSchema.Version"/> and a decision, because an older build must keep working
/// after a newer one has written the file.
/// </para>
/// <para>
/// <see cref="WrittenAtUtc"/> is stamped by <see cref="StateStore"/> on every save; callers
/// supply only the entries and <see cref="AppInstanceId"/>. Any offset other than zero is
/// treated as corruption, because a local time in this field has no meaning across a reboot.
/// </para>
/// </remarks>
public sealed record StateDocument
{
    /// <summary>Schema version written to the file; always <see cref="StateSchema.Version"/>.</summary>
    public int SchemaVersion { get; init; } = StateSchema.Version;

    /// <summary>UTC time of the last write.</summary>
    /// <remarks>Required: a document without it was not written by this build.</remarks>
    public required DateTimeOffset WrittenAtUtc { get; init; }

    /// <summary>The app session that requested the recorded changes, or <see cref="Guid.Empty"/>.</summary>
    public required Guid AppInstanceId { get; init; }

    /// <summary>Devices disabled at the OS level (L2), with their prior enabled state.</summary>
    public IReadOnlyList<StateDeviceEntry> Devices { get; init; } = [];

    /// <summary>Mechanism states changed outside the device layer (L1), with their prior state.</summary>
    public IReadOnlyList<StateMechanismEntry> Mechanisms { get; init; } = [];

    /// <summary>
    /// Firewall rules created by the app. Reserved: while the post-v1 port action is off this
    /// build never writes an entry, but it still honours one it reads.
    /// </summary>
    public IReadOnlyList<StateFirewallRuleEntry> FirewallRules { get; init; } = [];

    /// <summary>True when there is nothing to restore.</summary>
    /// <remarks>An empty document is not written; the store deletes the file instead.</remarks>
    [JsonIgnore]
    public bool IsEmpty =>
        Devices.Count == 0 && Mechanisms.Count == 0 && FirewallRules.Count == 0;

    /// <summary>Nothing to restore.</summary>
    public static StateDocument Empty { get; } = new()
    {
        // Both fields are stamped by the store before a write; they are required so a document
        // missing them cannot be loaded, not because these placeholder values mean anything.
        WrittenAtUtc = DateTimeOffset.UnixEpoch,
        AppInstanceId = Guid.Empty,
    };
}

/// <summary>
/// One device disabled at the OS level, together with the state to put back.
/// </summary>
/// <remarks>
/// <see cref="InstanceId"/> is the only OS-specific value in the file and the only thing an L2
/// restore can act on. <see cref="DeviceClass"/> is also the restorer registry key.
/// </remarks>
public sealed record StateDeviceEntry
{
    /// <summary>OS device instance id, for example <c>USB\VID_046D&amp;PID_085E\7&amp;2b0f8a1c&amp;0&amp;0000</c>.</summary>
    public required string InstanceId { get; init; }

    /// <summary>Device class key; see <see cref="StateVocabulary.DeviceClasses"/>.</summary>
    public required string DeviceClass { get; init; }

    /// <summary>True when the device was enabled before the app disabled it.</summary>
    public required bool PriorEnabled { get; init; }

    /// <summary>Semantic action id for logs and notices, for example <c>camera.off</c>.</summary>
    public string? ActionId { get; init; }
}

/// <summary>
/// One mechanism state changed outside the device layer, together with the state to put back.
/// </summary>
public sealed record StateMechanismEntry
{
    /// <summary>Mechanism key; see <see cref="StateVocabulary.Mechanisms"/>.</summary>
    public required string Mechanism { get; init; }

    /// <summary>
    /// Prior state: <c>on</c>/<c>off</c> for radios and features, <c>muted</c>/<c>unmuted</c>
    /// for an endpoint. Kept as a string so a state this build does not know is reported as
    /// skipped rather than deleted.
    /// </summary>
    public required string PriorState { get; init; }

    /// <summary>Semantic action id for logs and notices.</summary>
    public string? ActionId { get; init; }
}

/// <summary>
/// One firewall rule created by the app. Reserved for the post-v1 port action.
/// </summary>
public sealed record StateFirewallRuleEntry
{
    /// <summary>Rule name created by the app.</summary>
    public required string Name { get; init; }

    /// <summary>Port the rule covers, 1-65535.</summary>
    public required int Port { get; init; }

    /// <summary><see cref="StateVocabulary.In"/> or <see cref="StateVocabulary.Out"/>.</summary>
    public required string Direction { get; init; }

    /// <summary><see cref="StateVocabulary.Tcp"/> or <see cref="StateVocabulary.Udp"/>.</summary>
    public required string Protocol { get; init; }

    /// <summary>Semantic action id for logs and notices.</summary>
    public string? ActionId { get; init; }
}
