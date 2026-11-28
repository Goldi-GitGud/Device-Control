using System.Collections.ObjectModel;
using System.Globalization;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Status;

/// <summary>
/// Thread-safe <see cref="IActionObserver"/> that tracks verified device-family states strictly
/// from post-action readback, never from requested intent.
/// </summary>
public sealed class ActionStatusTracker : IActionObserver
{
    private readonly object _gate = new();
    private readonly Dictionary<ConfigDeviceKind, DeviceFamilyStatus> _families;
    private ActionStatusSnapshot _snapshot;

    /// <summary>Initializes a tracker with all five v1 device families set to <see cref="VerifiedActionState.Unknown"/>.</summary>
    public ActionStatusTracker()
    {
        _families = new Dictionary<ConfigDeviceKind, DeviceFamilyStatus>(ActionStatusSnapshot.V1Families.Count);
        foreach (var family in ActionStatusSnapshot.V1Families)
        {
            _families[family] = DeviceFamilyStatus.Unknown(family);
        }

        _snapshot = ActionStatusSnapshot.Empty;
    }

    /// <summary>
    /// Raised after a non-suppressed action completion updates the snapshot.
    /// Invoked outside the internal lock so subscribers may safely read the tracker.
    /// </summary>
    public event Action<ActionStatusSnapshot>? Changed;

