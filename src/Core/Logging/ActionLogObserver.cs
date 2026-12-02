using DeviceControl.Core.Actions;

namespace DeviceControl.Core.Logging;

public sealed class ActionLogObserver : IActionObserver
{
    public const string EventName = "action";

    private readonly ILogger _logger;

    public ActionLogObserver(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public void OnCompleted(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        _logger.Log(CreateEntry(completed));
    }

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
