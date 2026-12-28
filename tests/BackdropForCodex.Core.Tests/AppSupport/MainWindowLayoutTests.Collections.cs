using System.Globalization;
using System.IO;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Switching;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Settings;
using Wpf.Ui.Controls;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Fact]
    public void GalleryCollectionsOpenStudioPhotosAndReturnToTheSameSelection()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            var root = Directory.CreateTempSubdirectory("Backdrop-gallery-studio-");
            MainWindow? window = null;
            try
            {
                var bytes = Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
                var studio = root.CreateSubdirectory("Studio").FullName;
                var second = Path.Combine(studio, "Valley.png");
                File.WriteAllBytes(Path.Combine(studio, "Aurora.png"), bytes);
                File.WriteAllBytes(second, bytes);
                var path = Path.Combine(root.FullName, "gallery.json");
                window = CreateWindow(fixture);
                window.StudioFolder = studio;
                window.AttachGallery(path);
                ArrangeWindow(window, 980, 620);
                var library = window.LibraryPane;
                ClickSwitchingButton(library.IsCompact ? library.CompactGalleryButton : library.ExpandedGalleryButton);
                PumpGalleryUntil(() => window.GalleryHost.Content is LocalGalleryView { IsLoaded: true });
                var view = Assert.IsType<LocalGalleryView>(window.GalleryHost.Content);
                var model = Assert.IsType<LocalGalleryViewModel>(view.DataContext);
                view.CollectionSource.SelectedItem = view.CollectionSource.Items.OfType<GallerySource>()
                    .Single(source => source.Id == GalleryDocument.StudioId);
                Assert.Equal(2, view.GalleryList.Items.Count);
                Assert.True(view.RotationButton.IsEnabled);
                Assert.True(view.EditPhotoButton.IsVisible);
                Assert.True(view.EditPhotoLabel.IsVisible);
                ClickSwitchingButton(view.SelectButton);
                Assert.False(view.EditPhotoButton.IsVisible);
                ClickSwitchingButton(view.SelectButton);
                model.Query = "Valley";
                Assert.Equal(second, model.Current?.Path);
                ArrangeWindow(window, 640, 520);
                Assert.True(view.EditPhotoButton.IsVisible);
                Assert.False(view.EditPhotoLabel.IsVisible);
                Assert.True(view.PreviewButton.IsVisible);
                Assert.False(view.PreviewLabel.IsVisible);
                Assert.True(GetBounds(view.EditPhotoButton, view).Right <= GetBounds(view.CreateButton, view).Left);
                ClickSwitchingButton(view.EditPhotoButton);
                PumpGalleryUntil(() => !model.Busy);
                Assert.Null(model.Error);
                var editor = Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);
                var photo = Assert.IsType<WallpaperStudioViewModel>(editor.DataContext);
                Assert.True(photo.IsPhoto);
                Assert.Equal(second, photo.SourcePath, ignoreCase: true);
                Assert.False(view.IsVisible);
                ClickSwitchingButton(editor.BackButton);
                Assert.Null(window.StudioHost.Content);
                Assert.Same(view, window.GalleryHost.Content);
                Assert.True(view.IsVisible);
                Assert.Equal(GalleryDocument.StudioId, view.AlbumId);
                Assert.Equal("Valley", model.Query);
                Assert.Equal(second, model.Current?.Path);
                var broken = Path.Combine(studio, "Broken.png");
                File.WriteAllText(broken, "invalid image");
                ClickSwitchingButton(view.RefreshButton);
                PumpGalleryUntil(() => !model.Busy);
                model.Query = "Broken";
                ClickSwitchingButton(view.EditPhotoButton);
                PumpGalleryUntil(() => !model.Busy);
                Assert.NotNull(model.Error);
                Assert.Null(window.StudioHost.Content);
                Assert.Same(view, window.GalleryHost.Content);
                Assert.True(view.IsVisible);
                Assert.Equal(broken, model.Current?.Path);
                Assert.False(fixture.ViewModel.IsDraftDirty);
                Assert.False(File.Exists(path));
            }
            finally
            {
                CloseWindow(window, fixture);
                DeleteGalleryFixture(root);
            }
        });
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-CN")]
    public void GalleryCollectionsCanStarAndStartARotationFromASyncedFolder(string language)
    {
        StaTest.Run(() =>
        {
            var original = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            var root = Directory.CreateTempSubdirectory("Backdrop-gallery-collections-");
            MainWindow? window = null;
            try
            {
                var bytes = Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
                File.WriteAllBytes(Path.Combine(root.FullName, "Day.png"), bytes);
                File.WriteAllBytes(Path.Combine(root.FullName, "Night.png"), bytes);
                var path = Path.Combine(root.FullName, "gallery.json");
                var library = new GalleryCollections(path);
                library.Save(library.Document.Watch(root.FullName, out var id));
                window = CreateWindow(fixture);
                var controller = new TestSwitching { Profiles = [] };
                window.AttachSwitching(controller);
                window.AttachGallery(path);
                ArrangeWindow(window, 640, 520);
                var ready = window.OpenLocalPathsAsync([root.FullName]);
                PumpGalleryUntil(() => ready.IsCompleted);
                Assert.True(ready.IsCompletedSuccessfully);
                ArrangeWindow(window, 640, 520);
                var view = Assert.IsType<LocalGalleryView>(window.GalleryHost.Content);
                var model = Assert.IsType<LocalGalleryViewModel>(view.DataContext);
                Assert.True(view.CollectionBar.IsVisible);
                Assert.True(GetBounds(view.CollectionSource, view).Right <= GetBounds(view.FavoriteButton, view).Left);
                Assert.True(view.FavoriteButton.IsEnabled);
                ClickSwitchingButton(view.FavoriteButton);
                PumpGalleryUntil(() => !model.Busy);
                Assert.Null(model.Error);
                Assert.Single(new GalleryCollections(path).Document.Favorites);
                Assert.True(view.FavoriteIcon.Filled);
                view.CollectionSource.SelectedIndex = 1;
                Assert.Single(view.GalleryList.Items);
                Assert.False(view.RotationButton.IsEnabled);
                view.CollectionSource.SelectedIndex = 2;
                Assert.True(view.RotationButton.IsEnabled);
                Assert.Equal(2, view.GalleryList.Items.Count);
                ClickSwitchingButton(view.RotationButton);
                PumpGalleryUntil(() => window.DialogHost.Content is ContentDialog || !model.Busy);
                Assert.Null(model.Error);
                var dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                var editor = Assert.IsType<SwitchingDialogContent>(dialog.Content);
                Assert.Equal(2, editor.Queue.SelectedItems.Count);
                Assert.Equal(id, editor.AlbumId);
                Assert.Equal(fixture.Text.GetString("Albums_Play"), view.RotationLabel.Text);
                ClickSwitchingButton(editor.Reorder);
                ClickSwitchingButton(editor.MoveDown);
                var ordered = editor.PlaylistOrder;
                Assert.Empty(fixture.ViewModel.SavedDesired.MediaCatalog);
                dialog.Hide(ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.DialogHost.Content is null && window.GalleryHost.Content is null);
                Assert.Equal(id, controller.Rules.GalleryAlbumId);
                Assert.Equal(ordered, controller.Rules.Playlist);
                Assert.Equal(ordered[0], fixture.ViewModel.SavedDesired.RegionBindings[SemanticRegion.Global]);
                Assert.Equal(2, fixture.ViewModel.SavedDesired.MediaCatalog.Count);
                Assert.False(fixture.ViewModel.IsActive);

                var newest = Path.Combine(root.FullName, "Afternoon.png");
                File.WriteAllBytes(newest, bytes);
                var baseline = fixture.ViewModel.ConfigurationState.Draft;
                var stage = fixture.ViewModel.StageSwitchingFilesAsync(baseline, [newest], default);
                PumpGalleryUntil(() => stage.IsCompleted);
                var persist = fixture.ViewModel.SaveSwitchingDraftAsync(baseline, stage.GetAwaiter().GetResult());
                PumpGalleryUntil(() => persist.IsCompleted);
                Assert.True(persist.GetAwaiter().GetResult());

                ready = window.OpenLocalPathsAsync([root.FullName]);
                PumpGalleryUntil(() => ready.IsCompleted);
                Assert.True(ready.IsCompletedSuccessfully);
                view = Assert.IsType<LocalGalleryView>(window.GalleryHost.Content);
                model = Assert.IsType<LocalGalleryViewModel>(view.DataContext);
                view.CollectionSource.SelectedItem = view.CollectionSource.Items.OfType<GallerySource>()
                    .Single(source => source.Id == id);
                Assert.Equal(fixture.Text.GetString("Albums_Update"), view.RotationLabel.Text);
                ClickSwitchingButton(view.RotationButton);
                PumpGalleryUntil(() => window.DialogHost.Content is ContentDialog || !model.Busy);
                dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                editor = Assert.IsType<SwitchingDialogContent>(dialog.Content);
                Assert.Equal(3, editor.PlaylistOrder.Length);
                Assert.Equal(ordered, editor.PlaylistOrder[..2]);
                dialog.Hide(ContentDialogResult.None);
                PumpGalleryUntil(() => window.DialogHost.Content is null && !model.Busy);
                Assert.Equal(ordered, controller.Rules.Playlist);
                Assert.False(fixture.ViewModel.IsDraftDirty);
            }
            finally
            {
                CloseWindow(window, fixture);
                CultureInfo.CurrentUICulture = original;
                DeleteGalleryFixture(root);
            }
        });
    }
}
