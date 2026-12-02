using DeviceControl.Core.Actions;

namespace DeviceControl.Service.Windows.Actions;

public sealed record ActionCommand
{
    public required string ActionId { get; init; }

    public required string Trigger { get; init; }

    public required string Caller { get; init; }
}

public sealed record ActionCommandOutcome
{
    public required string Mechanism { get; init; }

    public required ActionHandlerResult Result { get; init; }
}
