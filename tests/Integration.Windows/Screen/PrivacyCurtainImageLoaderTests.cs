using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using DeviceControl.App.Windows.Actions.Screen;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Integration.Windows.Ui;
using Xunit;

namespace DeviceControl.Integration.Windows.Screen;

public sealed class PrivacyCurtainImageLoaderTests
{
    private static readonly byte[] MinimalAnimatedGifBytes =
    [
        // Header: GIF89a
        0x47, 0x49, 0x46, 0x38, 0x39, 0x61,
        // Logical Screen Descriptor: 1x1, GCT=1, 2 colors
        0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00,
        // Global Color Table: black, teal
        0x00, 0x00, 0x00, 0x14, 0xB8, 0xA6,
        // NETSCAPE 2.0 Application Extension (infinite loop)
        0x21, 0xFF, 0x0B,
        0x4E, 0x45, 0x54, 0x53, 0x43, 0x41, 0x50, 0x45, 0x32, 0x2E, 0x30,
        0x03, 0x01, 0x00, 0x00, 0x00,
        // Frame 1: 100ms delay, 1x1 pixel index 0
        0x21, 0xF9, 0x04, 0x00, 0x0A, 0x00, 0x00, 0x00,
        0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
        0x02, 0x02, 0x44, 0x01, 0x00,
        // Frame 2: 100ms delay, 1x1 pixel index 1
        0x21, 0xF9, 0x04, 0x00, 0x0A, 0x00, 0x00, 0x00,
        0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
        0x02, 0x02, 0x4C, 0x01, 0x00,
        // Trailer
        0x3B,
    ];

    [Fact]
    public void TryLoad_EmptyOrWhitespacePath_ReturnsDefaultBlackWithoutError()
    {
        var nullResult = PrivacyCurtainImageLoader.TryLoad(null);
        Assert.False(nullResult.HasImage);
        Assert.Null(nullResult.Data);
        Assert.Null(nullResult.ErrorMessage);

        var blankResult = PrivacyCurtainImageLoader.TryLoad("   ");
        Assert.False(blankResult.HasImage);
        Assert.Null(blankResult.Data);
        Assert.Null(blankResult.ErrorMessage);
    }

    [Theory]
    [InlineData(".png")]
    [InlineData(".jpg")]
    [InlineData(".jpeg")]
    [InlineData(".bmp")]
    public void TryLoad_ValidStaticImage_LoadsWithoutLockingSourceFile(string extension)
    {
        using var dir = new TempUiDirectory("curtain-static");
        var path = dir.PathFor("curtain" + extension);
        var format = extension switch
        {
            ".png" => ImageFormat.Png,
            ".bmp" => ImageFormat.Bmp,
            _ => ImageFormat.Jpeg,
        };

        using (var bitmap = new Bitmap(12, 8))
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.Clear(Color.Teal);
            bitmap.Save(path, format);
        }

        var diagnostics = new List<string>();
        var result = PrivacyCurtainImageLoader.TryLoad(path, diagnostics.Add);

        Assert.True(result.HasImage, result.ErrorMessage);
        Assert.Null(result.ErrorMessage);
        Assert.Empty(diagnostics);
        Assert.NotNull(result.Data);
        Assert.Equal(new Size(12, 8), result.Data!.PixelSize);
        Assert.False(result.Data.IsAnimated);
        Assert.True(result.Data.ByteLength > 0);

        // Source file must not stay locked by GDI+ after loading.
        File.Delete(path);
        Assert.False(File.Exists(path));

