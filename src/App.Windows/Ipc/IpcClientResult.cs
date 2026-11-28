using DeviceControl.Core.Ipc;

namespace DeviceControl.App.Windows.Ipc;

/// <summary>
/// The outcome of one <see cref="IpcClient"/> call: either the service answered, or the link
/// failed and the call produced no answer.
/// </summary>
/// <remarks>
/// <para>
/// <b>"Answered" is not "succeeded".</b> A service that refuses an operation still answered;
/// <see cref="ServiceError"/> then carries its typed refusal. <see cref="Failure"/> is for
/// calls that never reached an answer at all.
/// </para>
/// <para>
/// Exactly one of <see cref="Response"/> and <see cref="Failure"/> is populated.
/// </para>
/// </remarks>
public sealed class IpcClientResult
{
    private IpcClientResult(IpcEnvelope? response, IpcClientFailureKind? failure, string? failureMessage)
    {
        Response = response;
        Failure = failure;
        FailureMessage = failureMessage;
    }

    /// <summary>The service's answer, or null when the call failed.</summary>
    public IpcEnvelope? Response { get; }

    /// <summary>Why the call failed, or null when the service answered.</summary>
    public IpcClientFailureKind? Failure { get; }

    /// <summary>Operator-facing explanation of <see cref="Failure"/>, or null.</summary>
    public string? FailureMessage { get; }

    /// <summary>True when the service answered, whether with a payload or an error.</summary>
    public bool IsAnswered => Response is not null;

    /// <summary>True when the service answered with a payload and no error.</summary>
    public bool IsSuccess => Response is { Error: null };

    /// <summary>The service's typed refusal, or null when it succeeded or never answered.</summary>
    public IpcError? ServiceError => Response?.Error;

    internal static IpcClientResult Answered(IpcEnvelope response) =>
        new(response ?? throw new ArgumentNullException(nameof(response)), null, null);

    internal static IpcClientResult Failed(IpcClientFailureKind kind, string message) =>
        new(null, kind, message);
}
