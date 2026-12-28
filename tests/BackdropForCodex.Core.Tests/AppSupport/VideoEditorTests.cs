using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.Core.Tests.Infrastructure;
using Windows.Media.Editing;
using Windows.Storage;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed class VideoEditorTests
{
    private static readonly ArtworkSize Landscape = new(160, 96);
    private static readonly ArtworkSize Portrait = new(96, 160);
    private static readonly VideoEdits Trim = new(
        TimeSpan.FromSeconds(.5), TimeSpan.FromSeconds(2.5), 200, false, 100, 0);

    [Fact]
    public void FocusReturnsToStartWithoutQuantizingTheCropToWholePercentages()
    {
        var photo = new PhotoEdits { FocusX = 5, FocusY = 80 };
        var clip = Trim with { MoveFocus = true };
        Assert.Equal(TimeSpan.FromSeconds(1), clip.Duration);
        Assert.Equal((5d, 80d), clip.FocusAt(photo, TimeSpan.Zero));
        Assert.Equal((5d, 80d), clip.FocusAt(photo, clip.Start));
        Assert.Equal((100d, 0d), clip.FocusAt(photo, TimeSpan.FromSeconds(1.5)));
        Assert.Equal((5d, 80d), clip.FocusAt(photo, clip.End));
        var quarter = clip.FocusAt(photo, TimeSpan.FromSeconds(1));
        Assert.Equal(52.5, quarter.X, 6);
        Assert.Equal(40, quarter.Y, 6);
        Assert.Equal(quarter.X, clip.FocusAt(photo, TimeSpan.FromSeconds(2)).X, 6);
        Assert.Equal((5d, 80d), Trim.FocusAt(photo, TimeSpan.FromSeconds(1.5)));
    }

    [Fact]
    public void RejectsInvalidClipsBeforeDecoding()
    {
        var duration = TimeSpan.FromSeconds(3);
        Assert.Equal(TimeSpan.MaxValue, (Trim with { End = TimeSpan.MaxValue, Speed = 25 }).Duration);
        foreach (var invalid in new[]
        {
            Trim with { Start = TimeSpan.FromTicks(-1) }, Trim with { End = Trim.Start },
            Trim with { End = duration + TimeSpan.FromTicks(1) }, Trim with { Speed = 0 },
            Trim with { Speed = 24 }, Trim with { Speed = 301 },
            Trim with { EndX = -1 }, Trim with { EndY = 101 },
        })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => invalid.Validate(duration));
        }
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task CancelingTheFilmstripLeavesTheNewPreviewAndEncoderUsable()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-video-queue-");
        try
        {
            using var source = await VideoArtwork.OpenAsync(await MakeVideoAsync(directory), default);
            var path = Path.Combine(directory.FullName, "export.mp4");
            using var obsolete = new CancellationTokenSource();
            var export = VideoEditor.ExportAsync(source, new(), Trim, Portrait, path, false, null, default);
            var filmstrip = Enumerable.Range(0, 10).Select(index => VideoEditor.RenderAsync(
                source, new PhotoEdits { Blur = 8 }, Trim, TimeSpan.FromSeconds(index * .29),
                Landscape, obsolete.Token)).ToArray();
            var live = AtAsync(source, .1);
            await obsolete.CancelAsync();
            try
            {
                await Task.WhenAll(filmstrip);
            }
            catch (OperationCanceledException) when (obsolete.IsCancellationRequested)
            {
                // Already completed thumbnails may have won the race with cancellation.
            }

            Assert.All(filmstrip, task => Assert.True(task.IsCanceled || task.IsCompletedSuccessfully));
            AssertColor(await live, 24, 24, 255, 0, 255);
            await export;
            using var result = await VideoArtwork.OpenAsync(path, default);
            AssertColor(await AtAsync(result, .75), 24, 24, 0, 255, 255);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                VideoEditor.ExportAsync(source, new(), Trim, new(64, 3850), path, true, null, default));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                VideoEditor.ExportAsync(source, new(), Trim, new(65, 64), path, true, null, default));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                VideoEditor.ExportAsync(source, new(), Trim with { End = Trim.Start + TimeSpan.FromTicks(1) },
                    Portrait, path, true, null, default));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task NativeExportTrimsSpeedsAndTransformsTheSameFramesAsThePreview()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-video-edit-");
        try
        {
            var sourcePath = await MakeVideoAsync(directory);
            var targetPath = Path.Combine(directory.FullName, "portrait.mp4");
            using var source = await VideoArtwork.OpenAsync(sourcePath, default);
            var edits = new PhotoEdits { QuarterTurns = 1, Mirror = true, Brightness = 8 };
            var preview = await VideoEditor.RenderAsync(source, edits, Trim, TimeSpan.FromSeconds(1), Portrait, default);
            Assert.True(preview.IsFrozen);
            Assert.Equal(Portrait.Width, preview.PixelWidth);
            Assert.Equal(Portrait.Height, preview.PixelHeight);
            AssertColor(preview, 16, 24, 255, 20, 20);
            AssertColor(preview, 80, 24, 20, 255, 20);
            AssertColor(preview, 16, 125, 20, 20, 255);

            await VideoEditor.ExportAsync(source, edits, Trim, Portrait, targetPath, false, null, default);
            var movie = await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(targetPath));
            Assert.Empty(movie.EmbeddedAudioTracks);
            Assert.InRange(movie.OriginalDuration.TotalSeconds, .99, 1.01);
            using var output = await VideoArtwork.OpenAsync(targetPath, default);
            Assert.Equal(Portrait, output.OriginalSize);
            var first = await AtAsync(output, .25);
            AssertColor(first, 16, 24, 255, 20, 20);
            AssertColor(first, 80, 24, 20, 255, 20);
            AssertColor(first, 16, 125, 20, 20, 255);
            AssertColor(await AtAsync(output, .75), 16, 24, 20, 255, 255);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task SlowMotionFocusRoundTripCancellationAndOriginalProtection()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-video-loop-");
        try
        {
            var path = await MakeVideoAsync(directory);
            var original = await File.ReadAllBytesAsync(path);
            var target = Path.Combine(directory.FullName, "loop.mp4");
            var size = new ArtworkSize(64, 64);
            var edits = new PhotoEdits { Zoom = 150, FocusX = 0, FocusY = 0 };
            var clip = Trim with { End = TimeSpan.FromSeconds(1.5), Speed = 50, MoveFocus = true };
            using var source = await VideoArtwork.OpenAsync(path, default);
            var identity = source.FileIdentity;
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                VideoEditor.ExportAsync(source, edits, clip, size, path, true, null, default));
            await File.WriteAllTextAsync(target, "preserve");
            using var cancel = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                VideoEditor.ExportAsync(source, edits, clip, size, target, true, new StopExport(cancel), cancel.Token));
            Assert.Equal("preserve", await File.ReadAllTextAsync(target));
            Assert.Equal(2, directory.GetFiles().Length);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                VideoEditor.RenderAsync(source, edits, clip, TimeSpan.Zero, size, cancel.Token));

            await VideoEditor.ExportAsync(source, edits, clip, size, target, true, null, default);
            using var result = await VideoArtwork.OpenAsync(target, default);
            Assert.InRange(result.Duration.TotalSeconds, 1.99, 2.01);
            AssertColor(await AtAsync(result, .05), 32, 20, 255, 0, 0);
            AssertColor(await AtAsync(result, 1), 32, 20, 0, 0, 255);
            AssertColor(await AtAsync(result, 1.95), 32, 20, 255, 0, 0);
            source.Dispose();
            var moved = Path.Combine(directory.FullName, "moved.mp4");
            File.Move(path, moved);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ArtworkMovie.ExportFramesAsync(moved, size, 24, Paint, true, null, default, identity));
            Assert.Equal(original, await File.ReadAllBytesAsync(moved));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<string> MakeVideoAsync(DirectoryInfo directory)
    {
        var path = Path.Combine(directory.FullName, "source.mp4");
        await ArtworkMovie.ExportFramesAsync(path, Landscape, 72, Paint, false, null, default);
        return path;
    }

    // Three seconds of distinct cuts. The trim removes the two magenta ends.
    private static void Paint(int index, int[] pixels)
    {
        for (var y = 0; y < Landscape.Height; y++)
        {
            for (var x = 0; x < Landscape.Width; x++)
            {
                var color = index switch
                {
                    < 12 or >= 60 => 0xff00ff,
                    >= 36 => 0x00ffff,
                    _ when x >= Landscape.Width / 2 => 0x0000ff,
                    _ when y >= Landscape.Height / 2 => 0x00ff00,
                    _ => 0xff0000,
                };
                pixels[y * Landscape.Width + x] = color | unchecked((int)0xff000000);
            }
        }
    }

    private static Task<BitmapSource> AtAsync(VideoArtwork source, double seconds) =>
        VideoEditor.RenderAsync(source, new(), Trim with { Start = TimeSpan.Zero, End = source.Duration, Speed = 100 },
            TimeSpan.FromSeconds(seconds), source.OriginalSize, default);

    private static void AssertColor(BitmapSource image, int x, int y, int r, int g, int b)
    {
        var pixel = new byte[4];
        image.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixel, 4, 0);
        Assert.InRange((int)pixel[2], r - 32, r + 32);
        Assert.InRange((int)pixel[1], g - 32, g + 32);
        Assert.InRange((int)pixel[0], b - 32, b + 32);
        Assert.Equal(255, pixel[3]);
    }

    private sealed class StopExport(CancellationTokenSource cancel) : IProgress<int>
    {
        public void Report(int value) => cancel.Cancel();
    }
}
