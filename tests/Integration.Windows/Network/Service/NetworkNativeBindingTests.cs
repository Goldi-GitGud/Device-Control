using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Actions.Network;
using DeviceControl.Windows.Devices;
using Xunit;

namespace DeviceControl.Integration.Windows.Network.Service;

public sealed class NetworkNativeBindingTests
{
    [Fact]
    public void All_DllImport_exports_resolve_in_native_system_libraries()
    {
        var imports = typeof(SetupApiNativeMethods)
            .GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Select(method => new
            {
                Method = method,
                Attribute = method.GetCustomAttribute<DllImportAttribute>(),
            })
            .Where(item => item.Attribute is not null)
            .ToList();

        Assert.True(imports.Count >= 8, "Expected SetupAPI and CfgMgr32 DllImport declarations.");

        var loaded = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var item in imports)
            {
                var dllName = item.Attribute!.Value;
                var entryPoint = item.Attribute.EntryPoint ?? item.Method.Name;

                if (!loaded.TryGetValue(dllName, out var libraryHandle))
                {
                    libraryHandle = NativeLibrary.Load(dllName);
                    loaded[dllName] = libraryHandle;
                }

                var resolved = NativeLibrary.TryGetExport(libraryHandle, entryPoint, out var address);
                Assert.True(
                    resolved && address != IntPtr.Zero,
                    $"Could not resolve native export '{entryPoint}' in '{dllName}' for {item.Method.Name}.");
            }
        }
        finally
        {
            foreach (var handle in loaded.Values)
            {
                NativeLibrary.Free(handle);
            }
        }
    }

    [Fact]
    public void Pnputil_executable_path_is_pinned_to_system_directory_and_exists()
    {
        var expected = Path.Combine(Environment.SystemDirectory, "pnputil.exe");

        Assert.Equal(expected, PnputilRunner.PnputilExecutablePath, ignoreCase: true);
        Assert.True(
            File.Exists(PnputilRunner.PnputilExecutablePath),
            $"Expected pnputil.exe at {PnputilRunner.PnputilExecutablePath}.");
    }

    [Fact]
    public void BuildArguments_pins_disable_and_enable_flags()
    {
        const string instanceId = @"PCI\VEN_8086&DEV_51F0&SUBSYS_00908086\3&11583659&0&A3";

        Assert.Equal(["/disable-device", instanceId], PnputilRunner.BuildArguments(instanceId, false));
        Assert.Equal(["/enable-device", instanceId], PnputilRunner.BuildArguments(instanceId, true));
    }

    [Fact]
    public void IsApipaAddress_identifies_link_local_ipv4_only()
    {
        Assert.True(NetworkAdapterController.IsApipaAddress(IPAddress.Parse("169.254.0.1")));
        Assert.True(NetworkAdapterController.IsApipaAddress(IPAddress.Parse("169.254.255.254")));
        Assert.False(NetworkAdapterController.IsApipaAddress(IPAddress.Parse("192.168.1.50")));
        Assert.False(NetworkAdapterController.IsApipaAddress(IPAddress.Parse("10.0.0.5")));
        Assert.False(NetworkAdapterController.IsApipaAddress(IPAddress.Parse("fe80::1")));
    }

    [Fact]
    public void Enumerate_and_ReadState_execute_read_only_without_mutating_hardware()
    {
        var logger = new SilentLogger();
        var controller = new NetworkAdapterController(logger);

        var adapters = controller.Enumerate();

        foreach (var adapter in adapters)
        {
            Assert.False(string.IsNullOrWhiteSpace(adapter.InstanceId));
            Assert.False(string.IsNullOrWhiteSpace(adapter.Description));
            Assert.True(
                adapter.Family is NetworkAdapterFamily.Wifi or NetworkAdapterFamily.Ethernet);

            var state = controller.ReadState(adapter.InstanceId);
            Assert.True(
                state is NetworkAdapterState.Enabled
                    or NetworkAdapterState.Disabled
                    or NetworkAdapterState.Unknown);
        }

        Assert.Equal(
            NetworkAdapterState.Unknown,
            controller.ReadState(@"NONEXISTENT\NET\0000"));
    }

    private sealed class SilentLogger : ILogger
    {
        public LogLevel MinimumLevel => LogLevel.Trace;
        public bool IsEnabled(LogLevel level) => true;
        public void Log(LogEntry entry) { }
        public void Log(LogLevel level, string message, string? eventName = null) { }
        public void Trace(string message, string? eventName = null) { }
        public void Debug(string message, string? eventName = null) { }
        public void Info(string message, string? eventName = null) { }
        public void Warning(string message, string? eventName = null) { }
        public void Error(string message, string? eventName = null) { }
        public void Flush() { }
    }
}
