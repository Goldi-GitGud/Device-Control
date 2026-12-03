namespace DeviceControl.App.Windows.Startup;

public sealed record CommandLineOptions(
    string ConfigPath,
    string? Error,
    bool ShutdownRequested,
    bool RestoreRequested = false,
    bool PortableRequested = false)
{
    public static CommandLineOptions Default => new(AppPaths.DefaultConfigPath, null, false);

    public static bool HasPortableFlag(IReadOnlyList<string>? args)
    {
        if (args is null)
        {
            return false;
        }

        for (var index = 0; index < args.Count; index++)
        {
            if (string.Equals(args[index], "--portable", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static CommandLineOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        string? configPath = null;
        string? error = null;
        var shutdown = false;
        var restore = false;
        var portable = false;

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

            if (string.Equals(argument, "--portable", StringComparison.OrdinalIgnoreCase))
            {
                portable = true;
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
            restore && !shutdown,
            portable);
    }
}
