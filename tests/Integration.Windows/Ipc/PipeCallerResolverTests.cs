using System.ComponentModel;
using System.Diagnostics;
using DeviceControl.Service.Windows.Ipc;
using Xunit;

namespace DeviceControl.Integration.Windows.Ipc;

/// <summary>
/// Exercises the identity half of the D8 check against live processes.
/// </summary>
/// <remarks>
/// These assertions assume the test host runs in an interactive session as a normal user.
/// That is also a premise of <see cref="IpcServerWorkerTests"/>: the server refuses a
/// non-interactive caller, so a non-interactive test host would fail there first and more
/// loudly.
/// </remarks>
public sealed class PipeCallerResolverTests
{
    [Fact]
    public void Resolve_RejectsProcessIdZero()
    {
        Assert.Throws<ArgumentException>(() => PipeCallerResolver.Resolve(0));
    }

    [Fact]
    public void Resolve_ReportsTheCurrentProcessAsInteractive()
    {
        var identity = PipeCallerResolver.Resolve((uint)Environment.ProcessId);

        Assert.Equal((uint)Environment.ProcessId, identity.ProcessId);
        Assert.Matches("^S-1-5-[0-9]+(-[0-9]+)+$", identity.Sid);
        Assert.True(identity.IsInteractive, "The test host is not in an interactive logon session.");

        var session = Assert.IsType<uint>(identity.SessionId);
        Assert.Equal((uint)Process.GetCurrentProcess().SessionId, session);
    }

    [Fact]
    public void Resolve_FailsClosedWhenTheProcessCannotBeOpened()
    {
        // 0xFFFFFFFF is never a live Windows process id. A terminated process would be a
        // poor substitute: its kernel object survives while any handle to it is open, so the
        // pid can still resolve.
        Assert.Throws<Win32Exception>(() => PipeCallerResolver.Resolve(uint.MaxValue));
    }

    [Fact]
    public void Describe_IsASingleLogLine()
    {
        var identity = new PipeCallerIdentity
        {
            ProcessId = 1234,
            Sid = "S-1-5-21-1-2-3-1001",
            IsInteractive = true,
            SessionId = 1,
        };

        var line = identity.Describe();

        Assert.Contains("pid=1234", line);
        Assert.Contains("sid=S-1-5-21-1-2-3-1001", line);
        Assert.Contains("session=1", line);
        Assert.Contains("interactive=yes", line);
        Assert.DoesNotContain('\n', line);
    }
}