        using var instance1 = result.Data.CreateIndependentInstance();
        using var instance2 = result.Data.CreateIndependentInstance();
        Assert.NotSame(instance1.Image, instance2.Image);
        Assert.Equal(new Size(12, 8), instance1.Image.Size);
        Assert.Equal(new Size(12, 8), instance2.Image.Size);
    }

    [Fact]
    public void TryLoad_AnimatedGif_DetectsAnimationAndSupportsMultipleIndependentInstances()
    {
        using var dir = new TempUiDirectory("curtain-gif");
        var path = dir.PathFor("stream-brb.gif");
        File.WriteAllBytes(path, MinimalAnimatedGifBytes);

        var result = PrivacyCurtainImageLoader.TryLoad(path);

        Assert.True(result.HasImage, result.ErrorMessage);
        Assert.Null(result.ErrorMessage);
        Assert.NotNull(result.Data);
        Assert.Equal(new Size(1, 1), result.Data!.PixelSize);
        Assert.True(result.Data.IsAnimated);

        StaTestRunner.Run(() =>
        {
            using var instance1 = result.Data.CreateIndependentInstance();
            using var instance2 = result.Data.CreateIndependentInstance();
            using var box1 = new PictureBox { Image = instance1.Image, SizeMode = PictureBoxSizeMode.Zoom };
            using var box2 = new PictureBox { Image = instance2.Image, SizeMode = PictureBoxSizeMode.StretchImage };

            Assert.Equal(2, instance1.Image.GetFrameCount(FrameDimension.Time));
            Assert.Equal(2, instance2.Image.GetFrameCount(FrameDimension.Time));

            box1.Image = null;
            box2.Image = null;
        });
    }

    [Fact]
    public void TryLoad_MissingCorruptEmptyUnsupportedAndUncPaths_ReturnBlackFallbackWithError()
    {
        using var dir = new TempUiDirectory("curtain-fallback");
        var diagnostics = new List<string>();

        var missing = PrivacyCurtainImageLoader.TryLoad(dir.PathFor("does-not-exist.png"), diagnostics.Add);
        Assert.False(missing.HasImage);
        Assert.NotNull(missing.ErrorMessage);

        var unsupportedPath = dir.PathFor("notes.txt");
        File.WriteAllText(unsupportedPath, "not an image");
        var unsupported = PrivacyCurtainImageLoader.TryLoad(unsupportedPath, diagnostics.Add);
        Assert.False(unsupported.HasImage);
        Assert.Contains("Unsupported", unsupported.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var emptyPath = dir.PathFor("empty.png");
        File.WriteAllBytes(emptyPath, Array.Empty<byte>());
        var empty = PrivacyCurtainImageLoader.TryLoad(emptyPath, diagnostics.Add);
        Assert.False(empty.HasImage);
        Assert.Contains("empty", empty.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var corruptPath = dir.PathFor("corrupt.png");
        File.WriteAllBytes(corruptPath, [1, 2, 3, 4, 5, 6, 7, 8]);
        var corrupt = PrivacyCurtainImageLoader.TryLoad(corruptPath, diagnostics.Add);
        Assert.False(corrupt.HasImage);
        Assert.NotNull(corrupt.ErrorMessage);

        var unc = PrivacyCurtainImageLoader.TryLoad(@"\\server\share\curtain.png", diagnostics.Add);
        Assert.False(unc.HasImage);
        Assert.Contains("local file path", unc.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(5, diagnostics.Count);
    }

    [Fact]
    public void VisualOptions_LoadFromThemePath_ReturnsSavedCurtainOrFallsBackToDefaultBlack()
    {
        using var dir = new TempUiDirectory("curtain-options");
        var themePath = dir.PathFor("theme.json");

        var missing = PrivacyCurtainVisualOptions.LoadFromThemePath(themePath);
        Assert.Equal(PrivacyCurtainVisualOptions.DefaultBlack, missing);

        var imagePath = dir.PathFor("overlay.gif");
        UiThemeStore.Save(themePath, UiTheme.Dark with
        {
            CurtainImagePath = $"  {imagePath}  ",
            CurtainImageScaleMode = CurtainImageScaleMode.Stretch,
            CurtainMonitorScope = CurtainMonitorScope.PrimaryOnly,
        });

        var loaded = PrivacyCurtainVisualOptions.LoadFromThemePath(themePath);
        Assert.Equal(imagePath, loaded.ImagePath);
        Assert.Equal(CurtainImageScaleMode.Stretch, loaded.ScaleMode);
        Assert.Equal(CurtainMonitorScope.PrimaryOnly, loaded.MonitorScope);
    }

    [Fact]
    public void SelectTargetScreens_FiltersPrimaryOrAllCleanlyWithoutShowingWindows()
    {
        Assert.Empty(WindowsPrivacyCurtainSurface.SelectTargetScreens(
            Array.Empty<System.Windows.Forms.Screen>(),
            null,
            CurtainMonitorScope.AllMonitors));

        var allScreens = System.Windows.Forms.Screen.AllScreens;
        if (allScreens.Length > 0)
        {
            var allSelected = WindowsPrivacyCurtainSurface.SelectTargetScreens(
                allScreens,
                System.Windows.Forms.Screen.PrimaryScreen,
                CurtainMonitorScope.AllMonitors);
            Assert.Equal(allScreens.Length, allSelected.Length);

            var primarySelected = WindowsPrivacyCurtainSurface.SelectTargetScreens(
                allScreens,
                System.Windows.Forms.Screen.PrimaryScreen,
                CurtainMonitorScope.PrimaryOnly);
            Assert.Single(primarySelected);
            Assert.Same(System.Windows.Forms.Screen.PrimaryScreen ?? allScreens[0], primarySelected[0]);
        }
    }
}
