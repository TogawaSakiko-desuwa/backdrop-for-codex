using System.Windows;
using System.Windows.Controls.Primitives;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.Views;
using Wpf.Ui.Controls;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Fact]
    public async Task StudioReopensAnExportedTemplateAndLetsTheUserEditItAsAPhoto()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-studio-reopen-");
        try
        {
            var export = Path.Combine(folder.FullName, "Silk.png");
            var recipe = new ArtworkRecipe(ArtworkPattern.Silk, ArtworkPalette.Ocean, 42, -21, 11);
            var size = ArtworkSize.Sizes[0];
            await ArtworkExporter.ExportPngAsync(export, recipe, size, false, default);

            StaTest.Run(() => WithStudioWindow(folder.FullName, (window, owner) =>
            {
                owner.SelectMedia(export);
                window.InspectorPane.EditImageButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                Assert.Equal(recipe, StudioModel(window).Recipe);
                Assert.True(StudioModel(window).IsDesign);
                ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.StudioHost.Content is null);

                var photo = MakePhoto(folder.FullName);
                owner.SelectMedia(photo);
                StudioTask(window.ImportStudioPhotoAsync(export));
                var exported = File.ReadAllBytes(export);
                StudioTask(window.SaveStudioCopyAsync(export));
                Assert.Equal(new AppTextProvider().GetString("Studio_KeepOriginal"), StudioModel(window).Error);
                Assert.Equal(exported, File.ReadAllBytes(export));

                ActiveStudio(window).PhotoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => StudioModel(window).IsPhoto);
                Assert.Equal(export, StudioModel(window).SourcePath);

                StudioTask(window.ImportStudioPhotoAsync(photo));
                var photoEditor = StudioModel(window);
                Assert.True(photoEditor.IsPhoto);
                photoEditor.Exposure = 17;

                StudioTask(window.ImportStudioPhotoAsync(export));
                var template = StudioModel(window);
                Assert.True(template.IsDesign);
                Assert.Equal(recipe, template.Recipe);
                Assert.Equal(size, template.Size);
                Assert.False(template.HasUnsavedEdits);

                ActiveStudio(window).PhotoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Same(photoEditor, StudioModel(window));
                Assert.Equal(17, photoEditor.Exposure);
                ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_KeepTitle", ContentDialogResult.Secondary);
                PumpGalleryUntil(() => window.StudioHost.Content is null);
            }));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioProtectsAnOriginalInADeferredDraftWhenExportingANewTemplate()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-studio-deferred-export-");
        try
        {
            StaTest.Run(() => WithStudioWindow(folder.FullName, (window, owner) =>
            {
                var photo = MakePhoto(folder.FullName);
                var original = File.ReadAllBytes(photo);
                Assert.Null(owner.Editor.SelectedMediaPath);
                StudioTask(window.ImportStudioPhotoAsync(photo));
                StudioModel(window).Exposure = 17;
                ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_KeepTitle", ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.Content is null);

                window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.DialogHost.Content is ContentDialog { Content: StudioDraftPicker });
                var pick = Assert.IsType<StudioDraftPicker>(Assert.IsType<ContentDialog>(window.DialogHost.Content).Content);
                pick.SetAside.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                Assert.True(StudioModel(window).IsDesign);

                StudioTask(window.SaveStudioCopyAsync(photo));
                Assert.Equal(new AppTextProvider().GetString("Studio_KeepOriginal"), StudioModel(window).Error);
                Assert.Equal(original, File.ReadAllBytes(photo));

                ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.StudioHost.Content is null);
                window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_RecoverTitle", ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                Assert.Equal(photo, StudioModel(window).SourcePath);
                Assert.Equal(17, StudioModel(window).Exposure);
            }));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
