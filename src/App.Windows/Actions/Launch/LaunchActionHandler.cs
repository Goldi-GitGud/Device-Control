using System.Diagnostics;
using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows.Actions.Launch;

/// <summary>
/// Launches one configured target: an <c>.exe</c> with an argument list, a <c>.ps1</c> script
/// hosted by pinned <c>powershell.exe</c>, or a document or directory opened by the shell.
/// </summary>
/// <remarks>
/// <para>
/// Executables are started with <see cref="ProcessStartInfo.UseShellExecute"/> set to false and
/// every argument added to <see cref="ProcessStartInfo.ArgumentList"/>. No command-line string is
/// ever built, so spaces, quotes, ampersands, and percent signs reach the child verbatim.
/// </para>
/// <para>
/// PowerShell scripts (<c>.ps1</c>) are started via the pinned System32
/// <c>WindowsPowerShell\v1.0\powershell.exe</c> host with
/// <see cref="ProcessStartInfo.UseShellExecute"/> set to false,
/// <see cref="ProcessStartInfo.CreateNoWindow"/> set to false (visible console), the working
/// directory set to the script directory, and <see cref="ProcessStartInfo.ArgumentList"/>
/// populated verbatim (<c>-NoProfile</c>, <c>-ExecutionPolicy</c>, <c>Bypass</c>, <c>-File</c>,
/// the script path, and any configured arguments). Shell batch scripts (<c>.bat</c>, <c>.cmd</c>)
/// remain rejected.
/// </para>
/// <para>
/// Documents and directories are opened by the shell with <see cref="ProcessStartInfo.UseShellExecute"/>
/// set to true and no arguments. A document target with arguments is rejected instead of being
/// silently launched without them.
/// </para>
/// <para>
/// <b>Readback:</b> for an executable or <c>.ps1</c> script, the verified state is the process id
/// that <see cref="Process.Start(ProcessStartInfo)"/> returned: <c>process 1234 started (tool.exe)</c>.
/// The shell often returns no process handle; in that case the verified state is only
/// <c>shell accepted &lt;path&gt;</c>. That is deliberately weaker: it records that the shell
/// accepted the request, not that the target window appeared.
/// </para>
/// </remarks>
public sealed class LaunchActionHandler : IActionHandler
{
    /// <summary>The stable mechanism label reported to the dispatcher.</summary>
    public const string MechanismName = "launch";

    private static readonly string[] RejectedScriptExtensions = { ".bat", ".cmd" };

    private readonly string target;
    private readonly IReadOnlyList<string> arguments;
    private readonly IProcessLauncher launcher;

    /// <summary>
    /// Creates a handler for one launch target.
    /// </summary>
    /// <param name="target">Absolute path to an executable, <c>.ps1</c> script, document, or directory.</param>
    /// <param name="arguments">Arguments for an <c>.exe</c> or <c>.ps1</c> target; null means none.</param>
    /// <param name="launcher">Process launcher seam; the default starts real processes.</param>
    public LaunchActionHandler(string? target, IReadOnlyList<string>? arguments, IProcessLauncher? launcher = null)
    {
        this.target = target ?? string.Empty;
        this.arguments = arguments is null ? Array.Empty<string>() : arguments.ToArray();
        this.launcher = launcher ?? new ProcessLauncher();
    }

    /// <inheritdoc />
    public string Mechanism => MechanismName;

    /// <inheritdoc />
    public ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(target))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"Launch action '{context.ActionId}' has no executable configured.",
                "Set $.actions[].executable to an absolute path."));
        }

        if (!ActionTargetPath.IsFullyQualifiedFile(target))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"Launch target must be a fully qualified absolute path to a file: '{target}'.",
                "Set $.actions[].executable to a fully qualified path. Relative, drive-relative, "
                    + "device, and directory paths are rejected because the application working "
                    + "directory is not controlled."));
        }

        if (!ActionTargetPath.TryNormalize(target, out var normalizedTarget, out var fileName, out var ambiguous))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                ambiguous
                    ? $"Launch target '{target}' has an ambiguous file name after Windows path normalisation."
                    : $"Launch target '{target}' could not be resolved to a file path.",
                "Set $.actions[].executable to a fully qualified file path without trailing dots or spaces."));
        }

        // Classify the name Windows will actually resolve, not the configured string: Windows
        // strips trailing dots and spaces, so "evil.bat." would otherwise look like a document
        // and be handed to ShellExecute, which runs it through cmd.exe.
        var extension = Path.GetExtension(fileName);
        if (IsRejectedScriptExtension(extension))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"Launch target '{target}' is a {extension.ToLowerInvariant()} script; shell batch scripts are out of scope in this build.",
                "Only .exe targets, .ps1 scripts, and documents or folders opened by the shell are supported."));
        }

        var isExecutable = string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase);
        var isPowerShellScript = string.Equals(extension, ".ps1", StringComparison.OrdinalIgnoreCase);

        if (isPowerShellScript && !string.Equals(Path.GetFileName(target), fileName, StringComparison.Ordinal))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"Launch target '{target}' is a PowerShell script with an ambiguous file name after Windows path normalisation.",
                "Set $.actions[].executable to a fully qualified .ps1 path without trailing dots or spaces."));
        }

        var requiresFile = isExecutable || isPowerShellScript;
        if (!TargetExists(normalizedTarget, requiresFile))
        {
            var notFoundMessage = isExecutable
                ? $"Executable not found: '{target}'."
                : isPowerShellScript
                    ? $"PowerShell script not found: '{target}'."
                    : $"Launch target not found: '{target}'.";

            return ValueTask.FromResult(ActionHandlerResult.Failed(
                notFoundMessage,
                "The configured path does not exist at invocation time."));
        }

        if (!requiresFile && arguments.Count > 0)
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"Arguments are not supported when '{target}' is opened by the shell; only .exe and .ps1 targets accept arguments.",
                "Remove $.actions[].arguments or point the action at an .exe or .ps1 file."));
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
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"The launch failed: {exception.Message}",
                exception.GetType().Name + ": " + exception.Message));
        }

        if (!launch.Accepted)
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                launch.FailureMessage ?? $"The launch failed for '{normalizedTarget}'.",
                launch.FailureDetail));
        }

        if (launch.ProcessId is int processId)
        {
            return ValueTask.FromResult(ActionHandlerResult.Ok(
                $"process {processId} started ({fileName})",
                $"Launched {fileName} (pid {processId})."));
        }

        return ValueTask.FromResult(ActionHandlerResult.Ok(
            $"shell accepted {normalizedTarget}",
            $"Opened {normalizedTarget} with the default handler."));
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
