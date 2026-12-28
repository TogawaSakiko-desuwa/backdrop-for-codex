using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class StudioViewportFilmTests
{
    [Fact]
    public void LongClipCellsCoverOnlyTheViewportAndReuseSourceAlignedCentersWhenPanning()
    {
        var duration = TimeSpan.FromMinutes(30);
        var first = ViewportFilmPlan.Create(duration, .72, 1d / 128, 1200);
        var second = ViewportFilmPlan.Create(duration, .721, 1d / 128, 1200);
        var slots = first.Slots().ToArray();

        Assert.Equal(TimeSpan.FromMinutes(21.6).Ticks, slots[0].Start);
        Assert.Equal(first.End, slots[^1].End);
        Assert.InRange(slots.Length, 13, ViewportFilmPlan.MaximumTiles);
        Assert.All(slots, slot =>
        {
            Assert.InRange(slot.Position.Ticks, slot.Start, slot.End - 1);
            Assert.InRange(slot.End - slot.Start, 1, TimeSpan.TicksPerSecond * 2);
        });
        Assert.All(slots.Zip(slots.Skip(1)), pair => Assert.Equal(pair.First.End, pair.Second.Start));
        Assert.NotEmpty(slots.Intersect(second.Slots()));
    }

    [Theory]
    [InlineData(-.01, .125, 0, 115)]
    [InlineData(.96, .125, 960, 1000)]
    [InlineData(.6, .001, 600, 601)]
    public void EdgeCellsStayInsideSourceAndViewport(double start, double span, int expectedStart, int expectedEnd)
    {
        var plan = ViewportFilmPlan.Create(TimeSpan.FromSeconds(1), start, span, 3000);
        var slots = plan.Slots().ToArray();
        Assert.Equal(TimeSpan.FromMilliseconds(expectedStart).Ticks, slots[0].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(expectedEnd).Ticks, slots[^1].End);
        Assert.InRange(slots.Length, 1, ViewportFilmPlan.MaximumTiles);
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task ZoomAndPanReplaceOverviewWithAlignedSourceFramesAfterInteraction()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-ViewportFilm-");
        try
        {
            var path = Path.Combine(folder.FullName, "source.mp4");
            var size = new ArtworkSize(160, 96);
            var count = ArtworkMotion.FrameRate * 6;
            await ArtworkMovie.ExportFramesAsync(path, size, count,
                (index, pixels) => Array.Fill(pixels, unchecked((int)0xff002020) | (16 + index * 220 / count) << 16),
                false, null, default);
            using var video = await VideoArtwork.OpenAsync(path, default);
            StaTest.Run(() => CheckTimeline(video));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void CheckTimeline(VideoArtwork video)
    {
        using var model = new WallpaperStudioViewModel(new AppTextProvider(), ArtworkRecipe.For(ArtworkPattern.Lake),
            video.OriginalSize, video: video);
        model.SetPreviewVisibility(true);
        var timeline = new StudioTimeline { DataContext = model };
        var window = new Window
        {
            Style = null,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Width = 800,
            Height = 140,
            Left = -20000,
            Top = -20000,
            Opacity = 0,
            ShowActivated = false,
            ShowInTaskbar = false,
            Content = timeline,
        };
        try
        {
            window.Show();
            StaTest.PumpUntil(() => timeline.IsLoaded && model.VideoFrames.Count == 10);
            var overview = model.VideoFrames;

            var progress = new List<int>();
            model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(model.ViewportFilm))
                {
                    progress.Add(model.ViewportFilm.Count);
                }
            };
            var ticks = timeline.Ruler.Children.OfType<System.Windows.Shapes.Rectangle>().ToArray();
            timeline.ZoomAt(4, .5);
            timeline.PanBy(.8);
            timeline.PanBy(-.35);
            timeline.UpdateLayout();
            Assert.Empty(model.ViewportFilm);
            StaTest.PumpUntil(() => CoversViewport(timeline, model));
            Assert.Contains(progress, count => count > 0 && count < model.ViewportFilm.Count);
            Assert.NotEmpty(ticks.Intersect(timeline.Ruler.Children.OfType<System.Windows.Shapes.Rectangle>()));
            AssertVisibleFrames(timeline, model);
            var first = model.ViewportFilm;

            timeline.PanBy(.55);
            Assert.Same(first, model.ViewportFilm);
            model.Playing = true;
            PumpPastDebounce();
            Assert.True(model.Playing);
            Assert.True(model.Position > 0);
            Assert.Same(first, model.ViewportFilm);

            model.Playing = false;
            model.Position = model.SourceSeconds / 2;
            StaTest.PumpUntil(() => model.PreviewReady.IsCompleted);
            StaTest.PumpUntil(() => !ReferenceEquals(first, model.ViewportFilm) && CoversViewport(timeline, model));
            AssertVisibleFrames(timeline, model);
            Assert.Null(model.Error);

            timeline.PanBy(.55);
            timeline.Fit.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpPastDebounce();
            Assert.Equal(1, timeline.Zoom);
            Assert.Same(overview, model.VideoFrames);
            Assert.Empty(model.ViewportFilm);
            Assert.Empty(timeline.ViewportFrames.Children);

            timeline.ZoomAt(4, .5);
            window.Content = null;
            StaTest.PumpUntil(() => !timeline.IsLoaded);
            PumpPastDebounce();
            Assert.Empty(model.ViewportFilm);
        }
        finally
        {
            window.Close();
        }
    }

    private static bool CoversViewport(StudioTimeline timeline, WallpaperStudioViewModel model)
    {
        var frames = model.ViewportFilm;
        if (frames.Count == 0)
        {
            return false;
        }

        var scale = timeline.Film.ActualWidth / model.VideoDuration.Ticks;
        var left = timeline.Film.TranslatePoint(default, timeline.Viewport).X;
        return Math.Abs(left + frames[0].Slot.Start * scale) < .01 &&
            Math.Abs(left + frames[^1].Slot.End * scale - timeline.Viewport.ActualWidth) < .01 &&
            frames.Zip(frames.Skip(1)).All(pair => pair.First.Slot.End == pair.Second.Slot.Start);
    }

    private static void AssertVisibleFrames(StudioTimeline timeline, WallpaperStudioViewModel model)
    {
        timeline.UpdateLayout();
        var frames = model.ViewportFilm;
        Assert.InRange(frames.Count, 8, ViewportFilmPlan.MaximumTiles);
        Assert.Equal(frames.Count, timeline.ViewportFrames.Children.Count);
        var first = Assert.IsType<Border>(timeline.ViewportFrames.Children[0]);
        var last = Assert.IsType<Border>(timeline.ViewportFrames.Children[^1]);
        Assert.Equal(0, first.TranslatePoint(default, timeline.Viewport).X, 2);
        Assert.Equal(timeline.Viewport.ActualWidth, last.TranslatePoint(new Point(last.Width, 0), timeline.Viewport).X, 2);

        var scale = timeline.Film.ActualWidth / model.VideoDuration.Ticks;
        var pixel = new byte[4];
        for (var i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            var tile = Assert.IsType<Border>(timeline.ViewportFrames.Children[i]);
            Assert.Equal(frame.Slot.Start * scale, Canvas.GetLeft(tile), 3);
            Assert.Equal((frame.Slot.End - frame.Slot.Start) * scale, tile.Width, 3);
            Assert.Same(frame.Image, Assert.IsType<ImageBrush>(tile.Background).ImageSource);
            Assert.True(frame.Image.IsFrozen);
            frame.Image.CopyPixels(new Int32Rect(80, 45, 1, 1), pixel, 4, 0);
            var expectedRed = 16 + 220 * frame.Slot.Position.TotalSeconds / model.SourceSeconds;
            Assert.InRange(pixel[2], expectedRed - 9, expectedRed + 9);
        }
    }

    private static void PumpPastDebounce()
    {
        var settled = Task.Delay(300);
        StaTest.PumpUntil(() => settled.IsCompleted);
    }
}