    /// <summary>Returns the current immutable status snapshot.</summary>
    public ActionStatusSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return _snapshot;
        }
    }

    /// <summary>Returns the current verified status for <paramref name="family"/>.</summary>
    public DeviceFamilyStatus GetFamily(ConfigDeviceKind family)
    {
        lock (_gate)
        {
            if (!_families.TryGetValue(family, out var status))
            {
                throw new ArgumentOutOfRangeException(nameof(family), family, "Unsupported device family.");
            }

            return status;
        }
    }

    /// <inheritdoc />
    public void OnCompleted(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        if (completed.Result.Failure == ActionFailureKind.SuppressedByRepeatGuard)
        {
            return;
        }

        ActionStatusSnapshot updatedSnapshot;
        lock (_gate)
        {
            var lastCompletion = completed;
            var lastPanic = _snapshot.LastPanic;

            if (ConfigActionCatalog.TryParseDeviceAction(completed.ActionId, out var family, out _))
            {
                var result = completed.Result;
                _families[family] = new DeviceFamilyStatus(
                    Family: family,
                    State: DeriveState(result),
                    LastActionId: completed.ActionId,
                    LastStatus: result.Status,
                    Mechanism: result.Mechanism,
                    VerifiedState: result.VerifiedState,
                    Message: result.Message,
                    Detail: result.Detail,
                    LastDuration: completed.Duration,
                    UpdatedAt: completed.Timestamp);

                var copy = new Dictionary<ConfigDeviceKind, DeviceFamilyStatus>(_families);
                _snapshot = new ActionStatusSnapshot(
                    new ReadOnlyDictionary<ConfigDeviceKind, DeviceFamilyStatus>(copy),
                    lastCompletion,
                    lastPanic);
            }
            else
            {
                if (string.Equals(completed.ActionId, ConfigActionCatalog.PanicAll, StringComparison.Ordinal))
                {
                    lastPanic = completed;
                }

                _snapshot = _snapshot with
                {
                    LastCompletion = lastCompletion,
                    LastPanic = lastPanic,
                };
            }

            updatedSnapshot = _snapshot;
        }

        Changed?.Invoke(updatedSnapshot);
    }

    /// <summary>
    /// Synchronizes family states after a recovery restore pass. Only a fully completed restore
    /// transitions <see cref="VerifiedActionState.Off"/> families back to <see cref="VerifiedActionState.On"/>
    /// and clears <see cref="ActionStatus.Failed"/>/<see cref="ActionStatus.Partial"/> statuses.
    /// </summary>
    public void RecordRestoreCompleted(
        bool completedFully,
        string? message = null,
        DateTimeOffset? timestamp = null)
    {
        if (!completedFully)
        {
            return;
        }

        var effectiveTimestamp = timestamp ?? DateTimeOffset.UtcNow;
        ActionStatusSnapshot? updatedSnapshot = null;

        lock (_gate)
        {
            var anyChanged = false;
            foreach (var family in ActionStatusSnapshot.V1Families)
            {
                var current = _families[family];
                if (current.State == VerifiedActionState.Off)
                {
                    _families[family] = current with
                    {
                        State = VerifiedActionState.On,
                        LastActionId = ConfigActionCatalog.PanicRestore,
                        LastStatus = ActionStatus.Ok,
                        Mechanism = "recovery-restore",
                        VerifiedState = "restored",
                        Message = message,
                        Detail = null,
                        UpdatedAt = effectiveTimestamp,
                    };
                    anyChanged = true;
                }
                else if (current.LastStatus is ActionStatus.Failed or ActionStatus.Partial)
                {
                    _families[family] = current with
                    {
                        LastStatus = ActionStatus.Ok,
                        Message = message,
                        Detail = null,
                        UpdatedAt = effectiveTimestamp,
                    };
                    anyChanged = true;
                }
            }

            if (anyChanged)
            {
                var copy = new Dictionary<ConfigDeviceKind, DeviceFamilyStatus>(_families);
                _snapshot = _snapshot with
                {
                    Families = new ReadOnlyDictionary<ConfigDeviceKind, DeviceFamilyStatus>(copy),
                };
                updatedSnapshot = _snapshot;
            }
        }

        if (updatedSnapshot is not null)
        {
            Changed?.Invoke(updatedSnapshot);
        }
    }

    /// <summary>
    /// Derives <see cref="VerifiedActionState"/> strictly from outcome status and readback text.
    /// Failed, partial, or contract-violating results never produce <see cref="VerifiedActionState.Off"/>.
    /// </summary>
    internal static VerifiedActionState DeriveState(ActionResult result)
    {
        var parsed = ParseVerifiedLabel(result.VerifiedState);

        if (result.Status != ActionStatus.Ok || result.Failure is not null)
        {
            return parsed == VerifiedActionState.On
                ? VerifiedActionState.On
                : VerifiedActionState.Unknown;
        }

        return parsed;
    }

    internal static VerifiedActionState ParseVerifiedLabel(string? verifiedState)
    {
        if (string.IsNullOrWhiteSpace(verifiedState))
        {
            return VerifiedActionState.Unknown;
        }

        var normalized = verifiedState.Trim();
        if (normalized.Equals("muted", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("off", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("disabled", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("0 on", StringComparison.OrdinalIgnoreCase))
        {
            return VerifiedActionState.Off;
        }

        if (normalized.Equals("unmuted", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("on", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("enabled", StringComparison.OrdinalIgnoreCase))
        {
            return VerifiedActionState.On;
        }

        var spaceIndex = normalized.IndexOf(' ');
        if (spaceIndex > 0 && spaceIndex < normalized.Length - 1)
        {
            var countSpan = normalized.AsSpan(0, spaceIndex);
            var labelSpan = normalized.AsSpan(spaceIndex + 1).Trim();

            if (int.TryParse(countSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0)
            {
                if (labelSpan.Equals("disabled", StringComparison.OrdinalIgnoreCase)
                    || labelSpan.Equals("muted", StringComparison.OrdinalIgnoreCase))
                {
                    return VerifiedActionState.Off;
                }

                if (labelSpan.Equals("enabled", StringComparison.OrdinalIgnoreCase)
                    || labelSpan.Equals("unmuted", StringComparison.OrdinalIgnoreCase)
                    || labelSpan.Equals("on", StringComparison.OrdinalIgnoreCase))
                {
                    return VerifiedActionState.On;
                }
            }
        }

        if (TryParseFractionLabel(normalized, out var fractionState))
        {
            return fractionState;
        }

        return VerifiedActionState.Unknown;
    }

    private static bool TryParseFractionLabel(string normalized, out VerifiedActionState state)
    {
        state = VerifiedActionState.Unknown;

        // Matches strict homogeneous forms produced by MicActionHandler and BluetoothActionHandler:
        //   "<stateWord> <ok>/<total>"                (e.g. "off 1/1", "on 2/2")
        //   "<stateWord> <ok>/<total> <unit>"         (e.g. "muted 1/1 endpoint(s)", "unmuted 2/2 endpoint(s)")
        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length is < 2 or > 3)
        {
            return false;
        }

        if (tokens.Length == 3 && tokens[2].AsSpan().IndexOfAny(',', ';') >= 0)
        {
            return false;
        }

        var slashIndex = tokens[1].IndexOf('/');
        if (slashIndex <= 0 || slashIndex >= tokens[1].Length - 1)
        {
            return false;
        }

        var okSpan = tokens[1].AsSpan(0, slashIndex);
        var totalSpan = tokens[1].AsSpan(slashIndex + 1);
        if (!int.TryParse(okSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var okCount)
            || !int.TryParse(totalSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var totalCount)
            || okCount <= 0
            || totalCount <= 0
            || okCount != totalCount)
        {
            return false;
        }

        var stateWord = tokens[0];
        if (stateWord.Equals("muted", StringComparison.OrdinalIgnoreCase)
            || stateWord.Equals("off", StringComparison.OrdinalIgnoreCase)
            || stateWord.Equals("disabled", StringComparison.OrdinalIgnoreCase))
        {
            state = VerifiedActionState.Off;
            return true;
        }

        if (stateWord.Equals("unmuted", StringComparison.OrdinalIgnoreCase)
            || stateWord.Equals("on", StringComparison.OrdinalIgnoreCase)
            || stateWord.Equals("enabled", StringComparison.OrdinalIgnoreCase))
        {
            state = VerifiedActionState.On;
            return true;
        }

        return false;
    }
}
