using System.Diagnostics;
using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows.Actions.Launch;

public sealed class LaunchActionHandler : IActionHandler
{
    public const string MechanismName = "launch";

    public static readonly TimeSpan DefaultUncPreflightTimeout = TimeSpan.FromSeconds(2);

    private static readonly string[] RejectedScriptExtensions = { ".bat", ".cmd" };

    private readonly string target;
    private readonly IReadOnlyList<string> arguments;
    private readonly IProcessLauncher launcher;
    private readonly Func<string, bool, bool> targetExistsProbe;
    private readonly TimeSpan uncPreflightTimeout;

    public LaunchActionHandler(string? target, IReadOnlyList<string>? arguments, IProcessLauncher? launcher = null)
        : this(target, arguments, launcher, targetExistsProbe: null, uncPreflightTimeout: null)
    {
    }

    internal LaunchActionHandler(
        string? target,
        IReadOnlyList<string>? arguments,
        IProcessLauncher? launcher,
        Func<string, bool, bool>? targetExistsProbe,
        TimeSpan? uncPreflightTimeout = null)
    {
        this.target = target ?? string.Empty;
        this.arguments = arguments is null ? Array.Empty<string>() : arguments.ToArray();
        this.launcher = launcher ?? new ProcessLauncher();
        this.targetExistsProbe = targetExistsProbe ?? TargetExists;
        var resolvedTimeout = uncPreflightTimeout ?? DefaultUncPreflightTimeout;
        if (resolvedTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(uncPreflightTimeout),
                resolvedTimeout,
                "UNC preflight timeout must be greater than zero.");
        }

