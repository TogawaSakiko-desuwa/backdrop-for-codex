using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Fact]
    public void LocalGalleryOffersEditingForMp4AndWebmAndKeepsUnreadableVideosSelected()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-video-gallery-");
        try
        {
            var mp4 = Path.Combine(folder.FullName, "One.mp4");
            var webm = Path.Combine(folder.FullName, "Two.webm");
            File.WriteAllText(mp4, "invalid video");
            File.WriteAllText(webm, "invalid video");
            StaTest.Run(() =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    ArrangeWindow(window, 640, 520);
                    var open = window.OpenLocalPathsAsync([folder.FullName]);
                    PumpGalleryUntil(() => open.IsCompleted);
                    Assert.True(open.IsCompletedSuccessfully);
                    var gallery = Assert.IsType<LocalGalleryView>(window.GalleryHost.Content);
                    var model = Assert.IsType<LocalGalleryViewModel>(gallery.DataContext);
                    foreach (var path in new[] { mp4, webm })
                    {
                        model.Query = Path.GetFileName(path);
                        Assert.True(gallery.EditPhotoButton.IsVisible);
                        Assert.True(gallery.EditPhotoButton.IsEnabled);
                        ClickSwitchingButton(gallery.EditPhotoButton);
                        PumpGalleryUntil(() => !model.Busy);
                        Assert.NotNull(model.Error);
                        Assert.Equal(path, model.Current?.Path);
                        Assert.Same(gallery, window.GalleryHost.Content);
                        Assert.Null(window.StudioHost.Content);
                    }

                    ClickSwitchingButton(gallery.SelectButton);
                    Assert.False(gallery.EditPhotoButton.IsVisible);
                    Assert.False(fixture.ViewModel.IsDraftDirty);
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });
        }
        finally
        {
            StaTest.Run(() => DeleteGalleryFixture(folder));
        }
    }
}
