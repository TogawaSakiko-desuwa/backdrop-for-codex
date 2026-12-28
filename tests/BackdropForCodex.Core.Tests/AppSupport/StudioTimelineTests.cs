using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class StudioTimelineTests
{
    [Theory]
    [InlineData(0, "00:00.00")]
    [InlineData(15.125, "00:15.13")]
    [InlineData(59.999, "01:00.00")]
    [InlineData(3_599.999, "1:00:00.00")]
    [InlineData(90_061.25, "25:01:01.25")]
    [InlineData(double.NaN, "–")]
    public void TimecodeRoundsAcrossBoundariesWithoutWrappingDays(double seconds, string expected) =>
        Assert.Equal(expected, TimelineClock.Format(seconds));

    [Theory]
    [InlineData(640, 90_120.5)]
    [InlineData(640, 98.5)]
    [InlineData(884, 98.5)]
    [InlineData(1024, 95.5)]
    [InlineData(1260, 95.5)]
    public void TimelineShowsNamedNativeRangesAndFitsItsContainer(int width, double duration)
    {
        StaTest.Run(() =>
        {
            var line = new StudioTimeline { DataContext = new Sample(duration) };
            InWindow(line, width, () =>
            {
                Assert.InRange(line.DesiredSize.Height, 100, 122);
                Assert.True(line.IsVisible);
                Assert.InRange(line.ActualWidth, width - 1, width + 1);
                Assert.InRange(line.Film.ActualWidth, width - 72, width);
                Assert.Equal(TimelineClock.Format(duration), line.TotalTime.Text);
                Assert.Equal(TimelineClock.Format(duration / 2), line.OutputTime.Text);
                Assert.NotEmpty(line.Ruler.Children.OfType<System.Windows.Controls.TextBlock>());
                Assert.True(Bounds(line.TotalTime).Right <= Bounds(line.AddKey).Left);
                Assert.True(Bounds(line.RemoveKey).Right <= Bounds(line.ResetButton).Left);
                if (line.TrimValues.IsVisible)
                {
                    Assert.True(Bounds(line.RemoveKey).Right <= Bounds(line.StartTime).Left);
                }

                Assert.True(Bounds(line.ResetButton).Right <= Bounds(line.ZoomOut).Left);
                Assert.True(Bounds(line.ZoomIn).Right <= Bounds(line.OutputLabel).Left);
                Assert.True(Bounds(line.OutputTime).Right <= width);
                foreach (var marker in new[] { line.StartGrip, line.EndGrip, line.Playhead })
                {
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(marker)));
                    Assert.Equal(duration, marker.Maximum);
                    var track = Assert.IsType<Track>(marker.Template.FindName("PART_Track", marker));
                    Assert.InRange(Math.Abs(track.ActualWidth - track.Thumb.ActualWidth - line.Film.ActualWidth), 0, 1);
                }

                line.DataContext = new Sample(duration) { Expanded = true };
                line.UpdateLayout();
                Assert.False(line.Rail.IsVisible);
                Assert.False(line.AddKey.IsVisible);
                Assert.False(line.ZoomIn.IsVisible);
                Assert.True(line.PlayButton.IsVisible);
                line.DataContext = new Sample(duration) { IsVideo = false };
                Assert.False(line.IsVisible);
                Rect Bounds(FrameworkElement view) =>
                    view.TransformToAncestor(line).TransformBounds(new Rect(view.RenderSize));
            });
        });
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task PausingAnExpandedVideoRestoresStillResolutionAtTheSameSourceFrame()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-Pause-");
        try
        {
            var path = Path.Combine(folder.FullName, "pause.mp4");
            await ArtworkMovie.ExportFramesAsync(path, new(1920, 1080), 36, (index, pixels) =>
                Array.Fill(pixels, unchecked((int)0xff00ffff) | (index * 5 << 16)), false, null, default);
            using var source = await VideoArtwork.OpenAsync(path, default);
            StaTest.Run(() =>
            {
                using var model = new WallpaperStudioViewModel(new AppTextProvider(),
                    ArtworkRecipe.For(ArtworkPattern.Lake), source.OriginalSize, video: source)
                { Expanded = true };
                model.SetPreviewVisibility(true);
                StaTest.PumpUntil(() => model.PreviewReady.IsCompleted);
                Assert.Equal(1600, model.Preview!.PixelWidth);
                model.SelectLoop(LoopMode.PingPong);
                StaTest.PumpUntil(() => model.Position > 0 && model.Preview!.PixelWidth == 1080);
                Assert.True(model.Playing);
                var position = model.Position;
                model.Playing = false;
                StaTest.PumpUntil(() => model.PreviewReady.IsCompleted);
                Assert.False(model.Playing);
                Assert.Null(model.Error);
                Assert.Equal(position, model.Position);
                Assert.Equal(1600, model.Preview.PixelWidth);
            });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task FastTrimAndSeekUseSourceSecondsAndRecordOneUndoPerGesture()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-Timeline-");
        try
        {
            var path = Path.Combine(folder.FullName, "Lake.mp4");
            var recipe = ArtworkRecipe.For(ArtworkPattern.Lake);
            await ArtworkMovie.ExportAsync(path, recipe, new ArtworkSize(320, 180),
                new ArtworkMotion(true, 200, 60), false, null, default);
            using var source = await VideoArtwork.OpenAsync(path, default);
            StaTest.Run(() =>
            {
                using var model = new WallpaperStudioViewModel(new AppTextProvider(), recipe, source.OriginalSize, video: source);
                model.SetPreviewVisibility(true);
                var line = new StudioTimeline { DataContext = model };
                InWindow(line, 640, () =>
                {
                    StaTest.PumpUntil(() => model.ThumbnailsReady.IsCompleted);
                    Assert.Equal(10, line.Frames.Items.Count);
                    Assert.All(model.VideoFrames, frame => Assert.True(frame.PixelWidth > 0));
                    var width = line.Film.ActualWidth;
                    var seconds = model.SourceSeconds;
                    var initial = model.Preview;
                    line.PlayButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.True(model.Playing);
                    line.BeginScrub(new Point(-9, 20));
                    Assert.False(model.Playing);
                    for (var i = 1; i <= 80; i++)
                    {
                        line.ScrubTo(width * i / 400 - 9);
                    }

                    line.FinishScrub();
                    Assert.Equal(seconds * .2, model.TrimStart, 5);
                    Assert.Equal(model.TrimStart, model.Position);
                    Assert.Equal(width * .2, line.Before.Width, 3);
                    line.BeginScrub(new Point(width + 9, 25));
                    for (var i = 1; i <= 80; i++)
                    {
                        line.ScrubTo(width * (1 - i / 400d) + 9);
                    }

                    line.FinishScrub();
                    Assert.Equal(seconds * .8, model.TrimEnd, 5);
                    Assert.Equal(model.TrimEnd, model.Position);
                    Assert.Equal(width * .2, line.After.Width, 3);
                    model.Undo();
                    Assert.Equal(seconds, model.TrimEnd, 5);
                    Assert.Equal(seconds * .2, model.TrimStart, 5);
                    model.Undo();
                    Assert.Equal(0, model.TrimStart);
                    Assert.False(model.CanUndo);
                    model.Redo();
                    model.Redo();

                    line.BeginScrub(new Point(width * .8 + 9, 20));
                    line.ScrubTo(-width);
                    Assert.True(model.TrimEnd > model.TrimStart);
                    Assert.Equal(model.TrimEnd, model.Position);
                    line.ScrubTo(width * .8 + 9);
                    line.FinishScrub();
                    model.VideoSpeed = 200;
                    Assert.Equal(22d / ArtworkMotion.FrameRate, model.OutputSeconds, 5);
                    Assert.Equal(TimelineClock.Format(model.OutputSeconds), line.OutputTime.Text);
                    StaTest.PumpUntil(() => model.PreviewReady.IsCompleted);
                    Assert.NotNull(model.Preview);
                    // 0.9 s of output rounds to 22 frames. The right handle previews frame 21,
                    // which is two source-frame intervals earlier than the next output sample.
                    var lastTime = TimeSpan.FromSeconds(model.TrimStart + 21 * 2d / ArtworkMotion.FrameRate);
                    var lastFrame = PhotoArtwork.RenderVideoFrame(source.ReadFrame(lastTime, default), source.OriginalSize,
                        model.Edits, model.Clip!.FocusAt(model.Edits, lastTime), model.Size, default);
                    Assert.Equal(Pixels(lastFrame), Pixels(model.Preview));

                    line.BeginScrub(new Point(width * .25, 25));
                    for (var i = 1; i <= 64; i++)
                    {
                        line.ScrubTo(width * i / 128);
                    }

                    line.FinishScrub();
                    Assert.Equal(seconds * .5, model.Position, 5);
                    StaTest.PumpUntil(() => model.PreviewReady.IsCompleted);
                    Assert.NotNull(model.Preview);
                    Assert.NotSame(initial, model.Preview);
                    Assert.Null(model.Error);
                    var target = TimeSpan.FromSeconds(seconds * .5);
                    var frame = PhotoArtwork.RenderVideoFrame(source.ReadFrame(target, default), source.OriginalSize,
                        model.Edits, model.Clip!.FocusAt(model.Edits, target), model.Size, default);
                    Assert.Equal(Pixels(frame), Pixels(model.Preview));
                    var arrow = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(line)!,
                        Environment.TickCount, Key.Right)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    line.Playhead.RaiseEvent(arrow);
                    Assert.True(arrow.Handled);
                    Assert.Equal(seconds * .5 + .1, model.Position, 5);

                    line.ZoomAt(2, .35);
                    line.UpdateLayout();
                    var expandedWidth = line.Film.ActualWidth;
                    line.BeginScrub(new Point(expandedWidth * .35, 12));
                    line.FinishScrub();
                    Assert.Equal(seconds * .35, model.Position, 5);
                    InsertKeyAtPlayhead(line);
                    Assert.Equal(.25, Assert.Single(model.FocusKeys).Position, 5);
                    line.BeginScrub(new Point(expandedWidth * .35, 34));
                    line.ScrubTo(expandedWidth * .41);
                    line.FinishScrub();
                    Assert.Equal(.35, Assert.Single(model.FocusKeys).Position, 5);
                    Assert.Equal(seconds * .41, model.Position, 5);
                    line.ResetButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(0, model.TrimStart);
                    Assert.Equal(seconds, model.TrimEnd);
                    Assert.Equal(200, model.VideoSpeed);
                    var key = Assert.IsType<System.Windows.Controls.Button>(line.Keys.Children[0]);
                    Assert.Equal(expandedWidth * .35, System.Windows.Controls.Canvas.GetLeft(key) + key.Width / 2, 3);
                });
            });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AnimatedPhotoSupportsPointerZoomKeyframeDragAndReturningToStill()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-PhotoTrack-");
        try
        {
            var path = Path.Combine(folder.FullName, "hills.png");
            var recipe = ArtworkRecipe.For(ArtworkPattern.Lake);
            await ArtworkExporter.ExportPngAsync(path, recipe, new(320, 180), false, default);
            var photo = await PhotoArtwork.OpenAsync(path, default);
            StaTest.Run(() =>
            {
                using var model = new WallpaperStudioViewModel(new AppTextProvider(), recipe, photo.OriginalSize, photo: photo);
                var line = new StudioTimeline { DataContext = model };
                InWindow(line, 760, () =>
                {
                    Assert.False(line.IsVisible);
                    model.SelectEffect(PhotoEffect.Pan);
                    line.UpdateLayout();
                    Assert.True(line.IsVisible);
                    Assert.False(line.StartGrip.IsVisible);
                    Assert.False(line.EndGrip.IsVisible);
                    Assert.False(line.ResetButton.IsVisible);
                    Assert.Equal(6, line.Playhead.Maximum);
                    Assert.NotEmpty(line.Ruler.Children.OfType<System.Windows.Controls.TextBlock>());
                    var width = line.Film.ActualWidth;
                    line.ZoomAt(4, .3);
                    line.UpdateLayout();
                    Assert.Equal(.3, line.ViewStart + .3 / line.Zoom, 5);
                    Assert.Equal(width * 4, line.Film.ActualWidth, 2);
                    Assert.True(line.Overview.IsVisible);
                    line.PanBy(1);
                    Assert.Equal(.475, line.ViewStart, 4);
                    line.Overview.Value = .7;
                    Assert.Equal(.7, line.ViewStart, 4);
                    line.PanBy(-10);
                    Assert.Equal(0, line.ViewStart);
                    line.PanBy(10);
                    Assert.Equal(.75, line.ViewStart);
                    line.Fit.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    line.UpdateLayout();
                    Assert.Equal(1, line.Zoom);
                    Assert.Equal(0, line.ViewStart);
                    Assert.False(line.Overview.IsVisible);
                    foreach (var at in new[] { 1.5, 3, 4.5 })
                    {
                        model.Position = at;
                        InsertKeyAtPlayhead(line);
                    }

                    Assert.Equal(3, line.Keys.Children.Count);
                    line.PreviousKey.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(1, model.SelectedKeyIndex);
                    line.NextKey.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(2, model.SelectedKeyIndex);
                    line.BeginScrub(new Point(width * .5, 33));
                    for (var i = 1; i <= 40; i++)
                    {
                        line.ScrubTo(width * (.5 + i * .0025));
                    }

                    line.FinishScrub();
                    Assert.Equal(.6, model.FocusKeys[1].Position, 4);
                    Assert.Equal(3.6, model.Position, 4);
                    model.Undo();
                    Assert.Equal(.5, model.FocusKeys[1].Position, 4);
                    model.Redo();
                    Assert.Equal(.6, model.FocusKeys[1].Position, 4);
                    line.BeginScrub(new Point(width * .6, 33));
                    line.ScrubTo(width);
                    line.FinishScrub();
                    Assert.True(model.FocusKeys[1].Position < .75);
                    line.RemoveKey.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(2, model.FocusKeys.Count);
                    Assert.Equal(2, line.Keys.Children.Count);
                    model.SelectEffect(PhotoEffect.Still);
                    Assert.False(line.IsVisible);
                    model.Undo();
                    line.UpdateLayout();
                    Assert.True(line.IsVisible);
                    Assert.Equal(2, line.Keys.Children.Count);
                });
            });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task GripsAndEndpointKeysHaveSeparateDragTargets()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-Timeline-Grips-");
        try
        {
            var path = Path.Combine(folder.FullName, "lake.mp4");
            var recipe = ArtworkRecipe.For(ArtworkPattern.Lake);
            await ArtworkMovie.ExportAsync(path, recipe, new ArtworkSize(320, 180),
                new ArtworkMotion(true, 200, 60), false, null, default);
            using var source = await VideoArtwork.OpenAsync(path, default);
            StaTest.Run(() =>
            {
                using var model = new WallpaperStudioViewModel(new AppTextProvider(), recipe, source.OriginalSize, video: source);
                var line = new StudioTimeline { DataContext = model };
                InWindow(line, 880, () =>
                {
                    model.CreateFocusPath();
                    line.UpdateLayout();
                    var keys = model.FocusKeys.ToArray();
                    var width = line.Film.ActualWidth;
                    var seconds = model.SourceSeconds;
                    // Grab the lower half of the dark stripe, next to the endpoint diamond.
                    var y = line.StartGrip.ActualHeight * .7;
                    line.BeginScrub(new Point(-9, y));
                    line.ScrubTo(width * .2 - 9);
                    line.FinishScrub();
                    Assert.Equal(.2 * seconds, model.TrimStart, 5);
                    line.BeginScrub(new Point(width + 9, y));
                    line.ScrubTo(width * .8 + 9);
                    line.FinishScrub();
                    Assert.Equal(.8 * seconds, model.TrimEnd, 5);
                    Assert.Equal(keys, model.FocusKeys);
                    line.UpdateLayout();
                    var lane = line.Keys.TranslatePoint(default, line.Film).Y;
                    Assert.True(lane >= line.StartGrip.ActualHeight);
                    Assert.True(lane >= line.EndGrip.ActualHeight);
                    line.BeginScrub(new Point(width * .2 - 5, lane + 10));
                    line.ScrubTo(width * .35 - 5);
                    line.FinishScrub();
                    Assert.Equal(.25, model.FocusKeys[0].Position, 5);
                    Assert.Equal(.2 * seconds, model.TrimStart, 5);
                });
            });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task TimelineStartsAnEditableFocusPathBeforeInsertingIndividualKeys()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-PhotoTrack-");
        try
        {
            var path = Path.Combine(folder.FullName, "hills.png");
            var recipe = ArtworkRecipe.For(ArtworkPattern.Lake);
            await ArtworkExporter.ExportPngAsync(path, recipe, new(320, 180), false, default);
            var photo = await PhotoArtwork.OpenAsync(path, default);
            StaTest.Run(() =>
            {
                using var model = new WallpaperStudioViewModel(new AppTextProvider(), recipe, photo.OriginalSize, photo: photo);
                var line = new StudioTimeline { DataContext = model };
                InWindow(line, 840, () =>
                {
                    model.SelectEffect(PhotoEffect.Pan);
                    model.Playing = false;
                    model.Position = 1.5;
                    line.UpdateLayout();
                    var label = line.AddLabel.Text;
                    Assert.False(string.IsNullOrWhiteSpace(label));
                    Assert.Equal(label, AutomationProperties.GetName(line.AddKey));
                    line.AddKey.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    line.UpdateLayout();
                    Assert.Equal(2, model.FocusKeys.Count);
                    Assert.NotEqual(model.FocusKeys[0].X, model.FocusKeys[1].X);
                    Assert.Equal(0, model.SelectedKeyIndex);
                    Assert.True(model.FocusMode);
                    Assert.NotEqual(label, line.AddLabel.Text);
                    Assert.Equal(line.AddLabel.Text, AutomationProperties.GetName(line.AddKey));
                    model.Position = 3;
                    line.AddKey.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(3, model.FocusKeys.Count);
                    Assert.Equal(.5, model.FocusKeys[1].Position);
                    model.Undo();
                    model.Undo();
                    line.UpdateLayout();
                    Assert.Empty(model.FocusKeys);
                    Assert.Equal(label, line.AddLabel.Text);
                });
            });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void InsertKeyAtPlayhead(StudioTimeline line)
    {
        var insert = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(line)!,
            Environment.TickCount, Key.Insert)
        { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        line.Playhead.RaiseEvent(insert);
        Assert.True(insert.Handled);
    }

    private static byte[] Pixels(BitmapSource image)
    {
        var stride = image.PixelWidth * 4;
        var bytes = new byte[stride * image.PixelHeight];
        image.CopyPixels(bytes, stride, 0);
        return bytes;
    }

    private static void InWindow(StudioTimeline line, int width, Action check)
    {
        var window = new Window
        {
            Style = null,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Width = width,
            Height = 130,
            Left = -20000,
            Top = -20000,
            ShowActivated = false,
            ShowInTaskbar = false,
            // Windows can cap a top-level window at the runner's desktop width.
            // Give the timeline its own layout slot so wide cases still exercise the full toolbar.
            Content = new Border { Width = width, Child = line },
        };
        try
        {
            window.Show();
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            check();
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class Sample(double duration)
    {
        public bool IsVideo { get; init; } = true;
        public bool HasTimeline => IsVideo;
        public bool Expanded { get; init; }
        public bool KeySelected { get; init; }
        public bool CanAddKey { get; init; } = true;
        public bool CanRestoreFocusPath { get; init; }
        public bool HasFocusKeys { get; init; }
        public bool CanEdit { get; } = true;
        public bool Playing { get; set; }
        public double SourceSeconds { get; } = duration;
        public double TrimStart { get; set; }
        public double TrimEnd { get; set; } = duration;
        public double Position { get; set; }
        public double OutputSeconds { get; } = duration / 2;
        public IReadOnlyList<BitmapSource> VideoFrames { get; } = [];
    }
}
