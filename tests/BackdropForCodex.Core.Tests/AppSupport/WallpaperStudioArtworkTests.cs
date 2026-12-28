using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class WallpaperStudioArtworkTests(ITestOutputHelper output)
{
    [Fact]
    public void EverySceneHasAReproducibleOpaquePreviewThatRespondsToEdits()
    {
        foreach (var pattern in Enum.GetValues<ArtworkPattern>())
        {
            var original = ArtworkRecipe.For(pattern);
            var pixels = RenderPreview(original);
            Assert.Equal(pixels, RenderPreview(original));
            Assert.True(pixels.All(pixel => (pixel >> 24) == -1));
            Assert.True(pixels.Distinct().Count() > 800);
            Assert.NotEqual(pixels, RenderPreview(original with { Variation = 3 }));
            Assert.NotEqual(pixels, RenderPreview(original with { Hue = 35 }));
            Assert.NotEqual(pixels, RenderPreview(original with { Brightness = 20 }));
        }
    }

    [Fact]
    public async Task ThumbnailsMatchEachDesignsRecommendedPalette()
    {
        foreach (var pattern in Enum.GetValues<ArtworkPattern>())
        {
            var thumbnail = await ArtworkThumbnails.GetAsync(pattern);
            Assert.Same(thumbnail, await ArtworkThumbnails.GetAsync(pattern));
            Assert.True(thumbnail.IsFrozen);
            var width = thumbnail.PixelWidth;
            var height = thumbnail.PixelHeight;
            var expected = ArtworkRenderer.Render(ArtworkRecipe.For(pattern), width, height);
            var actualPixels = new int[width * height];
            var expectedPixels = new int[width * height];
            thumbnail.CopyPixels(actualPixels, width * 4, 0);
            expected.CopyPixels(expectedPixels, width * 4, 0);
            Assert.Equal(expectedPixels, actualPixels);
        }
    }

    [Fact]
    public void PreviewRenderingIsCancellableAndRejectsUnboundedRequests()
    {
        var artwork = ArtworkRecipe.For(ArtworkPattern.Ridges);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            ArtworkRenderer.Render(artwork, 1920, 1080, cancel.Token));
        Assert.Throws<ArgumentOutOfRangeException>(() => ArtworkRenderer.Render(artwork, 0, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => ArtworkRenderer.Render(artwork, 4000, 4000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ArtworkRenderer.Render(artwork with { Hue = int.MaxValue }, 160, 90));
    }

    [Fact]
    public void FullSizeArtworkRendersToAFrozenImageAndRoundTripsThroughPng()
    {
        StaTest.Run(() =>
        {
            var recipe = ArtworkRecipe.For(ArtworkPattern.Silk);
            var watch = Stopwatch.StartNew();
            var image = ArtworkRenderer.Render(recipe, 1920, 1080);
            var renderTime = watch.Elapsed;
            using var png = new MemoryStream();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            encoder.Save(png);
            png.Position = 0;
            var decoded = new PngBitmapDecoder(
                png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Assert.True(image.IsFrozen);
            Assert.Equal(1920, decoded.PixelWidth);
            Assert.Equal(1080, decoded.PixelHeight);
            output.WriteLine("1920x1080 render={0} total={1} bytes={2}", renderTime, watch.Elapsed, png.Length);
        });
    }

    [Fact]
    public async Task StudioShowsOnlyTheLatestEditsAndKeepsTheSelectedExportShape()
    {
        var initial = ArtworkRecipe.For(ArtworkPattern.Ridges);
        using var studio = new WallpaperStudioViewModel(
            new AppTextProvider(), initial, ArtworkSize.Sizes[1]);
        var obsolete = studio.PreviewReady;
        studio.Palette = studio.Palettes[(int)ArtworkPalette.Ocean];
        studio.Pattern = studio.Patterns[(int)ArtworkPattern.Silk];
        studio.Vary();
        studio.Size = new ArtworkSize(3440, 1440);
        for (var degree = -40; degree <= 40; degree++)
        {
            studio.Hue = degree;
        }

        studio.Brightness = 18;
        await Task.WhenAll(obsolete, studio.PreviewReady, studio.ThumbnailsReady);
        Assert.Equal(new ArtworkRecipe(
            ArtworkPattern.Silk, ArtworkPalette.Ocean, 1, 40, 18), studio.Recipe);
        Assert.Null(studio.Error);
        Assert.All(studio.Patterns, option => Assert.True(option.Thumbnail?.IsFrozen));
        Assert.All(studio.Palettes, option => Assert.True(option.Sample.IsFrozen));
        var preview = Assert.IsAssignableFrom<BitmapSource>(studio.Preview);
        Assert.Equal(860, preview.PixelWidth);
        Assert.Equal(360, preview.PixelHeight);
        var expected = ArtworkRenderer.Render(studio.Recipe, 860, 360);
        var currentPixels = new int[860 * 360];
        var expectedPixels = new int[860 * 360];
        preview.CopyPixels(currentPixels, 860 * 4, 0);
        expected.CopyPixels(expectedPixels, 860 * 4, 0);
        Assert.Equal(expectedPixels, currentPixels);

        studio.Reset();
        Assert.Equal(ArtworkRecipe.For(ArtworkPattern.Silk), studio.Recipe);
        Assert.Equal(new ArtworkSize(3440, 1440), studio.Size);
        studio.Dispose();
        await studio.PreviewReady;
        Assert.Null(studio.Preview);
        Assert.False(studio.CanEdit);
    }

    [Fact]
    public async Task PngExportHonorsOverwriteCancellationAndTheDestinationExtension()
    {
        var directory = Directory.CreateTempSubdirectory("BackdropStudio-");
        var destination = Path.Combine(directory.FullName, "new-image.png");
        var artwork = ArtworkRecipe.For(ArtworkPattern.Orbit);
        var size = new ArtworkSize(320, 180);
        try
        {
            await File.WriteAllTextAsync(destination, "previous-image");
            await Assert.ThrowsAsync<IOException>(() =>
                ArtworkExporter.ExportPngAsync(destination, artwork, size, false, CancellationToken.None));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ArtworkExporter.ExportPngAsync(destination + ".jpg", artwork, size, false, CancellationToken.None));
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ArtworkExporter.ExportPngAsync(destination, artwork, size, true, canceled.Token));
            Assert.Equal("previous-image", await File.ReadAllTextAsync(destination));
            Assert.Single(directory.GetFiles());

            await ArtworkExporter.ExportPngAsync(destination, artwork, size, true, CancellationToken.None);
            Assert.Single(directory.GetFiles());
            var png = await File.ReadAllBytesAsync(destination);
            Assert.True(png.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static int[] RenderPreview(ArtworkRecipe recipe)
    {
        var image = ArtworkRenderer.Render(recipe, 160, 90);
        Assert.True(image.IsFrozen);
        Assert.Equal(PixelFormats.Bgr32, image.Format);
        var data = new int[160 * 90];
        image.CopyPixels(data, 160 * 4, 0);
        return data;
    }
}
