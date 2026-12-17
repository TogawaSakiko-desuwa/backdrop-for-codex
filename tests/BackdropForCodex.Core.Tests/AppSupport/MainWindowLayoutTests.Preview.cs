using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Theory]
    [InlineData(1360, 865, 0)]
    [InlineData(1024, 700, 0)]
    [InlineData(980, 620, 48)]
    public void PresetsUseTheExistingSliderAreaAndReturnToTheSameControls(
        int width, int height, int initialOffset)
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                ArrangeWindow(window, width, height);
                var inspector = window.InspectorPane;
                var editor = fixture.ViewModel.Editor;
                inspector.InspectorScroller.ScrollToVerticalOffset(initialOffset);
                ArrangeWindow(window, width, height);
                Assert.Equal(initialOffset, inspector.InspectorScroller.VerticalOffset);
                var frame = GetBounds(window.CalibrationFrame, window);
                var firstSlider = GetBounds(inspector.PanelOpacitySlider, window);
                Assert.False(inspector.PresetGallery.IsVisible);
                inspector.PresetButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                ArrangeWindow(window, width, height);
                Assert.True(inspector.PresetGallery.IsVisible);
                Assert.False(inspector.PanelOpacitySlider.IsVisible);
                Assert.Equal(frame, GetBounds(window.CalibrationFrame, window));
                var samples = FindVisualDescendants<System.Windows.Controls.Button>(inspector.PresetGallery).ToArray();
                Assert.Equal(4, samples.Length);
                Assert.True(GetBounds(samples[3], window).Bottom < GetBounds(window.FooterCommandBar, window).Top);
                samples[3].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                ArrangeWindow(window, width, height);
                Assert.False(inspector.PresetGallery.IsVisible);
                Assert.True(inspector.PanelOpacitySlider.IsVisible);
                Assert.Same(editor.Presets[3], editor.CurrentPreset);
                Assert.Equal(firstSlider, GetBounds(inspector.PanelOpacitySlider, window));
                fixture.ViewModel.UndoCommand.Execute(null);
                Assert.Same(editor.Presets[1], editor.CurrentPreset);
                inspector.PresetButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                ArrangeWindow(window, width, height);
                var escape = new KeyEventArgs(
                    Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                window.RaiseEvent(escape);
                ArrangeWindow(window, width, height);
                Assert.True(escape.Handled);
                Assert.Equal(firstSlider, GetBounds(inspector.PanelOpacitySlider, window));
                Assert.False(inspector.PresetGallery.IsVisible);
                Assert.Same(editor.Presets[1], editor.CurrentPreset);
            }
            finally
            {
                CloseWindow(window, fixture);
            }
        });
    }

    [Theory]
    [InlineData(640, 520, false)]
    [InlineData(980, 620, true)]
    [InlineData(1360, 865, true)]
    public void PreviewToolsCompareAndExpandWithoutReloadingMediaOrMutatingTheDraft(
        double width, double height, bool hasSpaceForToolbar)
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            var folder = Directory.CreateTempSubdirectory("Backdrop-Preview-");
            var path = Path.Combine(folder.FullName, "sky.png");
            try
            {
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(
                    ArtworkRenderer.Render(ArtworkRecipe.For(ArtworkPattern.Ridges), 320, 180)));
                using (var stream = File.Create(path))
                {
                    png.Save(stream);
                }

                window = CreateWindow(fixture);
                ArrangeWindow(window, width, height);
                var toolbar = window.PreviewTools;
                Assert.False(toolbar.IsVisible);
                var model = fixture.ViewModel;
                model.SelectMedia(path);
                StaTest.PumpUntil(() => window.PreviewView.ImagePreview.Source is not null);
                ArrangeWindow(window, width, height);
                var preview = window.PreviewView;
                var frame = GetBounds(window.CalibrationFrame, window);
                var image = preview.ImagePreview.Source;
                Assert.NotNull(image);
                Assert.True(toolbar.IsVisible);
                Assert.Equal(hasSpaceForToolbar, toolbar.IsDocked);
                if (hasSpaceForToolbar)
                {
                    Assert.True(GetBounds(toolbar, window).Top > frame.Bottom);
                }

                var draft = model.ConfigurationState.Draft;
                toolbar.LightButton.IsChecked = true;
                toolbar.CompareButton.IsChecked = true;
                ArrangeWindow(window, width, height);
                Assert.True(preview.IsComparing);
                Assert.True(preview.IsLightPreview);
                Assert.True(preview.ComparisonSlider.IsVisible);
                Assert.Equal(model.Editor.LightOverlay, preview.PreviewThemeOverlay.Opacity, 3);
                var grip = Assert.Single(FindVisualDescendants<Thumb>(preview.ComparisonSlider));
                var drag = new DragDeltaEventArgs(96, 0) { RoutedEvent = Thumb.DragDeltaEvent };
                grip.RaiseEvent(drag);
                Assert.Equal(.6, preview.ComparisonSlider.Value, 2);
                preview.ComparisonSlider.Value = .63;
                Assert.Equal(frame, GetBounds(window.CalibrationFrame, window));

                var aspect = Assert.IsType<ToggleButton>(toolbar.FindName("AspectButton"));
                var menu = Assert.IsType<ContextMenu>(aspect.ContextMenu);
                foreach (var (label, ratio) in new (string, double)[]
                {
                    ("21:9", 21d / 9),
                    ("16:10", 1.6),
                    ("4:3", 4d / 3),
                    ("1:1", 1d),
                    ("3:4", 3d / 4),
                    ("9:16", 9d / 16),
                    ("16:9", 16d / 9),
                })
                {
                    var option = menu.Items.Cast<MenuItem>().Single(item => Equals(item.Header, label));
                    option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    ArrangeWindow(window, width, height);
                    var content = GetBounds(preview.PreviewSurface, window);
                    var border = GetBounds(window.CalibrationFrame, window);
                    Assert.InRange(Math.Abs(ratio - (content.Width / content.Height)), 0, .000001);
                    Assert.InRange(border.Width - content.Width, 0, 6);
                    Assert.InRange(border.Height - content.Height, 0, 6);
                    Assert.Equal(ratio >= 1, preview.LeftGlassSurface.IsVisible);
                    var clipped = Assert.IsType<CombinedGeometry>(preview.GlassBlurClipHost.Clip);
                    var glass = Assert.IsType<GeometryGroup>(clipped.Geometry1);
                    Assert.Equal(ratio >= 1 ? 4 : 3, glass.Children.Count);
                    Assert.Same(option, Assert.Single(menu.Items.Cast<MenuItem>(), i => i.IsChecked));
                    Assert.Equal(.63, preview.ComparisonSlider.Value);
                    Assert.True(preview.IsComparing);
                    Assert.Same(image, preview.ImagePreview.Source);
                    Assert.True(SettingsV3Comparer.DurableEquals(draft, model.ConfigurationState.Draft));
                }

                Assert.Equal(frame, GetBounds(window.CalibrationFrame, window));
                toolbar.EnlargeButton.IsChecked = true;
                ArrangeWindow(window, width, height);
                Assert.False(window.InspectorHost.IsVisible);
                Assert.False(window.LibraryPane.IsVisible);
                Assert.False(window.FooterCommandBar.IsVisible);
                Assert.True(GetBounds(window.CalibrationFrame, window).Width > frame.Width);
                Assert.Same(image, preview.ImagePreview.Source);
                Assert.Equal(.63, preview.ComparisonSlider.Value);
                Assert.True(preview.IsComparing);

                var escape = new KeyEventArgs(
                    Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                window.RaiseEvent(escape);
                ArrangeWindow(window, width, height);
                Assert.True(escape.Handled);
                Assert.True(window.FooterCommandBar.IsVisible);
                Assert.False(toolbar.EnlargeButton.IsChecked);
                Assert.Equal(frame, GetBounds(window.CalibrationFrame, window));
                Assert.Same(image, preview.ImagePreview.Source);
                toolbar.DarkButton.IsChecked = true;
                Assert.False(preview.IsLightPreview);
                Assert.Equal(model.Editor.DarkOverlay, preview.PreviewThemeOverlay.Opacity, 3);
                Assert.True(SettingsV3Comparer.DurableEquals(draft, model.ConfigurationState.Draft));
                if (window.InspectorHost.IsVisible)
                {
                    Assert.False(preview.IsLightPreview);
                    var light = Assert.Single(FindVisualDescendants<Thumb>(window.InspectorPane.LightOverlaySlider));
                    light.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                    Assert.True(preview.IsLightPreview);
                    Assert.True(toolbar.LightButton.IsChecked);
                    light.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
                    var dark = Assert.Single(FindVisualDescendants<Thumb>(window.InspectorPane.DarkOverlaySlider));
                    dark.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                    Assert.False(preview.IsLightPreview);
                    Assert.True(toolbar.DarkButton.IsChecked);
                    dark.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
                    Assert.True(SettingsV3Comparer.DurableEquals(draft, model.ConfigurationState.Draft));
                }

                menu.Items.Cast<MenuItem>().Single(item => Equals(item.Header, "9:16"))
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                toolbar.EnlargeButton.IsChecked = true;
                ArrangeWindow(window, width, height);
                Assert.Equal(9d / 16, preview.ViewportRatio);
                model.ClearSelectedMedia();
                ArrangeWindow(window, width, height);
                Assert.False(preview.IsComparing);
                Assert.False(toolbar.IsVisible);
                Assert.False(toolbar.EnlargeButton.IsChecked);
                Assert.True(window.FooterCommandBar.IsVisible);
                Assert.Equal(16d / 9, preview.ViewportRatio);
                Assert.Equal(frame, GetBounds(window.CalibrationFrame, window));
            }
            finally
            {
                CloseWindow(window, fixture);
                File.Delete(path);
                folder.Delete();
            }
        });
    }
}
