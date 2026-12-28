using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class WallpaperPreviewStudioTests
{
    [Fact]
    public void StudioFramesUseTheSameCropThemeAndGlassWithoutFileOrVideoPlayback()
    {
        StaTest.Run(() =>
        {
            var reads = new PreviewService();
            var editor = new WallpaperEditorViewModel(new AppTextProvider(), reads) { SelectedArea = 1 };
            editor.SelectedBlur = 8;
            editor.SelectedOpacity = .52;
            editor.SetTint(true, 0x887766);
            var frame = Frame(0);
            var view = new WallpaperPreviewView(reads, reads)
            {
                DataContext = editor,
                MediaPath = Path.GetFullPath("unused.webm"),
                MediaKind = MediaKind.Video,
                StudioFrame = frame,
                SurfaceMinimumHeight = 0,
                CanAdjustFocus = true,
                Appearance = editor.Appearance,
                IsLightPreview = true,
                LightOverlay = .26,
                FocusX = 1,
            };
            view.SelectViewport(new Size(960, 600));
            var window = Host(view);
            try
            {
                window.Show();
                StaTest.PumpUntil(() => view.HasMediaPreview && view.GlassBlurClipHost.Children.Count == 2);
                Assert.Same(frame, view.ImagePreview.Source);
                Assert.True(view.PreviewChromeLayer.IsVisible);
                Assert.Equal(.52, view.LeftGlassSurface.Opacity);
                Assert.Equal(.26, view.PreviewThemeOverlay.Opacity);
                var color = Assert.IsType<SolidColorBrush>(view.PreviewThemeOverlay.Background).Color;
                Assert.Equal(Color.FromRgb(0x88, 0x77, 0x66), color);
                Assert.False(view.EmptyPreview.IsVisible || view.UnavailablePreview.IsVisible ||
                    view.StaticPreviewPill.IsVisible || view.FocusInteractionSurface.IsVisible);
                Assert.Equal(1.6, view.ViewportRatio);
                Assert.Equal(new Size(960, 600), view.SelectedViewport);
                Assert.True(Canvas.GetLeft(view.ImagePreview) < 0);
                view.FocusX = 0;
                Assert.Equal(0, Canvas.GetLeft(view.ImagePreview));
                view.Fit = WallpaperFit.Contain;
                Assert.True(Canvas.GetTop(view.ImagePreview) > 0);
                view.IsComparing = true;
                view.IsComparing = false;
                view.ShowCurrentFocus();
                view.SetDropTargetVisible(true);
                Assert.False(view.FocusInteractionSurface.IsVisible || view.DropOverlay.IsVisible);
                Assert.Equal(0, view.FocusGuideOverlay.Opacity);
                Assert.Equal(0, view.FocusIndicator.Opacity);
                view.MediaRevision++;
                var layer = view.GlassBlurClipHost.Children[1];
                var second = Frame(255);
                view.StudioFrame = second;
                Assert.Same(second, view.ImagePreview.Source);
                Assert.Same(layer, view.GlassBlurClipHost.Children[1]);
                Assert.Null(view.VideoPreview.Source);
                view.StudioFrame = null;
                Assert.Null(view.ImagePreview.Source);
                Assert.False(view.HasMediaPreview);
                Assert.True(view.EmptyPreview.IsVisible);
                Assert.Equal(0, reads.Count);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SmartPreviewSamplesTheLatestFrameWithoutDraftChangesAndReleasesOnUnload()
    {
        StaTest.Run(() =>
        {
            var editor = new WallpaperEditorViewModel(new AppTextProvider())
            {
                AutomaticReadability = true,
                DarkOverlay = .41,
                BlurPx = 21,
            };
            var edits = 0;
            editor.DraftChanged += (_, _) => edits++;
            var view = new WallpaperPreviewView { DataContext = editor, StudioFrame = Frame(0) };
            view.SetBinding(WallpaperPreviewView.DarkOverlayProperty, new Binding(nameof(editor.EffectiveDarkOverlay)));
            var window = Host(view);
            try
            {
                window.Show();
                StaTest.PumpUntil(() => view.HasMediaPreview && view.DarkOverlay < .1);
                var black = Frame(0);
                var white = Frame(255);
                for (var i = 0; i < 60; i++)
                {
                    view.StudioFrame = i % 2 == 0 ? black : white;
                }

                Assert.InRange(editor.EffectiveDarkOverlay, 0, .1);
                StaTest.PumpUntil(() => view.DarkOverlay > .5);
                Assert.Equal(0, edits);
                view.StudioFrame = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
                StaTest.PumpUntil(() => view.DarkOverlay == editor.DarkOverlay);
                Assert.Equal(21, editor.SharedGlass.BlurPx);
                Assert.Equal(0, edits);
                view.StudioFrame = black;
                window.Content = null;
                StaTest.PumpUntil(() => !view.IsLoaded);
                Assert.Null(view.ImagePreview.Source);
                Assert.Equal(editor.DarkOverlay, editor.EffectiveDarkOverlay);

                view.StudioFrame = white;
                Assert.Null(view.ImagePreview.Source);
                window.Content = view;
                StaTest.PumpUntil(() => view.HasMediaPreview && view.DarkOverlay > .5);
                Assert.Same(white, view.ImagePreview.Source);
                Assert.Equal(0, edits);
                editor.AutomaticReadability = false;
                view.StudioFrame = black;
                Assert.Equal(editor.DarkOverlay, editor.EffectiveDarkOverlay);
                editor.AutomaticReadability = true;
                StaTest.PumpUntil(() => view.DarkOverlay < .1);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ClosingTheFullscreenPreviewKeepsTheStillArtworkRecommendation()
    {
        StaTest.Run(() =>
        {
            var text = new AppTextProvider();
            var editor = new WallpaperEditorViewModel(text) { AutomaticReadability = true, DarkOverlay = .01 };
            using var model = new WallpaperStudioViewModel(text, ArtworkRecipe.For(ArtworkPattern.Ridges), new(384, 216));
            var studio = new WallpaperStudioView(model);
            studio.SetContext(editor, null, false, new Size(960, 600), inContext: true);
            var window = Host(studio);
            Window? fullscreen = null;
            try
            {
                window.Show();
                StaTest.PumpUntil(() => studio.StudioMock.HasMediaPreview && studio.StudioMock.DarkOverlay > .01);
                var sampled = editor.EffectiveDarkOverlay;
                Assert.NotEqual(editor.DarkOverlay, sampled);
                var surface = Assert.IsType<AspectRatioDecorator>(studio.CreateFullscreenSurface());
                var mirror = Assert.IsType<WallpaperPreviewView>(surface.Child);
                fullscreen = Host(surface);
                fullscreen.Show();
                StaTest.PumpUntil(() => mirror.HasMediaPreview);
                Assert.Equal(sampled, mirror.DarkOverlay);
                editor.AutomaticReadability = false;
                StaTest.PumpUntil(() => mirror.DarkOverlay == editor.DarkOverlay);
                editor.AutomaticReadability = true;
                StaTest.PumpUntil(() => mirror.DarkOverlay == sampled);
                fullscreen.Content = null;
                StaTest.PumpUntil(() => !mirror.IsLoaded);
                Assert.Equal(sampled, editor.EffectiveDarkOverlay);
                Assert.Equal(sampled, studio.StudioMock.DarkOverlay);
            }
            finally
            {
                fullscreen?.Close();
                window.Close();
            }
        });
    }

    private static Window Host(FrameworkElement view) => new()
    {
        Content = view,
        ShowActivated = false,
        ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.Manual,
        Left = -10000,
        Top = -10000,
        Width = 600,
        Height = 440,
    };

    private static BitmapSource Frame(byte value)
    {
        var pixels = new byte[64 * 36 * 4];
        Array.Fill(pixels, value);
        var bitmap = BitmapSource.Create(64, 36, 96, 96, PixelFormats.Bgr32, null, pixels, 64 * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private sealed class PreviewService : ISafeMediaPreviewService, IWallpaperThumbnailPreviewService
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public ISafeMediaPreviewLease Acquire(MediaReference reference) => throw UnexpectedRead();

        public ISafeMediaPreviewLease Acquire(string mediaPath) => throw UnexpectedRead();

        public bool IsAvailable(MediaReference reference) => throw UnexpectedRead();

        public bool IsAvailable(string mediaPath) => throw UnexpectedRead();

        public Task<BitmapSource?> LoadAsync(MediaReference reference, int decodePixelWidth,
            CancellationToken cancellationToken = default) => throw UnexpectedRead();

        private InvalidOperationException UnexpectedRead()
        {
            Interlocked.Increment(ref _count);
            return new InvalidOperationException("An in-memory preview must never perform file I/O.");
        }
    }
}
