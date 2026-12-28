using System.Windows;
using System.Windows.Controls.Primitives;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Views;
using Wpf.Ui.Controls;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Fact]
    public void StudioRecoveryKeepsTheOriginalProtectedAndCanRelinkAfterEditingTheRenderedFallback()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-Studio-Fallback-");
        try
        {
            var photo = string.Empty;
            var render = string.Empty;
            var moved = Path.Combine(directory.FullName, "Moved.png");
            StaTest.Run(() => WithStudioWindow(directory.FullName, (window, _) =>
            {
                photo = MakePhoto(directory.FullName);
                StudioTask(window.ImportStudioPhotoAsync(photo));
                StudioModel(window).Zoom = 166;
                StudioTask(window.UseStudioArtworkAsync());
                render = Assert.Single(Directory.GetFiles(window.StudioFolder!));

                File.Move(photo, moved);
                StudioTask(window.ImportStudioPhotoAsync(render));
                var fallback = StudioModel(window);
                Assert.True(fallback.CanLocateSource);
                Assert.Equal(render, fallback.SourcePath);
                fallback.Contrast = 33;
                var checkpoint = window.FlushStudioDraftAsync();
                StudioTask(checkpoint);
                Assert.True(checkpoint.Result);
            }));

            File.Move(moved, photo);
            var original = File.ReadAllBytes(photo);
            StaTest.Run(() => WithStudioWindow(directory.FullName, (window, _) =>
            {
                window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_RecoverTitle", ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                var restored = StudioModel(window);
                Assert.Equal(render, restored.SourcePath);
                Assert.Equal(33, restored.Contrast);
                Assert.True(restored.CanLocateSource);
                StudioTask(window.SaveStudioCopyAsync(photo));
                Assert.Equal(new AppTextProvider().GetString("Studio_KeepOriginal"), restored.Error);
                Assert.Equal(original, File.ReadAllBytes(photo));

                var relink = window.RelinkStudioSourceAsync(photo);
                AnswerStudioDialog(window, "Project_ReplaceTitle", ContentDialogResult.Primary);
                StudioTask(relink);
                var linked = StudioModel(window);
                Assert.Equal(photo, linked.SourcePath);
                Assert.Equal(166, linked.Zoom);
                Assert.False(linked.CanLocateSource);
                Assert.False(linked.HasUnsavedEdits);
            }));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
