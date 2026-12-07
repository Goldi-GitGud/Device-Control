using System.Drawing;
using System.Windows.Forms;
using DeviceControl.App.Windows.Actions.Screen;
using DeviceControl.App.Windows.Actions.Screen.Graphics;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Integration.Windows.Ui;
using Xunit;

namespace DeviceControl.Integration.Windows.Screen;

public sealed class PrivacyCurtainVideoTests
{
    [Fact]
    public void ComputeViewport_FitsCentersAndStretchesCorrectly()
    {
        var stretched = D3D11SwapChainPresenter.ComputeViewport(
            1920,
            1080,
            800,
            600,
            CurtainImageScaleMode.Stretch);
        Assert.Equal(new ViewportRect(0f, 0f, 1920f, 1080f), stretched);

        var fitted = D3D11SwapChainPresenter.ComputeViewport(
            1920,
            1080,
            400,
            400,
            CurtainImageScaleMode.Fit);
        Assert.Equal(420f, fitted.X);
        Assert.Equal(0f, fitted.Y);
        Assert.Equal(1080f, fitted.Width);
        Assert.Equal(1080f, fitted.Height);

        var centered = D3D11SwapChainPresenter.ComputeViewport(
            1920,
            1080,
            400,
            300,
            CurtainImageScaleMode.Center);
        Assert.Equal(new ViewportRect(760f, 390f, 400f, 300f), centered);

        var oversizedCenter = D3D11SwapChainPresenter.ComputeViewport(
            1920,
            1080,
            3840,
            2160,
            CurtainImageScaleMode.Center);
        Assert.True(oversizedCenter.X >= 0f);
        Assert.True(oversizedCenter.Y >= 0f);
        Assert.Equal(1920f, oversizedCenter.Width);
        Assert.Equal(1080f, oversizedCenter.Height);
    }

