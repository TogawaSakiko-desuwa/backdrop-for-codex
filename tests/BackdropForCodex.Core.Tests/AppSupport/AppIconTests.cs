using System.Windows;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Appearance;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class AppIconTests
{
    [Fact]
    public void ShellAndWorkbenchShareTheMultiSizeIcon()
    {
        StaTest.Run(() =>
        {
            Assert.Equal(32, AppIcon.Small.PixelWidth);
            Assert.Equal(96, AppIcon.Large.PixelWidth);
            var decoder = Assert.IsType<IconBitmapDecoder>(AppIcon.Small.Decoder);
            Assert.Same(decoder, AppIcon.Large.Decoder);

            ReadOnlySpan<int> sizes = [16, 20, 24, 28, 30, 32, 36, 40, 42, 44, 48, 56, 60, 64, 72, 80, 96, 128, 256];
            foreach (var size in sizes)
            {
                var frame = Assert.Single(decoder.Frames, image => image.PixelWidth == size);
                Assert.Equal(size, frame.PixelHeight);
                Assert.Equal(32, frame.Format.BitsPerPixel);
                var pixel = new byte[4];
                frame.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
                Assert.Equal(0, pixel[3]);
                frame.CopyPixels(new Int32Rect(size / 2, size / 2, 1, 1), pixel, 4, 0);
                Assert.Equal(255, pixel[3]);
            }
        });
    }
}
