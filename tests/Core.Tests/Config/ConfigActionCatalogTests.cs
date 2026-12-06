using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Core.Tests.Config;

public sealed class ConfigActionCatalogTests
{
    [Fact]
    public void BuiltInIds_AreUniqueAndComplete()
    {
        Assert.Equal(26, ConfigActionCatalog.BuiltInActionIds.Count);
        Assert.Equal(
            ConfigActionCatalog.BuiltInActionIds.Count,
            new HashSet<string>(ConfigActionCatalog.BuiltInActionIds, StringComparer.Ordinal).Count);
        Assert.Equal(15, ConfigActionCatalog.DeviceActionIds.Count);
        Assert.Equal(3, ConfigActionCatalog.ScreenActionIds.Count);
        Assert.Equal(3, ConfigActionCatalog.ObsActionIds.Count);
        Assert.Equal(3, ConfigActionCatalog.VirtualCameraActionIds.Count);
        Assert.Contains(ConfigActionCatalog.PanicAll, ConfigActionCatalog.BuiltInActionIds);
        Assert.Contains(ConfigActionCatalog.PanicRestore, ConfigActionCatalog.BuiltInActionIds);
        Assert.Contains(ConfigActionCatalog.ScreenOff, ConfigActionCatalog.BuiltInActionIds);
        Assert.Contains(ConfigActionCatalog.ScreenOn, ConfigActionCatalog.BuiltInActionIds);
        Assert.Contains(ConfigActionCatalog.ScreenToggle, ConfigActionCatalog.BuiltInActionIds);
        Assert.Contains(ConfigActionCatalog.ObsPrivacyOff, ConfigActionCatalog.BuiltInActionIds);
        Assert.Contains(ConfigActionCatalog.ObsPrivacyOn, ConfigActionCatalog.BuiltInActionIds);
        Assert.Contains(ConfigActionCatalog.ObsPrivacyToggle, ConfigActionCatalog.BuiltInActionIds);
        Assert.Contains(ConfigActionCatalog.VirtualCameraOff, ConfigActionCatalog.BuiltInActionIds);
        Assert.Contains(ConfigActionCatalog.VirtualCameraOn, ConfigActionCatalog.BuiltInActionIds);
        Assert.Contains(ConfigActionCatalog.VirtualCameraToggle, ConfigActionCatalog.BuiltInActionIds);
        Assert.DoesNotContain(ConfigActionCatalog.PanicAll, ConfigActionCatalog.DeviceActionIds);
        Assert.DoesNotContain(ConfigActionCatalog.PanicRestore, ConfigActionCatalog.DeviceActionIds);
        Assert.DoesNotContain(ConfigActionCatalog.ScreenOff, ConfigActionCatalog.DeviceActionIds);
        Assert.DoesNotContain(ConfigActionCatalog.ObsPrivacyOff, ConfigActionCatalog.DeviceActionIds);
        Assert.DoesNotContain(ConfigActionCatalog.VirtualCameraOff, ConfigActionCatalog.DeviceActionIds);
    }

    [Fact]
    public void VirtualCameraActions_AreBuiltInAndRecognizedByCatalog()
    {
        foreach (var id in ConfigActionCatalog.VirtualCameraActionIds)
        {
            Assert.True(ConfigActionCatalog.IsBuiltIn(id), id);
            Assert.True(ConfigActionCatalog.IsVirtualCameraAction(id), id);
            Assert.True(ConfigActionCatalog.TryParseVirtualCameraVerb(id, out _), id);
            Assert.False(ConfigActionCatalog.IsScreenAction(id), id);
            Assert.False(ConfigActionCatalog.IsObsAction(id), id);
            Assert.False(ConfigActionCatalog.IsDeviceAction(id), id);
            Assert.False(ConfigActionCatalog.IsPanicAction(id), id);
        }

        Assert.Equal(
            ConfigActionCatalog.VirtualCameraOff,
            ConfigActionCatalog.OffActionId(ConfigProfileTarget.VirtualCamera));
        Assert.False(ConfigActionCatalog.IsVirtualCameraAction("VCAM.OFF"));
        Assert.False(ConfigActionCatalog.IsVirtualCameraAction("camera.off"));
        Assert.False(ConfigActionCatalog.IsVirtualCameraAction(null));
    }

