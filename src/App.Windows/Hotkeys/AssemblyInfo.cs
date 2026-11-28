using System.Runtime.CompilerServices;

// The hotkey integration tests drive the window and RegisterHotKey primitives directly so they
// can synthesize a conflict without installing a keyboard hook or sending real keystrokes.
[assembly: InternalsVisibleTo("DeviceControl.Integration.Windows")]
