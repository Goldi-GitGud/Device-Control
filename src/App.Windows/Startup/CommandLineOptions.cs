namespace DeviceControl.App.Windows.Startup;

/// <summary>
/// Parsed command line. <c>--config &lt;path&gt;</c>, <c>--shutdown</c> and <c>--restore</c> are
/// understood; anything else is ignored so Explorer's autostart command stays valid.
/// </summary>
/// <remarks>
/// <c>--shutdown</c> and <c>--restore</c> are one-shot commands that never create a tray. When
/// both are present, shutdown wins: stopping the app is the more immediate request, and the app
/// performs its own clean-exit restore on the way out.
/// </remarks>
public sealed record CommandLineOptions(
    string ConfigPath,
    string? Error,
    bool ShutdownRequested,
    bool RestoreRequested = false)
{
    /// <summary>Short form used at startup when only the config path matters.</summary>
    public static CommandLineOptions Default => new(AppPaths.DefaultConfigPath, null, false);

    /// <summary>
    /// Parses <paramref name="args"/>. A malformed <c>--config</c> produces
    /// <see cref="Error"/> and falls back to <see cref="AppPaths.DefaultConfigPath"/>.
    /// </summary>
    public static CommandLineOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        string? configPath = null;
        string? error = null;
        var shutdown = false;
        var restore = false;

        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];
            if (string.Equals(argument, "--config", StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Count)
                {
                    error = "--config requires a file path";
                    break;
                }

                var value = args[++index];
                if (string.IsNullOrWhiteSpace(value))
                {
                    error = "--config requires a non-empty file path";
                    break;
                }

                configPath = value;
                continue;
            }

            if (argument.StartsWith("--config=", StringComparison.OrdinalIgnoreCase))
            {
                var value = argument["--config=".Length..];
                if (string.IsNullOrWhiteSpace(value))
                {
                    error = "--config requires a non-empty file path";
                    break;
                }

                configPath = value;
                continue;
            }

            if (string.Equals(argument, "--shutdown", StringComparison.OrdinalIgnoreCase))
            {
                shutdown = true;
                continue;
            }

            if (string.Equals(argument, "--restore", StringComparison.OrdinalIgnoreCase))
            {
                restore = true;
            }
        }

        return new CommandLineOptions(
            configPath ?? AppPaths.DefaultConfigPath,
            error,
            shutdown,
            restore && !shutdown);
    }
}
