using System.Windows;
using System.Windows.Controls.Primitives;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Fact]
    public void StudioProjectReopensTheOriginalAndFallsBackToTheRenderIfTheSourceDisappears()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-Project-");
        try
        {
            StaTest.Run(() =>
            {
                var path = MakePhoto(directory.FullName);
                var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    window.StudioFolder = Path.Combine(directory.FullName, "Studio");
                    ArrangeWindow(window, 1080, 720);
                    StudioTask(window.ImportStudioPhotoAsync(path));
                    WallpaperStudioView View() => Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);
                    WallpaperStudioViewModel Model() => Assert.IsType<WallpaperStudioViewModel>(View().DataContext);

                    var first = Model();
                    first.RotatePhoto();
                    first.MirrorPhoto();
                    first.Contrast = 32;
                    first.Zoom = 166;
                    first.SetFocusPosition(25, 67);
                    var edits = first.Edits;
                    var size = first.Size;
                    StudioTask(window.UseStudioArtworkAsync());
                    var output = Assert.Single(Directory.GetFiles(window.StudioFolder));
                    Assert.Null(window.StudioHost.Content);
                    window.LibraryPane.ExpandedStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    PumpStudioUntil(() => window.StudioHost.Content is WallpaperStudioView { IsLoaded: true });
                    var resumed = Model();
                    Assert.Equal(path, resumed.SourcePath);
                    Assert.Equal(edits, resumed.Edits);
                    Assert.Equal(size, resumed.Size);
                    Assert.Contains(size, resumed.Sizes);
                    Assert.False(resumed.CanUndo);
                    Assert.False(resumed.HasUnsavedEdits);
                    resumed.Reset();
                    Assert.True(resumed.HasUnsavedEdits);
                    Assert.Equal(100, resumed.Zoom);
                    resumed.Undo();
                    Assert.Equal(edits, resumed.Edits);
                    Assert.False(resumed.HasUnsavedEdits);

                    View().BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    var moved = Path.Combine(directory.FullName, "Moved.png");
                    File.Move(path, moved);
                    StudioTask(window.ImportStudioPhotoAsync(output));
                    Assert.Equal(output, Model().SourcePath);
                    Assert.Equal(100, Model().Zoom);
                    Assert.Equal(new AppTextProvider().GetString("Project_OpenedRender"), Model().Error);
                    ArrangeWindow(window, 640, 520);
                    Assert.True(View().LocateSourceButton.IsVisible);
                    var fallback = Model();
                    var archive = StudioProject.ArchivePath(output);
                    var protectedBytes = File.ReadAllBytes(archive);
                    StudioTask(window.RelinkStudioSourceAsync(output));
                    Assert.Same(fallback, Model());
                    Assert.Equal(new AppTextProvider().GetString("Project_SourceMismatch"), fallback.Error);
                    Assert.Equal(protectedBytes, File.ReadAllBytes(archive));

                    var originalBytes = File.ReadAllBytes(moved);
                    File.Move(moved, path);
                    StudioTask(window.SaveStudioCopyAsync(path));
                    Assert.Equal(new AppTextProvider().GetString("Studio_KeepOriginal"), fallback.Error);
                    Assert.Equal(originalBytes, File.ReadAllBytes(path));
                    View().DesignButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    StudioTask(window.SaveStudioCopyAsync(path));
                    Assert.Equal(new AppTextProvider().GetString("Studio_KeepOriginal"), Model().Error);
                    Assert.Equal(originalBytes, File.ReadAllBytes(path));
                    View().PhotoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Same(fallback, Model());
                    File.Move(path, moved);

                    fallback.Zoom = 130;
                    var relink = window.RelinkStudioSourceAsync(moved);
                    AnswerStudioDialog(window, "Project_ReplaceTitle", Wpf.Ui.Controls.ContentDialogResult.None);
                    StudioTask(relink);
                    Assert.Same(fallback, Model());
                    Assert.Equal(130, fallback.Zoom);
                    Assert.Equal(protectedBytes, File.ReadAllBytes(archive));
                    relink = window.RelinkStudioSourceAsync(moved);
                    AnswerStudioDialog(window, "Project_ReplaceTitle", Wpf.Ui.Controls.ContentDialogResult.Primary);
                    StudioTask(relink);
                    Assert.Equal(moved, Model().SourcePath);
                    Assert.Equal(edits, Model().Edits);
                    Assert.False(Model().HasUnsavedEdits);
                    Assert.False(View().LocateSourceButton.IsVisible);
                    View().BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    StudioTask(window.ImportStudioPhotoAsync(output));
                    Assert.Equal(moved, Model().SourcePath);
                    Assert.Equal(edits, Model().Edits);
                    Assert.Null(Model().Error);
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioSaveAsAllowsAnUnrelatedProjectFilenameAndStillProtectsArchives()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-Studio-SaveAs-");
        try
        {
            StaTest.Run(() => WithStudioWindow(directory.FullName, (window, _) =>
            {
                StudioTask(window.ImportStudioPhotoAsync(MakePhoto(directory.FullName)));
                var anotherProjectFile = Path.Combine(directory.FullName, ".projects");
                File.WriteAllText(anotherProjectFile, "external project file");
                var copy = Path.Combine(directory.FullName, "Saved.png");
                StudioTask(window.SaveStudioCopyAsync(copy));
                var exported = File.ReadAllBytes(copy);
                Assert.Equal("external project file", File.ReadAllText(anotherProjectFile));

                File.Delete(anotherProjectFile);
                var archive = StudioProject.ArchivePath(copy);
                Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
                File.WriteAllText(archive, "existing archive");
                var model = StudioModel(window);
                model.Exposure = 33;
                StudioTask(window.SaveStudioCopyAsync(copy));
                Assert.Equal(new AppTextProvider().GetString("Project_KeepOutput"), model.Error);
                Assert.Equal(exported, File.ReadAllBytes(copy));

                Directory.CreateDirectory(window.StudioFolder!);
                File.WriteAllText(Path.Combine(window.StudioFolder!, ".projects"), "blocked");
                var inside = Path.Combine(window.StudioFolder!, "Blocked.png");
                StudioTask(window.SaveStudioCopyAsync(inside));
                Assert.False(File.Exists(inside));
            }));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
