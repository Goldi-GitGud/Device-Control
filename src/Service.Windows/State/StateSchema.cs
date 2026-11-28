namespace DeviceControl.Service.Windows.State;

/// <summary>
/// Constants of the frozen state-file contract (`docs/state-schema.md`).
/// </summary>
/// <remarks>
/// The document is the record of what the app changed and what it was before, so the service
/// can undo it after the app is gone. It is not a cache of the current UI state.
/// </remarks>
public static class StateSchema
{
    /// <summary>The only schema version this build reads or writes.</summary>
    public const int Version = 1;

    /// <summary>Suffix of the in-flight file used by the atomic write.</summary>
    public const string TemporaryExtension = ".tmp";

    /// <summary>Prefix of a quarantined file, followed by a UTC stamp.</summary>
    public const string QuarantinePrefix = "state.corrupt-";
}
