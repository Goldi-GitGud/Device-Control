using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace DeviceControl.Core.Ipc;

/// <summary>
/// Reads an operation payload with the same strictness as the envelope.
/// </summary>
/// <remarks>
/// <para>
/// Payloads are untyped on the envelope, so each operation parses its own body. Doing that
/// through <see cref="IpcJson.Options"/> keeps the rules identical to the rest of the wire
/// contract: unknown members, duplicate members, missing <c>required</c> members, comments,
/// trailing commas and deep nesting are all rejected. A misspelled field must fail loudly
/// rather than be silently ignored and read as a default.
/// </para>
/// <para>
/// A failure is a message for the caller, not an exception: the operation handler turns it
/// into <see cref="IpcErrorCode.Malformed"/> so the peer can see what it sent wrong.
/// </para>
/// </remarks>
public static class IpcPayload
{
    /// <summary>
    /// Deserialises <paramref name="payload"/> as <typeparamref name="T"/>.
    /// </summary>
    /// <param name="payload">The envelope payload, or null when the request carried none.</param>
    /// <param name="value">The parsed body on success; null otherwise.</param>
    /// <param name="problem">Why the body was rejected on failure; null on success.</param>
    /// <returns>True when a complete, strict body was read.</returns>
    public static bool TryRead<T>(
        JsonElement? payload,
        [NotNullWhen(true)] out T? value,
        [NotNullWhen(false)] out string? problem)
        where T : class
    {
        value = null;

        if (payload is not { } element)
        {
            problem = "The operation requires a payload.";
            return false;
        }

        try
        {
            value = element.Deserialize<T>(IpcJson.Options);
        }
        catch (JsonException exception)
        {
            problem = "The payload is not valid: " + exception.Message;
            return false;
        }
        catch (NotSupportedException)
        {
            problem = "The payload uses a JSON shape this build does not support.";
            return false;
        }

        if (value is null)
        {
            problem = "The payload must be a JSON object.";
            return false;
        }

        problem = null;
        return true;
    }
}
