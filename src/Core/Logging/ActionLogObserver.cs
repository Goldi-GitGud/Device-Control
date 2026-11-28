using DeviceControl.Core.Actions;

namespace DeviceControl.Core.Logging;

/// <summary>
/// Maps dispatcher completion events to structured action log entries.
/// </summary>
/// <remarks>
/// <para>
/// Fields are copied verbatim from <see cref="ActionCompleted"/> and its
/// <see cref="ActionResult"/>: action id, trigger, layer, duration, mechanism, result, message,
/// and detail. The observer adds nothing the dispatcher did not report.
/// </para>
/// <para>
/// Levels follow the plan: success = information, partial = warning, failed = error.
/// A repeat-guard suppression is a rejected duplicate, not a failure, so it is recorded at
/// debug instead of error.
/// </para>
/// </remarks>
public sealed class ActionLogObserver : IActionObserver
{
    /// <summary>The event name written on every action line.</summary>
    public const string EventName = "action";

    private readonly ILogger _logger;

    /// <summary>Creates an observer that writes through <paramref name="logger"/>.</summary>
    public ActionLogObserver(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <inheritdoc />
    public void OnCompleted(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        _logger.Log(CreateEntry(completed));
    }

    /// <summary>The level for one outcome. Suppression is debug, not error.</summary>
    public static LogLevel LevelFor(ActionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Failure == ActionFailureKind.SuppressedByRepeatGuard)
        {
            return LogLevel.Debug;
        }

        return result.Status switch
        {
            ActionStatus.Ok => LogLevel.Information,
            ActionStatus.Partial => LogLevel.Warning,
            _ => LogLevel.Error,
        };
    }

    /// <summary>Projects a completion event to an action log entry.</summary>
    public static LogEntry CreateEntry(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        var result = completed.Result;
        return new LogEntry
        {
            Timestamp = completed.Timestamp,
            Level = LevelFor(result),
            Event = EventName,
            ActionId = completed.ActionId,
            DeviceKey = completed.DeviceKey,
            Trigger = completed.Trigger,
            Layer = completed.Layer.ToString(),
            DurationMs = completed.Duration.TotalMilliseconds,
            Result = result.Status.ToString(),
            Mechanism = result.Mechanism,
            Failure = result.Failure?.ToString(),
            Message = result.Message,
            Detail = result.Detail,
        };
    }
}
