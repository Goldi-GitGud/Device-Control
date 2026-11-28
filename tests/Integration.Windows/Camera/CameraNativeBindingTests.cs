using System.Reflection;
using System.Runtime.InteropServices;
using DeviceControl.Integration.Windows.Ipc;
using DeviceControl.Service.Windows.Actions.Camera;
using Xunit;

namespace DeviceControl.Integration.Windows.Camera;

/// <summary>
/// Guards the CfgMgr32 and SetupAPI declarations against the failure mode a compiler cannot see:
/// a wrong entry point name. <c>CmGetDevNodeStatus</c> was shipped against the real export
/// <c>CM_Get_DevNode_Status</c> and only failed on the first camera action, inside the service.
/// </summary>
public sealed class CameraNativeBindingTests
{
    [Fact]
    public void Every_declared_entry_point_exists_in_its_library()
    {
        var declared = typeof(CameraNativeMethods)
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(method => new
            {
                Method = method,
                Import = method.GetCustomAttribute<DllImportAttribute>(),
            })
            .Where(candidate => candidate.Import is not null)
            .Select(candidate => new
            {
                candidate.Method.Name,
                Library = candidate.Import!.Value,
                EntryPoint = string.IsNullOrEmpty(candidate.Import.EntryPoint)
                    ? candidate.Method.Name
                    : candidate.Import.EntryPoint!,
            })
            .ToArray();

        // If this is ever zero the test has stopped guarding anything: reflection found no
        // DllImport declarations, which means the declaration style changed.
        Assert.NotEmpty(declared);

        var missing = new List<string>();
        foreach (var entry in declared)
        {
            if (!NativeLibrary.TryLoad(entry.Library, out var library))
            {
                missing.Add(entry.Library + " could not be loaded");
                continue;
            }

            try
            {
                if (!NativeLibrary.TryGetExport(library, entry.EntryPoint, out _))
                {
                    missing.Add(
                        entry.Library + "!" + entry.EntryPoint
                        + " (declared as " + entry.Name + ")");
                }
            }
            finally
            {
                NativeLibrary.Free(library);
            }
        }

        Assert.True(
            missing.Count == 0,
            "Entry points that do not exist on this host: " + string.Join("; ", missing));
    }

    [Fact]
    public void Camera_node_status_reads_this_machines_device_tree()
    {
        // Exercise the bindings for real: enumerate what the controller would disable, then read
        // the status of the first node. A missing export or a wrong signature fails here instead
        // of on the owner's first camera action. No device is changed.
        var controller = new CameraDeviceController(new RecordingLogger());
        var devices = controller.Enumerate();
        if (devices.Count == 0)
        {
            // No camera on this host; the entry-point guard above is the only applicable check.
            return;
        }

        var state = controller.ReadState(devices[0].InstanceId);

        Assert.NotEqual(CameraDeviceState.Unknown, state);
    }

    [Fact]
    public void Pnputil_executable_is_pinned_to_System32()
    {
        var path = CameraDeviceController.PnputilExecutablePath;

        Assert.True(Path.IsPathRooted(path));
        Assert.Equal(Environment.SystemDirectory, Path.GetDirectoryName(path), ignoreCase: true);
        Assert.Equal("pnputil.exe", Path.GetFileName(path), ignoreCase: true);
        Assert.True(File.Exists(path), "Expected pinned tool at " + path);
    }
}
