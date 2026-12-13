using System.IO.Pipes;
using System.Text;
using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows.Startup;

internal static class AppCommandPipe
{
    public const int MaxActionLength = 128;
    public const int MaxResponseBytes = 512;
    public const int MaxConcurrentClients = 4;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    internal readonly record struct CommandOutcome(int ExitCode, string Message);

    internal static bool IsValidActionId(string? actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId))
        {
            return false;
        }

        var trimmed = actionId.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxActionLength)
        {
            return false;
        }

        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                return false;
            }
        }

        return true;
    }

    internal static CommandOutcome ParseResponse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return new CommandOutcome(2, "No response received from Device Control.");
        }

        var separator = line.IndexOf('|');
        var statusToken = separator >= 0 ? line[..separator] : line;
        var detail = separator >= 0 ? line[(separator + 1)..].Trim() : string.Empty;

        if (string.Equals(statusToken, "OK", StringComparison.Ordinal))
        {
            return new CommandOutcome(0, string.IsNullOrWhiteSpace(detail) ? "OK" : detail);
        }

        if (string.Equals(statusToken, "PARTIAL", StringComparison.Ordinal)
            || string.Equals(statusToken, "FAILED", StringComparison.Ordinal))
        {
            return new CommandOutcome(1, string.IsNullOrWhiteSpace(detail) ? statusToken : detail);
        }

        return new CommandOutcome(1, line.Trim());
    }

    public static async Task<CommandOutcome> SendAsync(
        string pipeName,
        string actionId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            return new CommandOutcome(2, "Command pipe name is not specified.");
        }

        if (!IsValidActionId(actionId))
        {
            return new CommandOutcome(1, "Action id is not valid.");
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(timeout);

        try
        {
            await using var client = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            var connectTimeoutMs = (int)Math.Clamp(timeout.TotalMilliseconds, 100, int.MaxValue);
            await client.ConnectAsync(connectTimeoutMs, budget.Token).ConfigureAwait(false);

            var payload = Utf8NoBom.GetBytes(actionId.Trim() + "\n");
            await client.WriteAsync(payload, budget.Token).ConfigureAwait(false);
            await client.FlushAsync(budget.Token).ConfigureAwait(false);

            var response = await ReadBoundedLineAsync(client, MaxResponseBytes, budget.Token).ConfigureAwait(false);
            return ParseResponse(response);
        }
        catch (TimeoutException)
        {
            return new CommandOutcome(2, "Device Control tray app is not running or did not respond.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new CommandOutcome(2, "Device Control tray app is not running or timed out.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new CommandOutcome(2, "Could not reach Device Control tray app: " + ex.Message);
        }
    }

    private static async Task<string?> ReadBoundedLineAsync(
        Stream stream,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[maxBytes];
        var count = 0;
        var oneByte = new byte[1];

        while (count < maxBytes)
        {
            var read = await stream.ReadAsync(oneByte.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            var b = oneByte[0];
            if (b == (byte)'\n')
            {
                break;
            }

            if (b != (byte)'\r')
            {
                buffer[count++] = b;
            }
        }

        return count == 0 ? null : Utf8NoBom.GetString(buffer, 0, count);
    }

    internal sealed class Server : IDisposable
    {
        private readonly string pipeName;
        private readonly Func<string, CancellationToken, Task<ActionResult>> handler;
        private readonly SemaphoreSlim slots = new(MaxConcurrentClients, MaxConcurrentClients);
        private readonly CancellationTokenSource stop = new();
        private readonly Task acceptLoop;
        private int disposed;

        public Server(string pipeName, Func<string, CancellationToken, Task<ActionResult>> handler)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
            this.pipeName = pipeName;
            this.handler = handler ?? throw new ArgumentNullException(nameof(handler));
            acceptLoop = Task.Run(() => RunAcceptLoopAsync(stop.Token));
        }

        private async Task RunAcceptLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await slots.WaitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                NamedPipeServerStream? server = null;
                try
                {
                    server = new NamedPipeServerStream(
                        pipeName,
                        PipeDirection.InOut,
                        MaxConcurrentClients,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                    var accepted = server;
                    server = null;
                    _ = Task.Run(() => HandleClientAsync(accepted, token), CancellationToken.None);
                }
                catch (OperationCanceledException)
                {
                    server?.Dispose();
                    slots.Release();
                    break;
                }
                catch (Exception)
                {
                    server?.Dispose();
                    slots.Release();
                    try
                    {
                        await Task.Delay(50, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }

        private async Task HandleClientAsync(NamedPipeServerStream stream, CancellationToken token)
        {
            try
            {
                await using (stream)
                {
                    var rawAction = await ReadBoundedLineAsync(stream, MaxResponseBytes, token).ConfigureAwait(false);
                    string line;
                    if (!IsValidActionId(rawAction))
                    {
                        line = "FAILED|Invalid action id.";
                    }
                    else
                    {
                        try
                        {
                            var result = await handler(rawAction!.Trim(), token).ConfigureAwait(false);
                            line = FormatResponse(result);
                        }
                        catch (OperationCanceledException)
                        {
                            line = "FAILED|Shutting down.";
                        }
                        catch (Exception ex)
                        {
                            line = "FAILED|" + SanitizeSingleLine(ex.Message);
                        }
                    }

                    var bytes = Utf8NoBom.GetBytes(line + "\n");
                    await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                    await stream.FlushAsync(token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // Broken client pipe is ignored cleanly.
            }
            finally
            {
                try
                {
                    slots.Release();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        private static string FormatResponse(ActionResult result)
        {
            var prefix = result.Status switch
            {
                ActionStatus.Ok => "OK",
                ActionStatus.Partial => "PARTIAL",
                _ => "FAILED",
            };

            var detail = !string.IsNullOrWhiteSpace(result.Message)
                ? result.Message
                : result.VerifiedState;
            return string.IsNullOrWhiteSpace(detail)
                ? prefix + "|"
                : prefix + "|" + SanitizeSingleLine(detail);
        }

        private static string SanitizeSingleLine(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            var cleaned = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return cleaned.Length <= 300 ? cleaned : cleaned[..300];
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            stop.Cancel();
            var acceptExited = false;
            try
            {
                acceptExited = acceptLoop.Wait(TimeSpan.FromSeconds(1));
            }
            catch (Exception)
            {
            }

            if (acceptExited)
            {
                slots.Dispose();
                stop.Dispose();
            }
        }
    }
}
