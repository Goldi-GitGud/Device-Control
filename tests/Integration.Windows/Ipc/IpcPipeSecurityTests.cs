using System.Runtime.InteropServices;
using DeviceControl.Service.Windows.Ipc;
using Xunit;

namespace DeviceControl.Integration.Windows.Ipc;

/// <summary>
/// Pins the security posture that decision 8 fixes: who the pipe DACL admits, and the pipe
/// mode flag that keeps a remote machine out even if a DACL were misread.
/// </summary>
public sealed class IpcPipeSecurityTests
{
    private const string Descriptor = IpcPipeSecurity.InteractiveUserDescriptor;

    [Fact]
    public void Descriptor_IsProtectedAgainstInheritance()
    {
        Assert.StartsWith("D:P", Descriptor);
    }

    [Fact]
    public void Descriptor_GrantsSystemAndAdministratorsFullControl()
    {
        // The service itself must be able to recreate or repair the pipe.
        Assert.Contains("(A;;GA;;;SY)", Descriptor);
        Assert.Contains("(A;;GA;;;BA)", Descriptor);
    }

    [Fact]
    public void Descriptor_GrantsTheInteractiveLogonReadWrite()
    {
        Assert.Contains("(A;;GRGW;;;IU)", Descriptor);

        // Read and write only: an interactive caller has no reason to re-ACL the pipe.
        Assert.DoesNotContain(";;GA;;;IU", Descriptor);
    }

    [Theory]
    [InlineData(";;;WD")] // Everyone
    [InlineData(";;;AU")] // Authenticated Users, including network logons
    [InlineData(";;;AN")] // Anonymous
    [InlineData(";;;BU")] // BUILTIN\Users, broader than "at this machine"
    public void Descriptor_DoesNotGrantBroadPrincipals(string principal)
    {
        Assert.DoesNotContain(principal, Descriptor);
    }

    [Fact]
    public void Descriptor_IsValidSddlThatWindowsAccepts()
    {
        Assert.True(
            IpcNativeMethods.ConvertStringSecurityDescriptorToSecurityDescriptor(
                Descriptor,
                IpcNativeMethods.SddlRevision1,
                out var descriptor,
                out _),
            "Windows rejected the production SDDL: " + Marshal.GetLastWin32Error());

        try
        {
            Assert.NotEqual(IntPtr.Zero, descriptor);
        }
        finally
        {
            _ = IpcNativeMethods.LocalFree(descriptor);
        }
    }

    [Fact]
    public void PipeMode_RejectsRemoteClients()
    {
        Assert.NotEqual(
            0u,
            IpcServerWorker.BuildPipeMode() & IpcNativeMethods.PipeRejectRemoteClients);
    }

    [Fact]
    public async Task ADaclThatExcludesThisUser_BlocksTheConnection()
    {
        // The test process is an ordinary interactive user, so a DACL that grants SYSTEM only
        // must refuse it at CreateFile. That proves the descriptor attached at creation is
        // actually enforced, not just recorded.
        await using var server = await RunningIpcServer.StartAsync(
            securityDescriptor: "D:P(A;;GA;;;SY)");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await server.ConnectAsync());
    }
}
