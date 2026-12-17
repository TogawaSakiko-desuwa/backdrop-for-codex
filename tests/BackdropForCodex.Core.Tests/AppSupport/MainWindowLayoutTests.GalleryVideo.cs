using System.Windows;
using System.Windows.Controls.Primitives;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Tests.Infrastructure;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.UI;
using Xunit;
using MediaElement = System.Windows.Controls.MediaElement;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [RealDynamicWallpaperFact]
    [Trait("Category", "RealDynamicWallpaper")]
    public async Task GalleryVideoUsesAMutedPlayerAndReleasesTheFileOnReturnToTheGrid()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-local-video-");
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(root.FullName);
            var clip = await folder.CreateFileAsync("test.mp4");
            var composition = new MediaComposition();
            composition.Clips.Add(MediaClip.CreateFromColor(
                Color.FromArgb(255, 70, 140, 206), TimeSpan.FromSeconds(2)));
            var result = await composition.RenderToFileAsync(
                clip,
                MediaTrimmingPreference.Precise,
                MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Wvga))
                .AsTask().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(TranscodeFailureReason.None, result);
            var path = clip.Path;

            bool CanWriteFile()
            {
                try
                {
                    using var reopened = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    return true;
                }
                catch (IOException)
                {
                    return false;
                }
            }

            StaTest.Run(() =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    ArrangeWindow(window, 1000, 650);
                    var loaded = window.OpenLocalPathsAsync([root.FullName]);
                    PumpGalleryUntil(() => loaded.IsCompleted);
                    Assert.True(loaded.IsCompletedSuccessfully);
                    var view = Assert.IsType<LocalGalleryView>(window.GalleryHost.Content);
                    Assert.Single(view.GalleryList.Items);
                    PumpGalleryUntil(() => FindVisualDescendants<MediaThumbnail>(view.GalleryList)
                        .Any(thumbnail => thumbnail.HasImage));
                    view.PreviewButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    PumpGalleryUntil(() => view.VideoHost.Children.OfType<MediaElement>()
                        .Any(video => video.NaturalVideoWidth > 0));
                    var player = Assert.IsType<MediaElement>(Assert.Single(view.VideoHost.Children));
                    Assert.True(player.IsMuted);
                    Assert.Equal(0, player.Volume);
                    Assert.True(player.HasVideo);
                    Assert.True(view.PlayButton.IsVisible);
                    var initial = view.PlayGlyph.Symbol;
                    view.PlayButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.NotEqual(initial, view.PlayGlyph.Symbol);
                    view.PlayButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(initial, view.PlayGlyph.Symbol);
                    Assert.ThrowsAny<IOException>(() =>
                    {
                        using var locked = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    });
                    view.ReturnToGrid.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Empty(view.VideoHost.Children);
                    Assert.False(view.PlayButton.IsVisible);
                    view.BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Null(window.GalleryHost.Content);
                    Assert.False(fixture.ViewModel.IsDraftDirty);
                    PumpGalleryUntil(CanWriteFile);
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });

            StaTest.Run(() =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    ArrangeWindow(window, 1000, 650);
                    fixture.ViewModel.SelectMedia(path);
                    var preview = window.PreviewView;
                    PumpGalleryUntil(() => preview.HasMediaPreview && preview.VideoPreview.NaturalVideoWidth > 0);
                    Assert.True(preview.VideoPreview.IsMuted);
                    Assert.True(preview.VideoPreview.HasVideo);
                    Assert.False(CanWriteFile());
                    var video = preview.VideoPreview.Source;
                    preview.IsComparing = true;
                    preview.IsLightPreview = !preview.IsLightPreview;
                    Assert.Same(video, preview.VideoPreview.Source);
                    fixture.ViewModel.ClearSelectedMedia();
                    PumpGalleryUntil(() => !preview.HasMediaPreview && CanWriteFile());
                    Assert.Null(preview.VideoPreview.Source);
                    Assert.False(preview.IsComparing);
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
