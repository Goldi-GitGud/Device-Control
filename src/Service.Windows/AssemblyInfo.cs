using System.Runtime.CompilerServices;

// The integration tests start the real IPC worker and inspect the pipe mode and DACL.
[assembly: InternalsVisibleTo("DeviceControl.Integration.Windows")]
