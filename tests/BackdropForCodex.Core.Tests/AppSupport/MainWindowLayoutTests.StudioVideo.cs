using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Settings;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task StudioEditsLocalVideoAndReturnsAnIndependentMovieToTheProfileDraft()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-Video-Edit-");
        try
        {
            var path = Path.Combine(directory.FullName, "Lake.mp4");
            await ArtworkMovie.ExportAsync(path, ArtworkRecipe.For(ArtworkPattern.Lake), new(320, 180),
                new ArtworkMotion(true, 200, 60), false, null, default);
            var original = File.ReadAllBytes(path);
            StaTest.Run(() =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    window.StudioFolder = Path.Combine(directory.FullName, "Studio");
                    fixture.ViewModel.SelectMedia(path);
                    ArrangeWindow(window, 1120, 720);
                    var draft = fixture.ViewModel.ConfigurationState.Draft;
                    Assert.True(window.InspectorPane.EditImageButton.IsVisible);
                    window.InspectorPane.EditImageButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                    var view = Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);
                    var model = Assert.IsType<WallpaperStudioViewModel>(view.DataContext);
                    Assert.True(model.IsVideo);
                    Assert.True(view.VideoTimeline.IsVisible);
                    Assert.False(view.LookPicker.IsVisible);
                    model.TrimStart = .25;
                    model.TrimEnd = 2.25;
                    view.ClipSpeedSlider.SetCurrentValue(RangeBase.ValueProperty, 200d);
                    Assert.Equal(1, model.OutputSeconds, 4);
                    view.MovingButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.True(view.FocusPick.IsChecked);
                    model.SetFocusPosition(26, 49);
                    view.TurnPointButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(1.25, model.Position, 4);
                    model.BeginAdjustment();
                    model.SetFocusPosition(67, 28);
                    model.SetFocusPosition(74, 18);
                    model.EndAdjustment();
                    PumpGalleryUntil(() => model.PreviewReady.IsCompleted);
                    ArrangeWindow(window, 1120, 720);
                    Assert.Equal(.74 * view.FocusOverlay.ActualWidth, Canvas.GetLeft(view.CurrentPoint) + 14, 2);
                    Assert.Equal(.26 * view.FocusOverlay.ActualWidth, Canvas.GetLeft(view.SecondPoint) + 10, 2);
                    model.Undo();
                    Assert.Equal(85, model.Horizontal);
                    model.Redo();
                    Assert.Equal(74, model.Horizontal);
                    model.RotatePhoto();
                    Assert.Equal(new ArtworkSize(180, 320), model.Size);
                    Assert.Equal(82, model.Horizontal);
                    model.Undo();
                    view.WorkspaceMode.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                    Assert.False(model.FocusMode);
                    model.Playing = true;
                    PumpGalleryUntil(() => model.Playing && model.Position > 1.3 && view.StudioMock.HasMediaPreview);
                    model.Expanded = true;
                    Assert.True(model.Playing);
                    model.Expanded = false;
                    Assert.True(model.Playing);
                    model.VideoSpeed = 150;
                    Assert.True(model.Playing);
                    model.Playing = false;
                    model.VideoSpeed = 200;
                    PumpGalleryUntil(() => model.VideoFrames.Count == 10 && model.PreviewReady.IsCompleted);
                    Assert.Same(model.Preview, view.StudioMock.StudioFrame);
                    Assert.True(SettingsV3Comparer.DurableEquals(draft, fixture.ViewModel.ConfigurationState.Draft));
                    var render = window.UseStudioArtworkAsync();
                    PumpGalleryUntil(() => render.IsCompleted);
                    Assert.True(render.IsCompletedSuccessfully);
                    Assert.Null(window.StudioHost.Content);
                    var output = Assert.Single(Directory.GetFiles(window.StudioFolder));
                    Assert.Equal(".mp4", Path.GetExtension(output));
                    Assert.Equal(output, fixture.ViewModel.Editor.SelectedMediaPath);
                    Assert.Equal(original, File.ReadAllBytes(path));
                    Assert.NotEqual(original, File.ReadAllBytes(output));
                    fixture.ViewModel.UndoCommand.Execute(null);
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
}