    [Fact]
    public void TryValidateVideo_HandlesEmptyMissingUncCorruptAndValidHeaders()
    {
        using var dir = new TempCurtainDirectory();
        var diagnostics = new List<string>();

        var emptyResult = PrivacyCurtainImageLoader.TryValidateVideo("   ", diagnostics.Add);
        Assert.False(emptyResult.IsValid);
        Assert.Null(emptyResult.NormalizedPath);
        Assert.Null(emptyResult.ErrorMessage);

        var unc = PrivacyCurtainImageLoader.TryValidateVideo(@"\\server\share\loop.mp4", diagnostics.Add);
        Assert.False(unc.IsValid);
        Assert.Contains("local file path", unc.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var aviPath = dir.PathFor("bad.avi");
        File.WriteAllBytes(aviPath, [0x52, 0x49, 0x46, 0x46]);
        var unsupported = PrivacyCurtainImageLoader.TryValidateVideo(aviPath, diagnostics.Add);
        Assert.False(unsupported.IsValid);
        Assert.Contains("Unsupported video", unsupported.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var missing = PrivacyCurtainImageLoader.TryValidateVideo(dir.PathFor("missing.mp4"), diagnostics.Add);
        Assert.False(missing.IsValid);
        Assert.Contains("not found", missing.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var zeroByteMp4 = dir.PathFor("empty.mp4");
        File.WriteAllBytes(zeroByteMp4, Array.Empty<byte>());
        var zero = PrivacyCurtainImageLoader.TryValidateVideo(zeroByteMp4, diagnostics.Add);
        Assert.False(zero.IsValid);
        Assert.Contains("empty", zero.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var corruptMp4 = dir.PathFor("corrupt.mp4");
        File.WriteAllBytes(corruptMp4, "not-an-mp4-header"u8.ToArray());
        var badMp4 = PrivacyCurtainImageLoader.TryValidateVideo(corruptMp4, diagnostics.Add);
        Assert.False(badMp4.IsValid);
        Assert.Contains("MP4", badMp4.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var corruptWebm = dir.PathFor("corrupt.webm");
        File.WriteAllBytes(corruptWebm, [0x01, 0x02, 0x03, 0x04, 0x05]);
        var badWebm = PrivacyCurtainImageLoader.TryValidateVideo(corruptWebm, diagnostics.Add);
        Assert.False(badWebm.IsValid);
        Assert.Contains("WebM", badWebm.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var validMp4 = dir.PathFor("valid.mp4");
        File.WriteAllBytes(validMp4, [0x00, 0x00, 0x00, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'m', (byte)'p', (byte)'4', (byte)'2']);
        var okMp4 = PrivacyCurtainImageLoader.TryValidateVideo(validMp4, diagnostics.Add);
        Assert.True(okMp4.IsValid, okMp4.ErrorMessage);
        Assert.Equal(validMp4, okMp4.NormalizedPath);

        var validWebm = dir.PathFor("valid.webm");
        File.WriteAllBytes(validWebm, [0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81]);
        var okWebm = PrivacyCurtainImageLoader.TryValidateVideo(validWebm, diagnostics.Add);
        Assert.True(okWebm.IsValid, okWebm.ErrorMessage);
        Assert.Equal(validWebm, okWebm.NormalizedPath);
    }

    [Fact]
    public void D3D11DeviceAndSwapChainPresenter_CreatesPresentsResizesAndDisposesCleanly()
    {
        StaTestRunner.Run(() =>
        {
            using var form = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-20000, -20000),
                Size = new Size(320, 180),
                ShowInTaskbar = false,
            };
            _ = form.Handle;

            using var device = D3D11GraphicsDevice.Create();
            using var presenter = D3D11SwapChainPresenter.Create(device, form.Handle, 320, 180);
            Assert.True(presenter.PresentBlack());

            using var bitmap = new Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.Teal);
            }

            nint tex = device.CreateTextureFromBitmap(bitmap, out var srv);
            try
            {
                Assert.True(presenter.PresentTexture(srv, 64, 64, CurtainImageScaleMode.Fit));
                Assert.True(presenter.Resize(640, 360));
                Assert.True(presenter.PresentTexture(srv, 64, 64, CurtainImageScaleMode.Stretch));
                Assert.True(presenter.PresentBlack());
            }
            finally
            {
                D3D11Native.SafeRelease(ref srv);
                D3D11Native.SafeRelease(ref tex);
            }
        });
    }

    [Fact]
    public void WindowsPrivacyCurtainSurface_InvalidVideoFallsBackToBlackWithWarning()
    {
        using var dir = new TempCurtainDirectory();
        var corruptVideo = dir.PathFor("broken.mp4");
        File.WriteAllBytes(corruptVideo, "not-valid-mp4-data"u8.ToArray());

        var diagnostics = new List<string>();
        using var surface = new WindowsPrivacyCurtainSurface(
            diagnostics.Add,
            () => new PrivacyCurtainVisualOptions(corruptVideo, CurtainImageScaleMode.Fit, CurtainMonitorScope.PrimaryOnly));

        var shown = surface.ShowCurtain();
        try
        {
            Assert.True(shown >= 1);
            Assert.True(surface.IsActive);
            Assert.NotNull(surface.LastImageWarning);
            Assert.Contains("MP4", surface.LastImageWarning, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(diagnostics, d => d.Contains("black fallback", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            surface.HideCurtain();
        }

        Assert.False(surface.IsActive);
        Assert.Null(surface.LastImageWarning);
    }

    [Fact]
    public void CurtainVideoPlayAudio_DefaultsMutedAndRoundTripsThroughThemeAndVisualOptions()
    {
        using var dir = new TempCurtainDirectory();
        var themePath = dir.PathFor("theme.json");
        var videoPath = dir.PathFor("backdrop.mp4");
        File.WriteAllBytes(
            videoPath,
            [0x00, 0x00, 0x00, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'m', (byte)'p', (byte)'4', (byte)'2']);

        Assert.False(UiTheme.SystemDefault.CurtainVideoPlayAudio);
        Assert.False(PrivacyCurtainVisualOptions.DefaultBlack.PlayVideoAudio);

        var enabledTheme = UiTheme.Dark with
        {
            CurtainImagePath = videoPath,
            CurtainVideoPlayAudio = true,
        };
        UiThemeStore.Save(themePath, enabledTheme);

        var reloaded = UiThemeStore.LoadOrDefault(themePath);
        Assert.True(reloaded.LoadedFromFile, reloaded.Warning);
        Assert.True(reloaded.Theme.CurtainVideoPlayAudio);

        var options = PrivacyCurtainVisualOptions.LoadFromThemePath(themePath);
        Assert.True(options.PlayVideoAudio);
    }

    private sealed class TempCurtainDirectory : IDisposable
    {
        public TempCurtainDirectory()
        {
            Root = Path.Combine(Path.GetTempPath(), "dc-curtain-video-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string PathFor(string fileName) => Path.Combine(Root, fileName);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
