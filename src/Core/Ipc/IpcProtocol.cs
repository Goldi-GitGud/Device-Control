namespace DeviceControl.Core.Ipc;

public static class IpcProtocol
{
    public const int Version = 3;

    public const int LengthPrefixBytes = 4;

    public const int MaxFrameBytes = 64 * 1024;

    public const int MaxJsonDepth = 32;

    public const string PipeName = "DeviceControl.v1";
}
