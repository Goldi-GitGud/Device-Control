using System.ComponentModel;
using System.Diagnostics;

namespace DeviceControl.Service.Windows.Actions;

internal sealed record PnputilResult
{
    public required bool Started { get; init; }

    public bool TimedOut { get; init; }

    public required int ExitCode { get; init; }

    public string? Detail { get; init; }
}

internal static class PnputilRunner
{
    internal static readonly string PnputilExecutablePath =
        Path.Combine(Environment.SystemDirectory, "pnputil.exe");

    private const int MaximumDetailLength = 500;

    internal static IReadOnlyList<string> BuildArguments(string instanceId, bool enabled) =>
    [
        enabled ? "/enable-device" : "/disable-device",
        instanceId,
    ];

    internal static async ValueTask<PnputilResult> SetDeviceEnabledAsync(
        string instanceId,
        bool enabled,
        TimeSpan commandTimeout,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        // ArgumentList passes the instance id as one argument, so a node id containing spaces or
        // quote characters can never alter flags.
        var startInfo = new ProcessStartInfo(PnputilExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in BuildArguments(instanceId, enabled))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(commandTimeout);

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                return new PnputilResult
                {
                    Started = false,
                    ExitCode = -1,
                    Detail = "pnputil could not be started",
                };
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            return new PnputilResult
            {
                Started = false,
                ExitCode = -1,
                Detail = "pnputil could not be started: " + exception.Message,
            };
        }

        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);

        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            return new PnputilResult
            {
                Started = true,
                TimedOut = true,
                ExitCode = -1,
                Detail = "pnputil did not finish within "
                    + commandTimeout.TotalSeconds + " seconds",
            };
        }

        var output = await ReadQuietlyAsync(stdout).ConfigureAwait(false);
        var error = await ReadQuietlyAsync(stderr).ConfigureAwait(false);

        return new PnputilResult
        {
            Started = true,
            ExitCode = process.ExitCode,
            Detail = DescribeOutput(process.ExitCode, output, error),
        };
    }

    private static async ValueTask<string> ReadQuietlyAsync(Task<string> read)
    {
        try
        {
            return await read.ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            return string.Empty;
        }
    }

    private static string DescribeOutput(int exitCode, string stdout, string stderr)
    {
        var text = (stdout + "\n" + stderr).Trim();
        if (text.Length == 0)
        {
            return "exit " + exitCode;
        }

        if (text.Length > MaximumDetailLength)
        {
            text = text[..MaximumDetailLength] + "...";
        }

        return "exit " + exitCode + ": " + text;
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // The process may have exited between the timeout and the kill.
        }
    }
}
