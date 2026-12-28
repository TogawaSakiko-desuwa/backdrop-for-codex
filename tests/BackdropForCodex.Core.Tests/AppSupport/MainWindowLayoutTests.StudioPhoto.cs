using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Fact]
    public void StudioEditsAFileInTheCurrentProfileAndPreservesTheOriginalAndOtherDraftValues()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-Photo-");
        try
        {
            StaTest.Run(() =>
            {
                var photo = MakePhoto(directory.FullName);
                var bytes = File.ReadAllBytes(photo);
                var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    window.StudioFolder = Path.Combine(directory.FullName, "Studio");
                    var editor = fixture.ViewModel.Editor;
                    fixture.ViewModel.SelectMedia(photo);
                    editor.ApplyPreset(editor.Presets[4]);
                    editor.SetFocus(.25, .45);
                    ArrangeWindow(window, 1120, 720);
                    var draft = fixture.ViewModel.ConfigurationState.Draft;
                    Assert.True(window.InspectorPane.EditImageButton.IsVisible);
                    window.InspectorPane.EditImageButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                    var view = Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);
                    var model = Assert.IsType<WallpaperStudioViewModel>(view.DataContext);
                    Assert.True(model.IsPhoto);
                    Assert.False(view.MovieButton.IsVisible);
                    Assert.Equal(7, model.PhotoLooks.Count);
                    Assert.Equal(new ArtworkSize(384, 216), model.Size);
                    view.FocusPick.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                    Assert.True(model.FocusMode);
                    model.BeginAdjustment();
                    model.SetFocusPosition(60, 40);
                    model.SetFocusPosition(72, 38);
                    model.EndAdjustment();
                    Assert.Equal(120, model.Zoom);
                    Assert.Equal(new Point(.72, .38), model.FocusPosition);
                    model.Undo();
                    Assert.Equal(100, model.Zoom);
                    Assert.Equal(new Point(.5, .5), model.FocusPosition);
                    model.ActiveLook = model.PhotoLooks[3];
                    model.BeginAdjustment();
                    model.Zoom = 140;
                    model.Zoom = 150;
                    model.EndAdjustment();
                    model.BeginAdjustment();
                    model.MoveCrop(model.Edits, .10, -.10);
                    model.EndAdjustment();
                    Assert.Equal(30, model.Horizontal);
                    Assert.Equal(70, model.Vertical);
                    model.Undo();
                    Assert.Equal(50, model.Horizontal);
                    Assert.Equal(150, model.Zoom);
                    model.Undo();
                    Assert.Equal(100, model.Zoom);
                    model.Redo();
                    model.RotatePhoto();
                    Assert.Equal(new ArtworkSize(216, 384), model.Size);
                    model.MirrorPhoto();
                    view.WorkspaceMode.IsChecked = true;
                    PumpGalleryUntil(() => view.StudioMock.HasMediaPreview && model.PreviewReady.IsCompleted);
                    Assert.NotSame(editor, view.StudioMock.DataContext);
                    Assert.Same(model.Preview, view.StudioMock.StudioFrame);
                    Assert.Equal(editor.Appearance, view.StudioMock.Appearance);
                    Assert.Equal(.25, view.StudioMock.FocusX);
                    Assert.True(SettingsV3Comparer.DurableEquals(draft, fixture.ViewModel.ConfigurationState.Draft));
                    var render = window.UseStudioArtworkAsync();
                    PumpGalleryUntil(() => render.IsCompleted);
                    Assert.True(render.IsCompletedSuccessfully);
                    Assert.Null(window.StudioHost.Content);
                    Assert.True(window.WorkbenchSurface.IsVisible);
                    var output = Assert.Single(Directory.GetFiles(window.StudioFolder));
                    Assert.Equal(output, editor.SelectedMediaPath);
                    Assert.Equal(bytes, File.ReadAllBytes(photo));
                    Assert.NotEqual(bytes, File.ReadAllBytes(output));
                    Assert.Equal(.25, editor.FocusX);
                    Assert.Equal(editor.Presets[4].Appearance, editor.Appearance);
                    using (var file = File.OpenRead(output))
                    {
                        var frame = BitmapFrame.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                        Assert.Equal(216, frame.PixelWidth);
                        Assert.Equal(384, frame.PixelHeight);
                    }

                    PumpGalleryUntil(() => window.PreviewView.ImagePreview.Source is
                        BitmapSource { PixelWidth: 216, PixelHeight: 384 });
                    fixture.ViewModel.UndoCommand.Execute(null);
                    // Undo starts a new background read. Verify the original
                    // was decoded and its file lease released before teardown.
                    PumpGalleryUntil(() => window.PreviewView.ImagePreview.Source is
                        BitmapSource { PixelWidth: 384, PixelHeight: 216 });
                    Assert.True(SettingsV3Comparer.DurableEquals(draft, fixture.ViewModel.ConfigurationState.Draft));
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
    public void StudioSwitchesSourcesWithoutLosingEditsAndCancelLeavesTheWorkbenchUntouched()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-Photo-Switch-");
        try
        {
            StaTest.Run(() =>
            {
                var photo = MakePhoto(directory.FullName);
                var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    window.StudioFolder = Path.Combine(directory.FullName, "Studio");
                    ArrangeWindow(window, 980, 620);
                    var draft = fixture.ViewModel.ConfigurationState.Draft;
                    window.PreviewView.AuroraSample.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    WallpaperStudioView Current() => Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);
                    var design = Assert.IsType<WallpaperStudioViewModel>(Current().DataContext);
                    design.Hue = 42;
                    var load = window.ImportStudioPhotoAsync(photo);
                    PumpGalleryUntil(() => load.IsCompleted);
                    var image = Assert.IsType<WallpaperStudioViewModel>(Current().DataContext);
                    image.Contrast = 31;
                    image.ColorShift = -14;
                    var invalid = window.ImportStudioPhotoAsync(Path.Combine(directory.FullName, "missing.png"));
                    PumpGalleryUntil(() => invalid.IsCompleted);
                    Assert.NotNull(image.Error);
                    Assert.Same(image, Current().DataContext);
                    Current().DesignButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Same(design, Current().DataContext);
                    Assert.Equal(42, design.Hue);
                    Current().PhotoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Same(image, Current().DataContext);
                    Assert.Equal(-14, image.ColorShift);
                    image.Undo();
                    Assert.Equal(31, image.Contrast);
                    Assert.Equal(0, image.ColorShift);
                    Current().BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    AnswerStudioDialog(window, "Project_KeepBothTitle", Wpf.Ui.Controls.ContentDialogResult.None);
                    Assert.Same(image, Current().DataContext);
                    Current().BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    AnswerStudioDialog(window, "Project_KeepBothTitle", Wpf.Ui.Controls.ContentDialogResult.Secondary);
                    PumpGalleryUntil(() => window.StudioHost.Content is null);
                    Assert.False(StudioProject.DraftExists(window.StudioFolder));
                    Assert.False(Directory.Exists(window.StudioFolder) && Directory.EnumerateFiles(window.StudioFolder).Any());
                    Assert.True(SettingsV3Comparer.DurableEquals(draft, fixture.ViewModel.ConfigurationState.Draft));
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

    private static string MakePhoto(string folder)
    {
        var path = Path.Combine(folder, "My wallpaper.png");
        using var output = File.Create(path);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(ArtworkRenderer.Render(ArtworkRecipe.For(ArtworkPattern.Ridges), 384, 216)));
        encoder.Save(output);
        return path;
    }
}
