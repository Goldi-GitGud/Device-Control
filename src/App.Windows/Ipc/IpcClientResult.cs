using DeviceControl.Core.Ipc;

namespace DeviceControl.App.Windows.Ipc;

public sealed class IpcClientResult
{
    private IpcClientResult(IpcEnvelope? response, IpcClientFailureKind? failure, string? failureMessage)
    {
        Response = response;
        Failure = failure;
        FailureMessage = failureMessage;
    }

    public IpcEnvelope? Response { get; }

    public IpcClientFailureKind? Failure { get; }

    public string? FailureMessage { get; }

    public bool IsAnswered => Response is not null;

    public bool IsSuccess => Response is { Error: null };

    public IpcError? ServiceError => Response?.Error;

    internal static IpcClientResult Answered(IpcEnvelope response) =>
        new(response ?? throw new ArgumentNullException(nameof(response)), null, null);

    internal static IpcClientResult Failed(IpcClientFailureKind kind, string message) =>
        new(null, kind, message);
}
