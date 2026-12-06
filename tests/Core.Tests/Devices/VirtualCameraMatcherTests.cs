using DeviceControl.Core.Devices;
using Xunit;

namespace DeviceControl.Core.Tests.Devices;

public sealed class VirtualCameraMatcherTests
{
    [Theory]
    [InlineData(@"USB\VID_046D&PID_085E&MI_00\7&2B0F8A1C&0&0000", "usbvideo", "Logitech BRIO", true, false)]
    [InlineData(@"USB\VID_046D&PID_0825&MI_00\6&1A2B3C4D&0&0000", "usbvideo", "HD Webcam C270", false, false)]
    [InlineData(@"USB\VID_04B8&PID_013A\1234", "usbscan", "Epson Perfection V600 Scanner", false, false)]
    [InlineData(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0892\5&1234", "IntcAzAudAddService", "Realtek High Definition Audio", false, false)]
    [InlineData(@"SWD\MMDEVAPI\{0.0.1.00000000}.{1234}", null, "NVIDIA Broadcast Microphone", true, false)]
    [InlineData(@"SWD\MMDEVAPI\{0.0.1.00000000}.{5678}", null, "OBS Virtual Audio Cable Speaker", false, false)]
    public void PhysicalCamerasScannersAndAudioDevices_AreNotMatchedAsVirtual(
        string instanceId,
        string? serviceName,
        string? description,
        bool isCameraClass,
        bool expected)
    {
        var actual = VirtualCameraMatcher.IsVirtualCamera(instanceId, serviceName, description, isCameraClass);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(@"SWD\DRIVERENUM\{1234}\OBS_VIRTUAL_CAM", null, "Generic Video Source", true)]
    [InlineData(@"ROOT\MEDIA\0000", "obs-virtualcam", "Video Device", true)]
    [InlineData(@"ROOT\IMAGE\0001", "droidcamvideo", "DroidCam Source 2", false)]
    [InlineData(@"ROOT\MEDIA\0002", "manycam", "ManyCam Virtual Webcam", false)]
    [InlineData(@"ROOT\CAMERA\0003", "iriunwebcam", "Iriun Webcam", false)]
    [InlineData(@"ROOT\MEDIA\0004", "xsplitvcam", "XSplit VCam", false)]
    [InlineData(@"ROOT\MEDIA\0005", "camo", "Camo Camera", false)]
    [InlineData(@"ROOT\CAMERA\0006", "snapcamera", "Snap Camera", false)]
    [InlineData(@"ROOT\MEDIA\0007", "epoccam", "EpocCam Camera", false)]
    [InlineData(@"ROOT\CAMERA\0008", "elgatovcam", "Elgato Virtual Camera", false)]
    [InlineData(@"ROOT\MEDIA\0009", "splitcam", "SplitCam Video Driver", false)]
    [InlineData(@"ROOT\MEDIA\0010", "ivcam", "e2eSoft iVCam", false)]
    [InlineData(@"ROOT\MEDIA\0011", "finecam", "FineCam Virtual Camera", false)]
    [InlineData(@"ROOT\MEDIA\0012", "chromacam", "ChromaCam", false)]
    [InlineData(@"ROOT\MEDIA\0013", "prismvirtualcam", "PRISM Virtual Camera", false)]
    [InlineData(@"ROOT\MEDIA\0014", "unitycapture", "Unity Video Capture", false)]
    [InlineData(@"ROOT\CAMERA\0015", "nvbroadcast", "NVIDIA Broadcast Camera", false)]
    public void KnownVirtualCameras_AreMatched(
        string instanceId,
        string? serviceName,
        string? description,
        bool isCameraClass)
    {
        Assert.True(VirtualCameraMatcher.IsVirtualCamera(instanceId, serviceName, description, isCameraClass));
    }
}
