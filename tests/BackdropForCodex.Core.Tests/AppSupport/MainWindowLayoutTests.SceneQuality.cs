using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Theory]
    [InlineData(1360, 865, WallpaperContentKind.Scene)]
    [InlineData(980, 600, WallpaperContentKind.Web)]
    [InlineData(640, 520, WallpaperContentKind.Scene)]
    public void SceneQualitySharesTheInactiveFocusRowAndSupportsUndo(
        int width, int height, WallpaperContentKind kind)
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                ArrangeWindow(window, width, height);
                if (MainWindow.UsesStackedLayout(width))
                {
                    FindElement(window, "AdjustModeButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    ArrangeWindow(window, width, height);
                }

                var inspector = window.InspectorPane;
                var picker = Assert.IsType<ComboBox>(FindElement(inspector, "SceneQualityPicker"));
                var editor = fixture.ViewModel.Editor;
                Assert.False(picker.IsVisible);
                var before = GetBounds(inspector, window);
                editor.SelectSource(new WallpaperSourceDescriptor(
                    MediaSourceKind.WallpaperEngineWorkshopProject,
                    "123456", "Fixture", kind, WallpaperDeliveryKind.WallpaperEngineWindow,
                    WallpaperDeliveryCapabilities.DynamicFrames));
                ArrangeWindow(window, width, height);

                Assert.True(picker.IsVisible);
                Assert.Equal(before, GetBounds(inspector, window));
                Assert.Equal(fixture.Text.GetString("Label_SceneQuality"), AutomationProperties.GetName(picker));
                Assert.True(GetBounds(picker, inspector).Right <= inspector.ActualWidth);
                Assert.True(picker.ActualWidth >= 140);
                Assert.Equal(PerformancePolicy.Automatic, picker.SelectedValue);
                picker.SetCurrentValue(ComboBox.SelectedValueProperty, PerformancePolicy.PreferQuality);
                ArrangeWindow(window, width, height);
                Assert.Equal(PerformancePolicy.PreferQuality,
                    editor.ProjectOnto(SettingsV3.CreateDefault()).ResolveProfile(SemanticRegion.Global).PerformancePolicy);

                fixture.ViewModel.UndoCommand.Execute(null);
                ArrangeWindow(window, width, height);
                Assert.Equal(PerformancePolicy.Automatic, picker.SelectedValue);
                Assert.True(picker.IsVisible);
                fixture.ViewModel.RedoCommand.Execute(null);
                ArrangeWindow(window, width, height);
                Assert.Equal(PerformancePolicy.PreferQuality, picker.SelectedValue);
                editor.SelectMedia(@"C:\wallpapers\fixture.mp4");
                ArrangeWindow(window, width, height);
                Assert.False(picker.IsVisible);
            }
            finally
            {
                CloseWindow(window, fixture);
            }
        });
    }
}
