using System.IO;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Tests.Infrastructure;
using Windows.Media.Editing;
using Windows.Storage;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class WallpaperStudioMotionTests
{
    [Fact]
    public void EachPatternMakesACompleteLoopWithItsOwnAmplitude()
    {
        foreach (var pattern in Enum.GetValues<ArtworkPattern>())
        {
            var recipe = ArtworkRecipe.For(pattern);
            var start = Pixels(recipe, 0, 65);
            var quarter = Pixels(recipe, 0.25, 65);
            Assert.Equal(start, Pixels(recipe, 1, 65));
            Assert.Equal(quarter, Pixels(recipe, 2.25, 65));
            Assert.NotEqual(start, quarter);
            Assert.NotEqual(quarter, Pixels(recipe, 0.25, 15));
            Assert.Equal(Pixels(recipe, 0, 0), Pixels(recipe, 0.25, 0));
        }
    }

    [Fact]
    public void StudioAnimatesOnlyWhileVisibleAndPreservesModeInHistory()
    {
        StaTest.Run(() =>
        {
            using var studio = new WallpaperStudioViewModel(
                new AppTextProvider(), ArtworkRecipe.For(ArtworkPattern.Aurora), ArtworkSize.Sizes[0]);
            Assert.True(studio.Still);
            studio.Animated = true;
            studio.BeginAdjustment();
            studio.Speed = 120;
            studio.Speed = 200;
            studio.EndAdjustment();
            studio.Strength = 40;
            Assert.Equal(3, studio.Motion.Duration);
            studio.Undo();
            Assert.Equal(60, studio.Strength);
            studio.Undo();
            Assert.Equal(100, studio.Speed);
            studio.Undo();
            Assert.True(studio.Still);
            studio.Redo();
            Assert.True(studio.Animated);
            StaTest.PumpUntil(() => studio.PreviewReady.IsCompleted);
            Assert.False(studio.Preview is WriteableBitmap);
            studio.SetPreviewVisibility(true);
            StaTest.PumpUntil(() => studio.Preview is WriteableBitmap);
            Assert.Equal(640, studio.Preview!.PixelWidth);
            studio.SetPreviewVisibility(false);
            studio.Pattern = studio.Patterns[(int)ArtworkPattern.Washi];
            StaTest.PumpUntil(() => studio.PreviewReady.IsCompleted);
            Assert.False(studio.Preview is WriteableBitmap);
            Assert.Null(studio.Error);
        });
    }

    [Fact]
    public async Task InvalidOrCancelledRequestsCannotPublish()
    {
        var recipe = ArtworkRecipe.For(ArtworkPattern.Orbit);
        var motion = new ArtworkMotion(true, 200, 50);
        var size = new ArtworkSize(320, 180);
        var directory = Directory.CreateTempSubdirectory("Backdrop-studio-movie-");
        var destination = Path.Combine(directory.FullName, "previous.mp4");
        try
        {
            await File.WriteAllTextAsync(destination, "keep");
            await Assert.ThrowsAsync<IOException>(() =>
                ArtworkMovie.ExportAsync(destination, recipe, size, motion, false, null, default));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ArtworkMovie.ExportAsync(destination + ".png", recipe, size, motion, true, null, default));
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ArtworkMovie.ExportAsync(destination, recipe, size, motion, true, null, canceled.Token));
            Assert.Throws<ArgumentOutOfRangeException>(() => (motion with { Speed = 0 }).Validate());
            Assert.Throws<ArgumentOutOfRangeException>(() => (motion with { Strength = 101 }).Validate());
            Assert.Equal("keep", await File.ReadAllTextAsync(destination));
            Assert.Single(directory.GetFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task LocalMp4DecodesInWindowsAndCancellationPreservesEarlierFile()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-studio-movie-");
        var destination = Path.Combine(directory.FullName, "moon.mp4");
        var recipe = ArtworkRecipe.For(ArtworkPattern.Lake);
        var motion = new ArtworkMotion(true, 200, 75);
        var size = new ArtworkSize(320, 180);
        try
        {
            await File.WriteAllTextAsync(destination, "keep");
            using var cancel = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ArtworkMovie.ExportAsync(
                destination, recipe, size, motion, true, new StopAfterFirstFrame(cancel), cancel.Token));
            Assert.Equal("keep", await File.ReadAllTextAsync(destination));
            Assert.Single(directory.GetFiles());

            await ArtworkMovie.ExportAsync(destination, recipe, size, motion, true, null, default);
            var buffer = await File.ReadAllBytesAsync(destination);
            Assert.Equal("ftyp"u8.ToArray(), buffer[4..8]);
            Assert.True(buffer.AsSpan().IndexOf("avc1"u8) > 0);
            var file = await StorageFile.GetFileFromPathAsync(destination);
            var clip = await MediaClip.CreateFromFileAsync(file);
            Assert.InRange(clip.OriginalDuration.TotalSeconds, 2.99, 3.01);
            var composition = new MediaComposition();
            composition.Clips.Add(clip);
            using var image = await composition.GetThumbnailAsync(
                TimeSpan.FromSeconds(1), size.Width, size.Height, VideoFramePrecision.NearestFrame);
            var decoded = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(image);
            Assert.Equal((uint)size.Width, decoded.PixelWidth);
            Assert.Equal((uint)size.Height, decoded.PixelHeight);
            composition.Clips.Clear();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class StopAfterFirstFrame(CancellationTokenSource cancellation) : IProgress<int>
    {
        public void Report(int value) => cancellation.Cancel();
    }

    private static int[] Pixels(ArtworkRecipe recipe, double turns, int strength)
    {
        var pixels = new int[160 * 90];
        ArtworkRenderer.DrawPixels(recipe, 160, 90, new MotionFrame(turns, strength), pixels, default);
        return pixels;
    }
}
