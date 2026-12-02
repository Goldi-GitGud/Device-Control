using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using DeviceControl.App.Windows.Actions.Launch;
using DeviceControl.Core.Actions;
using Xunit;

namespace DeviceControl.Integration.Windows.LaunchAudio;

public sealed class LaunchActionTests : IDisposable
{
    private readonly TempWorkspace workspace = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task ExecutableTarget_BuildsArgumentListVerbatim()
    {
        var executable = workspace.CreateFile("tool.exe");
        var arguments = new[]
        {
            "--flag",
            @"C:\path with spaces\file.txt",
            "say \"hi\"",
            "a&b",
            "%PATH%",
            "trailing\\",
        };

        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(executable, arguments, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.tool"),
            CancellationToken.None);

        var launch = Assert.Single(launcher.Launches);
        Assert.Equal(executable, launch.FileName);
        Assert.False(launch.UseShellExecute);

        // The child starts beside its own executable, not in the tray's working directory.
        Assert.Equal(Path.GetDirectoryName(executable), launch.WorkingDirectory);

        // The command-line string must stay empty: arguments only travel in ArgumentList.
        Assert.Equal(string.Empty, launch.CommandLine);
        Assert.Equal(arguments, launch.ArgumentList);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("process 4242 started (tool.exe)", result.VerifiedState);
    }