    [Fact]
    public void ScreenActions_AreBuiltInAndRecognizedByIsScreenAction_ButNotDeviceOrPanicActions()
    {
        foreach (var id in ConfigActionCatalog.ScreenActionIds)
        {
            Assert.True(ConfigActionCatalog.IsBuiltIn(id), id);
            Assert.True(ConfigActionCatalog.IsScreenAction(id), id);
            Assert.False(ConfigActionCatalog.IsObsAction(id), id);
            Assert.False(ConfigActionCatalog.IsDeviceAction(id), id);
            Assert.False(ConfigActionCatalog.IsPanicAction(id), id);
        }

        Assert.False(ConfigActionCatalog.IsScreenAction("SCREEN.OFF"));
        Assert.False(ConfigActionCatalog.IsScreenAction("mic.off"));
        Assert.False(ConfigActionCatalog.IsScreenAction(null));
    }

    [Fact]
    public void ObsActions_AreBuiltInAndRecognizedByIsObsAction_ButNotDeviceScreenOrPanicActions()
    {
        foreach (var id in ConfigActionCatalog.ObsActionIds)
        {
            Assert.True(ConfigActionCatalog.IsBuiltIn(id), id);
            Assert.True(ConfigActionCatalog.IsObsAction(id), id);
            Assert.False(ConfigActionCatalog.IsScreenAction(id), id);
            Assert.False(ConfigActionCatalog.IsDeviceAction(id), id);
            Assert.False(ConfigActionCatalog.IsPanicAction(id), id);
        }

        Assert.False(ConfigActionCatalog.IsObsAction("OBS.PRIVACY.OFF"));
        Assert.False(ConfigActionCatalog.IsObsAction("screen.off"));
        Assert.False(ConfigActionCatalog.IsObsAction(null));
    }

    [Fact]
    public void DeviceActionIds_RoundTripThroughTheParser()
    {
        foreach (var id in ConfigActionCatalog.DeviceActionIds)
        {
            Assert.True(ConfigActionCatalog.IsBuiltIn(id), id);
            Assert.True(ConfigActionCatalog.IsDeviceAction(id), id);
            Assert.True(ConfigActionCatalog.TryParseDeviceAction(id, out var device, out var verb), id);
            Assert.Equal(id, ConfigActionCatalog.DeviceActionId(device, verb));
        }
    }

    [Fact]
    public void PanicActions_AreBuiltInAndRecognizedByIsPanicAction_ButNotDeviceActions()
    {
        Assert.True(ConfigActionCatalog.IsBuiltIn(ConfigActionCatalog.PanicAll));
        Assert.True(ConfigActionCatalog.IsBuiltIn(ConfigActionCatalog.PanicRestore));
        Assert.True(ConfigActionCatalog.IsPanicAction(ConfigActionCatalog.PanicAll));
        Assert.True(ConfigActionCatalog.IsPanicAction(ConfigActionCatalog.PanicRestore));
        Assert.False(ConfigActionCatalog.IsPanicAction("mic.off"));
        Assert.False(ConfigActionCatalog.IsPanicAction("panic.custom"));
        Assert.False(ConfigActionCatalog.IsPanicAction(null));
        Assert.False(ConfigActionCatalog.IsDeviceAction(ConfigActionCatalog.PanicAll));
        Assert.False(ConfigActionCatalog.IsDeviceAction(ConfigActionCatalog.PanicRestore));
        Assert.False(ConfigActionCatalog.TryParseDeviceAction(ConfigActionCatalog.PanicAll, out _, out _));
        Assert.False(ConfigActionCatalog.TryParseDeviceAction(ConfigActionCatalog.PanicRestore, out _, out _));
    }

    [Fact]
    public void Ids_AreCaseSensitive()
    {
        Assert.False(ConfigActionCatalog.IsBuiltIn("MIC.OFF"));
        Assert.False(ConfigActionCatalog.IsDeviceAction("Mic.Off"));
        Assert.False(ConfigActionCatalog.TryParseDeviceAction("CAMERA.ON", out _, out _));
    }

    [Fact]
    public void OffActionIds_MatchThePanicCategories()
    {
        Assert.Equal("mic.off", ConfigActionCatalog.OffActionId(ConfigPanicCategory.Mic));
        Assert.Equal("camera.off", ConfigActionCatalog.OffActionId(ConfigPanicCategory.Camera));
        Assert.Equal("bluetooth.off", ConfigActionCatalog.OffActionId(ConfigPanicCategory.Bluetooth));
        Assert.Equal("wifi.off", ConfigActionCatalog.OffActionId(ConfigPanicCategory.Wifi));
        Assert.Equal("ethernet.off", ConfigActionCatalog.OffActionId(ConfigPanicCategory.Ethernet));
    }
}
