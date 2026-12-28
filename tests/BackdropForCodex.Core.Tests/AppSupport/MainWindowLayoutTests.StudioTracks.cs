using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void StudioKeepsLongSourceNamesSeparateFromTheHeadingAndTools(string language)
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-studio-title-");
        try
        {
            var photo = MakePhoto(folder.FullName);
            var source = Path.Combine(folder.FullName, new string('W', 120) + ".png");
            File.Move(photo, source);
            StaTest.Run(() =>
            {
                var original = System.Globalization.CultureInfo.CurrentUICulture;
                try
                {
                    System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
                    WithStudioWindow(folder.FullName, (window, _) =>
                    {
                        StudioTask(window.ImportStudioPhotoAsync(source));
                        var view = ActiveStudio(window);
                        ReadOnlySpan<int> widths = [1320, 995, 640, 1000];
                        foreach (var width in widths)
                        {
                            ArrangeWindow(window, width, 690);
                            if (width < 995)
                            {
                                Assert.False(view.LocalFileName.IsVisible);
                                Assert.True(GetBounds(view.BackButton, window).Right <= GetBounds(view.SourceTools, window).Left);
                                continue;
                            }

                            var title = GetBounds(view.StudioHeading, window);
                            var name = GetBounds(view.LocalFileName, window);
                            var tools = GetBounds(view.SourceTools, window);
                            Assert.True(view.LocalFileName.IsVisible);
                            Assert.True(title.Right + 8 <= name.Left);
                            Assert.True(name.Width >= 100 && name.Right + 8 <= tools.Left);
                        }
                    });
                }
                finally
                {
                    System.Globalization.CultureInfo.CurrentUICulture = original;
                }
            });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioInspectorAnimatesAStillAndEditsFocusKeysWithoutChangingTheSource()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-Studio-Motion-");
        try
        {
            StaTest.Run(() =>
            {
                var path = MakePhoto(directory.FullName);
                var original = File.ReadAllBytes(path);
                var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    fixture.ViewModel.SelectMedia(path);
                    fixture.ViewModel.Editor.SetFocus(.25, .6);
                    ArrangeWindow(window, 980, 620);
                    var load = window.ImportStudioPhotoAsync(path);
                    PumpGalleryUntil(() => load.IsCompleted);
                    var view = Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);
                    var model = Assert.IsType<WallpaperStudioViewModel>(view.DataContext);
                    Assert.True(view.FrameTab.IsChecked);
                    view.ColorTab.IsChecked = true;
                    view.UpdateLayout();
                    Assert.True(view.SaturationSlider.IsVisible);
                    Assert.False(view.ZoomSlider.IsVisible);
                    view.AnimationTab.IsChecked = true;
                    view.PanEffect.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    PumpGalleryUntil(() => model.Playing && model.Position > .05);
                    Assert.Equal(PhotoEffect.Pan, model.Effect);
                    Assert.True(model.ProducesVideo);
                    Assert.True(view.VideoTimeline.IsVisible);
                    Assert.False(view.LookPicker.IsVisible);
                    view.KeysButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.False(model.Playing);
                    Assert.Equal(2, model.FocusKeys.Count);
                    model.Position = 3;
                    model.AddFocusKey();
                    Assert.Equal(1, model.SelectedKeyIndex);
                    model.SetFocusPosition(64, 28);
                    view.EasePicker.SetCurrentValue(Selector.SelectedIndexProperty, (int)FocusEase.Out);
                    view.UpdateLayout();
                    Assert.True(view.EasePicker.ActualHeight >= 36);
                    view.HoldSlider.SetCurrentValue(RangeBase.ValueProperty, 30d);
                    Assert.Equal(new FocusKeyframe(.5, 64, 28, 30, FocusEase.Out), model.FocusKeys[1]);
                    model.Zoom = 110;
                    model.BeginAdjustment();
                    model.MoveFocusKey(1, .61);
                    model.MoveFocusKey(1, .73);
                    model.EndAdjustment();
                    Assert.Equal(110, model.Zoom);
                    Assert.Equal(.73, model.FocusKeys[1].Position);
                    model.Undo();
                    Assert.Equal(.5, model.FocusKeys[1].Position);
                    model.Redo();
                    model.RotatePhoto();
                    Assert.Equal((72, 64), (model.FocusKeys[1].X, model.FocusKeys[1].Y));
                    model.MirrorPhoto();
                    Assert.Equal(28, model.FocusKeys[1].X);
                    model.SelectFocusKey(1);
                    model.RemoveFocusKey();
                    Assert.Equal(2, model.FocusKeys.Count);
                    model.Undo();
                    Assert.Equal(3, model.FocusKeys.Count);
                    model.SelectFocusKey(1);
                    PumpGalleryUntil(() => model.PreviewReady.IsCompleted);
                    Assert.Null(model.Error);
                    var image = Assert.IsType<Image>(view.CreateFullscreenSurface());
                    Assert.Same(model.Preview, image.Source);
                    view.WorkspaceMode.IsChecked = true;
                    var screen = view.CreateFullscreenWindow(window);
                    screen.Opacity = 0;
                    screen.ShowActivated = false;
                    screen.Show();
                    PumpGalleryUntil(() => screen.IsLoaded && model.Playing && model.Expanded);
                    Assert.Equal(WindowState.Maximized, screen.WindowState);
                    Assert.Equal(WindowStyle.None, screen.WindowStyle);
                    var host = Assert.IsType<AspectRatioDecorator>(screen.Content);
                    var mock = Assert.IsType<WallpaperPreviewView>(host.Child);
                    Assert.Same(model.Preview, mock.StudioFrame);
                    Assert.Equal(.25, mock.FocusX);
                    Assert.Equal(view.StudioMock.Appearance, mock.Appearance);
                    var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(screen)!,
                        Environment.TickCount, Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    screen.RaiseEvent(escape);
                    Assert.True(escape.Handled);
                    Assert.False(screen.IsVisible);
                    Assert.False(model.Expanded);
                    Assert.False(model.Playing);
                    view.StillEffect.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    view.UpdateLayout();
                    Assert.False(model.HasTimeline);
                    Assert.True(view.LookPicker.IsVisible);
                    Assert.False(view.VideoTimeline.IsVisible);
                    model.Undo();
                    Assert.Equal(PhotoEffect.Pan, model.Effect);
                    Assert.Equal(3, model.FocusKeys.Count);
                    Assert.Equal(original, File.ReadAllBytes(path));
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