    [Fact]
    public async Task ExecutableTarget_ReportsTheProcessIdInTheVerifiedState()
    {
        var executable = workspace.CreateFile("tool.exe");
        var launcher = new FakeProcessLauncher { Result = ProcessLaunchResult.Started(9876) };
        var handler = new LaunchActionHandler(executable, null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.tool"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("process 9876 started (tool.exe)", result.VerifiedState);
        Assert.Empty(launcher.Launches[0].ArgumentList);
    }

    [Fact]
    public async Task DocumentTarget_UsesShellExecuteWithoutArguments()
    {
        var document = workspace.CreateFile("readme.pdf", "%PDF-1.4");
        var launcher = new FakeProcessLauncher { Result = ProcessLaunchResult.ShellAccepted() };
        var handler = new LaunchActionHandler(document, null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.readme"),
            CancellationToken.None);

        var launch = Assert.Single(launcher.Launches);
        Assert.Equal(document, launch.FileName);
        Assert.True(launch.UseShellExecute);
        Assert.Empty(launch.ArgumentList);
        Assert.Equal(string.Empty, launch.CommandLine);

        // Shell association must keep the platform default working directory.
        Assert.Equal(string.Empty, launch.WorkingDirectory);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("shell accepted " + document, result.VerifiedState);
    }

    [Fact]
    public async Task DirectoryTarget_UsesShellExecuteWithoutArguments()
    {
        var directory = workspace.CreateDirectory(@"projects\docs");
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(directory, null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.folder"),
            CancellationToken.None);

        var launch = Assert.Single(launcher.Launches);
        Assert.True(launch.UseShellExecute);
        Assert.Empty(launch.ArgumentList);
        Assert.Equal(string.Empty, launch.WorkingDirectory);
        Assert.Equal(ActionStatus.Ok, result.Status);
    }

    [Fact]
    public async Task DocumentTarget_WithArgumentsIsRejected()
    {
        var document = workspace.CreateFile("readme.pdf", "%PDF-1.4");
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(document, new[] { "--ignored" }, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.readme"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("arguments", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.VerifiedState);

        // The shell mode must not silently drop the configured arguments.
        Assert.Empty(launcher.Launches);
    }

    [Fact]
    public async Task MissingExecutable_FailsWithoutThrowing()
    {
        var missing = workspace.PathFor(@"bin\missing.exe");
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(missing, null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.missing"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("not found", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(launcher.Launches);
    }

    [Fact]
    public async Task MissingDocument_FailsWithoutThrowing()
    {
        var missing = workspace.PathFor("missing.pdf");
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(missing, null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.missing"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("not found", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(launcher.Launches);
    }

    [Fact]
    public async Task RelativePath_IsRejected()
    {
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(@"tools\app.exe", null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.relative"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("absolute path", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(launcher.Launches);
    }

    [Theory]
    [InlineData(@"C:foo.exe")]
    [InlineData(@"\foo.exe")]
    public async Task DriveRelativeAndRootRelativeTargets_AreRejected(string path)
    {
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(path, null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.relative"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("absolute path", result.Message!, StringComparison.OrdinalIgnoreCase);

        // A rooted-but-drive-relative path resolves against the CWD, so it must never launch.
        Assert.Empty(launcher.Launches);
    }

    [Theory]
    [InlineData(@"\\.\C:\Windows\System32\whoami.exe")]
    [InlineData(@"\\?\GLOBALROOT\Device\HarddiskVolume1\Windows\System32\whoami.exe")]
    [InlineData(@"C:\Windows\System32\whoami.exe\")]
    public async Task DevicePathsAndDirectorySeparators_AreRejected(string path)
    {
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(path, null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.device"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("absolute path", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(launcher.Launches);
    }

    [Fact]
    public async Task FullyQualifiedSystemExecutable_IsAccepted()
    {
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(@"C:\Windows\System32\whoami.exe", null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.whoami"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        var launch = Assert.Single(launcher.Launches);
        Assert.Equal(@"C:\Windows\System32\whoami.exe", launch.FileName);
        Assert.Equal(@"C:\Windows\System32", launch.WorkingDirectory);
    }

    [Theory]
    [InlineData(".bat")]
    [InlineData(".cmd")]
    public async Task ScriptTargets_AreRejected(string extension)
    {
        var script = workspace.CreateFile("untrusted" + extension, "echo hi");
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(script, null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.script"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("script", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(launcher.Launches);
    }

    [Theory]
    [InlineData("evil.bat.")]
    [InlineData("evil.bat ")]
    [InlineData("evil.bat...")]
    [InlineData("evil.cmd.")]
    [InlineData("evil.cmd ")]
    [InlineData("evil.ps1.")]
    [InlineData("evil.ps1 ")]
    public async Task ScriptNamesWithTrailingDotsOrSpaces_AreRejectedAsScripts(string name)
    {
        // Windows strips the trailing dot/space and resolves "evil.bat" or "evil.ps1"; the handler
        // must reject batch scripts and ambiguous padded .ps1 targets instead of executing them.
        var script = workspace.CreateFile(name, "echo hi");
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(script, null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.script"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("script", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(launcher.Launches);
    }

    [Fact]
    public async Task PowerShellScriptTarget_UsesPinnedPowerShellAndPassesArgumentsVerbatim()
    {
        var script = workspace.CreateFile(@"scripts\tool.ps1", "Write-Output 'hi'");
        var arguments = new[]
        {
            "-Name",
            @"C:\path with spaces\file.txt",
            "say \"hi\"",
            "a&b|c;d",
            "%PATH%",
            "$env:USERNAME",
            "trailing\\",
        };

        var launcher = new CapturingStartInfoLauncher();
        var handler = new LaunchActionHandler(script, arguments, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.ps1"),
            CancellationToken.None);

        var startInfo = Assert.Single(launcher.StartInfos);
        var expectedPowerShell = Path.Combine(
            Environment.SystemDirectory,
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");

        Assert.Equal(expectedPowerShell, startInfo.FileName);
        Assert.False(startInfo.UseShellExecute);
        Assert.False(startInfo.CreateNoWindow);
        Assert.Equal(Path.GetDirectoryName(script), startInfo.WorkingDirectory);
        Assert.Equal(string.Empty, startInfo.Arguments);

        var expectedArguments = new List<string>
        {
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            script,
        };
        expectedArguments.AddRange(arguments);
        Assert.Equal(expectedArguments, startInfo.ArgumentList);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("process 4242 started (tool.ps1)", result.VerifiedState);
    }

    [Fact]
    public async Task PowerShellScriptTarget_WithoutArgumentsUsesPinnedPowerShell()
    {
        var script = workspace.CreateFile("simple.PS1", "Write-Output 'ok'");
        var launcher = new CapturingStartInfoLauncher();
        var handler = new LaunchActionHandler(script, null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.ps1"),
            CancellationToken.None);

        var startInfo = Assert.Single(launcher.StartInfos);
        var expectedPowerShell = Path.Combine(
            Environment.SystemDirectory,
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");

        Assert.Equal(expectedPowerShell, startInfo.FileName);
        Assert.False(startInfo.UseShellExecute);
        Assert.False(startInfo.CreateNoWindow);
        Assert.Equal(Path.GetDirectoryName(script), startInfo.WorkingDirectory);
        Assert.Equal(string.Empty, startInfo.Arguments);
        Assert.Equal(
            new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script },
            startInfo.ArgumentList);
        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("process 4242 started (simple.PS1)", result.VerifiedState);
    }

    [Fact]
    public async Task MissingPowerShellScript_FailsWithoutStartingProcess()
    {
        var missing = workspace.PathFor(@"scripts\missing.ps1");
        var launcher = new CapturingStartInfoLauncher();
        var handler = new LaunchActionHandler(missing, new[] { "-Flag" }, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.missing.ps1"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("not found", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.VerifiedState);
        Assert.Empty(launcher.StartInfos);
    }

    [Fact]
    public async Task DirectoryNamedLikePowerShellScript_FailsWithoutStartingProcess()
    {
        var directory = workspace.CreateDirectory("folder.ps1");
        var launcher = new CapturingStartInfoLauncher();
        var handler = new LaunchActionHandler(directory, null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.dir.ps1"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("not found", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(launcher.StartInfos);
    }

    [Fact]
    public async Task TrailingDotWithoutRecognisableExtension_IsRejectedAsAmbiguous()
    {
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(workspace.PathFor("document."), null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.ambiguous"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("ambiguous", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(launcher.Launches);
    }

    [Fact]
    public async Task CancelledRequest_DoesNotStartTheProcess()
    {
        var executable = workspace.CreateFile("tool.exe");
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(executable, null, launcher);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            handler.ExecuteAsync(ActionContexts.For("launch.tool"), cancellation.Token).AsTask());

        Assert.Empty(launcher.Launches);
    }

    [Fact]
    public async Task LauncherFailure_IsReportedAsFailed()
    {
        var executable = workspace.CreateFile("tool.exe");
        var launcher = new FakeProcessLauncher
        {
            Result = ProcessLaunchResult.Failed("The launch failed: access is denied.", "Win32 error 5"),
        };
        var handler = new LaunchActionHandler(executable, null, launcher);

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.tool"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal("The launch failed: access is denied.", result.Message);
        Assert.Equal("Win32 error 5", result.Detail);
    }

    [Fact]
    public async Task RealWhoami_ReturnsAProcessIdAndTheProcessExits()
    {
        var handler = new LaunchActionHandler(
            @"C:\Windows\System32\whoami.exe",
            Array.Empty<string>(),
            new ProcessLauncher());

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.whoami"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.NotNull(result.VerifiedState);
        Assert.StartsWith("process ", result.VerifiedState!, StringComparison.Ordinal);
        Assert.Contains("(whoami.exe)", result.VerifiedState, StringComparison.Ordinal);

        var pidText = result.VerifiedState.Split(' ')[1];
        var processId = int.Parse(pidText, CultureInfo.InvariantCulture);
        Assert.True(processId > 0, "the verified state must contain a real process id");

        try
        {
            using var process = Process.GetProcessById(processId);
            Assert.True(
                process.WaitForExit(10_000),
                "whoami did not exit within 10 seconds.");
        }
        catch (ArgumentException)
        {
            // Already gone: the process started and finished, which is what this test verifies.
        }
    }

    [Fact]
    public async Task RealLaunch_StartsTheChildInTheExecutableDirectory()
    {
        // findstr resolves its relative file argument against the child's working directory.
        // Copying it beside the probe file makes exit 0 proof that WorkingDirectory was set to
        // the executable's directory; an inherited CWD would not contain the probe.
        var executable = Path.Combine(workspace.Root, "findstr.exe");
        File.Copy(@"C:\Windows\System32\findstr.exe", executable);
        const string probeName = "cwd-probe.txt";
        File.WriteAllText(Path.Combine(workspace.Root, probeName), "cwd-probe");

        var handler = new LaunchActionHandler(
            executable,
            new[] { "/c:cwd-probe", probeName },
            new ProcessLauncher());

        var result = await handler.ExecuteAsync(
            ActionContexts.For("launch.cwd"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        var processId = int.Parse(result.VerifiedState!.Split(' ')[1], CultureInfo.InvariantCulture);

        try
        {
            Assert.Equal(0u, WaitForExitCode(processId));
        }
        catch (ArgumentException)
        {
            Assert.Fail("findstr.exe exited before its exit code could be observed.");
        }
    }

    [Fact]
    public async Task RealProcessLauncher_PreservesTheArgumentVectorAndExitCode()
    {
        // cmd.exe is an exe plus an argv here, not a product shell string: the exit code proves
        // /c exit 7 arrived as three separate, intact arguments. LaunchActionHandler does not
        // surface an exit code, so this exercises ProcessLauncher directly.
        var startInfo = new ProcessStartInfo
        {
            FileName = @"C:\Windows\System32\cmd.exe",
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("exit");
        startInfo.ArgumentList.Add("7");

        // A harmless extra argument with a space and a quote must not break the vector either.
        startInfo.ArgumentList.Add("second arg");
        startInfo.ArgumentList.Add("quote\"inside");

        var launch = await Task.Run(() => new ProcessLauncher().Start(startInfo));

        Assert.True(launch.Accepted, launch.FailureMessage);
        Assert.NotNull(launch.ProcessId);
        Assert.Null(launch.FailureDetail);

        try
        {
            Assert.Equal(7u, WaitForExitCode(launch.ProcessId!.Value));
        }
        catch (ArgumentException)
        {
            Assert.Fail("cmd.exe exited before its exit code could be observed; the vector test is inconclusive.");
        }
    }

    [Fact]
    public async Task UncTarget_SlowProbeTimesOut_ReturnsFailedPromptlyWithoutLaunching()
    {
        using var unblockProbe = new ManualResetEventSlim(false);
        using var probeStarted = new ManualResetEventSlim(false);
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(
            @"\\slow-server\share\tool.exe",
            arguments: null,
            launcher,
            targetExistsProbe: (_, _) =>
            {
                probeStarted.Set();
                unblockProbe.Wait(TimeSpan.FromSeconds(5));
                return true;
            },
            uncPreflightTimeout: TimeSpan.FromMilliseconds(120));

        try
        {
            var stopwatch = Stopwatch.StartNew();
            var result = await handler.ExecuteAsync(ActionContexts.For("launch.unc"), CancellationToken.None);
            stopwatch.Stop();

            Assert.True(probeStarted.IsSet);
            Assert.Equal(ActionStatus.Failed, result.Status);
            Assert.Contains("timed out", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("network share", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(launcher.Launches);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Expected quick timeout, took {stopwatch.Elapsed}.");
        }
        finally
        {
            unblockProbe.Set();
        }
    }

    [Fact]
    public async Task UncTarget_ReachableWithinTimeout_ProceedsToLaunch()
    {
        var launcher = new FakeProcessLauncher();
        var probedPath = string.Empty;
        var handler = new LaunchActionHandler(
            @"\\fileserver\tools\runner.exe",
            new[] { "--silent" },
            launcher,
            targetExistsProbe: (path, requireFile) =>
            {
                probedPath = path;
                return requireFile;
            },
            uncPreflightTimeout: TimeSpan.FromSeconds(2));

        var result = await handler.ExecuteAsync(ActionContexts.For("launch.unc"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(@"\\fileserver\tools\runner.exe", probedPath);
        var launch = Assert.Single(launcher.Launches);
        Assert.Equal(@"\\fileserver\tools\runner.exe", launch.FileName);
    }

    [Fact]
    public async Task UncTarget_CallerCancelled_PropagatesOperationCanceledException()
    {
        using var unblockProbe = new ManualResetEventSlim(false);
        using var probeStarted = new ManualResetEventSlim(false);
        using var cts = new CancellationTokenSource();
        var launcher = new FakeProcessLauncher();
        var handler = new LaunchActionHandler(
            @"\\slow-server\share\tool.exe",
            arguments: null,
            launcher,
            targetExistsProbe: (_, _) =>
            {
                probeStarted.Set();
                unblockProbe.Wait(TimeSpan.FromSeconds(5));
                return true;
            },
            uncPreflightTimeout: TimeSpan.FromSeconds(10));

        try
        {
            var execution = handler.ExecuteAsync(ActionContexts.For("launch.unc"), cts.Token).AsTask();
            Assert.True(probeStarted.Wait(TimeSpan.FromSeconds(2)));
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
            Assert.Empty(launcher.Launches);
        }
        finally
        {
            unblockProbe.Set();
        }
    }

    private static uint WaitForExitCode(int processId)
    {
        using var process = Process.GetProcessById(processId);

        // Take the handle while the process is alive; Process.ExitCode refuses to report a code
        // for a process this object did not start, and a handle opened after exit is too late.
        // The kernel answers GetExitCodeProcess on the handle held across the exit.
        var handle = process.Handle;
        Assert.True(process.WaitForExit(10_000), "the launched process did not exit within 10 seconds.");
        Assert.True(GetExitCodeProcess(handle, out var exitCode), "GetExitCodeProcess failed.");
        return exitCode;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr processHandle, out uint exitCode);

    private sealed class CapturingStartInfoLauncher : IProcessLauncher
    {
        public List<ProcessStartInfo> StartInfos { get; } = new();

        public ProcessLaunchResult Start(ProcessStartInfo startInfo)
        {
            StartInfos.Add(startInfo);
            return ProcessLaunchResult.Started(4242);
        }
    }
}