        this.uncPreflightTimeout = resolvedTimeout;
    }

    public string Mechanism => MechanismName;

    public async ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(target))
        {
            return ActionHandlerResult.Failed(
                $"Launch action '{context.ActionId}' has no executable configured.",
                "Set $.actions[].executable to an absolute path.");
        }

        if (!ActionTargetPath.IsFullyQualifiedFile(target))
        {
            return ActionHandlerResult.Failed(
                $"Launch target must be a fully qualified absolute path to a file: '{target}'.",
                "Set $.actions[].executable to a fully qualified path. Relative, drive-relative, "
                    + "device, and directory paths are rejected because the application working "
                    + "directory is not controlled.");
        }

        if (!ActionTargetPath.TryNormalize(target, out var normalizedTarget, out var fileName, out var ambiguous))
        {
            return ActionHandlerResult.Failed(
                ambiguous
                    ? $"Launch target '{target}' has an ambiguous file name after Windows path normalisation."
                    : $"Launch target '{target}' could not be resolved to a file path.",
                "Set $.actions[].executable to a fully qualified file path without trailing dots or spaces.");
        }

        // Classify the name Windows will actually resolve, not the configured string: Windows
        // strips trailing dots and spaces, so "evil.bat." would otherwise look like a document
        // and be handed to ShellExecute, which runs it through cmd.exe.
        var extension = Path.GetExtension(fileName);
        if (IsRejectedScriptExtension(extension))
        {
            return ActionHandlerResult.Failed(
                $"Launch target '{target}' is a {extension.ToLowerInvariant()} script; shell batch scripts are out of scope in this build.",
                "Only .exe targets, .ps1 scripts, and documents or folders opened by the shell are supported.");
        }

        var isExecutable = string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase);
        var isPowerShellScript = string.Equals(extension, ".ps1", StringComparison.OrdinalIgnoreCase);

        if (isPowerShellScript && !string.Equals(Path.GetFileName(target), fileName, StringComparison.Ordinal))
        {
            return ActionHandlerResult.Failed(
                $"Launch target '{target}' is a PowerShell script with an ambiguous file name after Windows path normalisation.",
                "Set $.actions[].executable to a fully qualified .ps1 path without trailing dots or spaces.");
        }

        var requiresFile = isExecutable || isPowerShellScript;
        bool exists;
        if (IsUncPath(normalizedTarget))
        {
            try
            {
                exists = await Task.Run(
                        () => targetExistsProbe(normalizedTarget, requiresFile),
                        CancellationToken.None)
                    .WaitAsync(uncPreflightTimeout, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return ActionHandlerResult.Failed(
                    $"Launch target timed out on network share: '{target}'.",
                    $"Network share did not respond within {(int)Math.Ceiling(uncPreflightTimeout.TotalSeconds)} s.");
            }
        }
        else
        {
            exists = targetExistsProbe(normalizedTarget, requiresFile);
        }

        if (!exists)
        {
            var notFoundMessage = isExecutable
                ? $"Executable not found: '{target}'."
                : isPowerShellScript
                    ? $"PowerShell script not found: '{target}'."
                    : $"Launch target not found: '{target}'.";

            return ActionHandlerResult.Failed(
                notFoundMessage,
                "The configured path does not exist at invocation time.");
        }

        if (!requiresFile && arguments.Count > 0)
        {
            return ActionHandlerResult.Failed(
                $"Arguments are not supported when '{target}' is opened by the shell; only .exe and .ps1 targets accept arguments.",
                "Remove $.actions[].arguments or point the action at an .exe or .ps1 file.");
        }

        var startInfo = BuildStartInfo(normalizedTarget, isExecutable, isPowerShellScript);

        cancellationToken.ThrowIfCancellationRequested();

        ProcessLaunchResult launch;
        try
        {
            launch = launcher.Start(startInfo);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ActionHandlerResult.Failed(
                $"The launch failed: {exception.Message}",
                exception.GetType().Name + ": " + exception.Message);
        }

        if (!launch.Accepted)
        {
            return ActionHandlerResult.Failed(
                launch.FailureMessage ?? $"The launch failed for '{normalizedTarget}'.",
                launch.FailureDetail);
        }

        if (launch.ProcessId is int processId)
        {
            return ActionHandlerResult.Ok(
                $"process {processId} started ({fileName})",
                $"Launched {fileName} (pid {processId}).");
        }

        return ActionHandlerResult.Ok(
            $"shell accepted {normalizedTarget}",
            $"Opened {normalizedTarget} with the default handler.");
    }

    private ProcessStartInfo BuildStartInfo(string normalizedTarget, bool isExecutable, bool isPowerShellScript)
    {
        var isDirectProcess = isExecutable || isPowerShellScript;
        var startInfo = new ProcessStartInfo
        {
            // Pin System32 WindowsPowerShell for .ps1 rather than resolving powershell.exe from PATH.
            FileName = isPowerShellScript
                ? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")
                : normalizedTarget,

            // Direct executables and .ps1 scripts must not go through the shell; a document or
            // folder must, because only the shell knows the registered default handler.
            UseShellExecute = !isDirectProcess,
        };

        if (isDirectProcess)
        {
            // Otherwise the child inherits the tray's working directory, which is System32 when
            // the app starts from the Run key; a portable app then cannot find its data or models.
            startInfo.WorkingDirectory = Path.GetDirectoryName(normalizedTarget) ?? string.Empty;

            if (isPowerShellScript)
            {
                // Keep the PowerShell console window visible when running user-configured scripts.
                startInfo.CreateNoWindow = false;
                startInfo.ArgumentList.Add("-NoProfile");
                startInfo.ArgumentList.Add("-ExecutionPolicy");
                startInfo.ArgumentList.Add("Bypass");
                startInfo.ArgumentList.Add("-File");
                startInfo.ArgumentList.Add(normalizedTarget);
            }

            // ArgumentList escapes each entry itself. Never assign StartInfo.Arguments.
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
        }

        // Document and folder targets deliberately keep the platform default working directory:
        // setting it would change the associated application's own base directory and can break
        // the shell's association lookup.
        return startInfo;
    }

    private static bool IsUncPath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal);

    private static bool IsRejectedScriptExtension(string extension) =>
        RejectedScriptExtensions.Any(candidate => string.Equals(candidate, extension, StringComparison.OrdinalIgnoreCase));

    private static bool TargetExists(string path, bool requireFile)
    {
        try
        {
            return requireFile
                ? File.Exists(path)
                : File.Exists(path) || Directory.Exists(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }
}
