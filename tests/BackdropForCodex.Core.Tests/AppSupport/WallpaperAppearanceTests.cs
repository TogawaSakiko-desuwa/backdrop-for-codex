using System.Text;
using System.Windows;
using System.Windows.Controls.Primitives;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed class WallpaperAppearanceTests
{
    [Fact]
    public void AppearanceUsesLuminanceDetailAndColorAndIgnoresTransparentPixels()
    {
        var light = ReadabilityRecommendation.Estimate([255, 255, 255, 255])!.Value;
        var dark = ReadabilityRecommendation.Estimate([0, 0, 0, 255])!.Value;
        Assert.Equal(new(.65, 4, .56, .08), light);
        Assert.Equal(new(.65, 4, .08, .56), dark);
        Assert.Equal(light, ReadabilityRecommendation.Estimate([255, 255, 255, 255, 0, 0, 0, 0]));
        Assert.Null(ReadabilityRecommendation.Estimate([255, 255, 255, 0]));
        var mixed = ReadabilityRecommendation.Estimate([255, 255, 255, 255, 0, 0, 0, 255])!.Value;
        Assert.Equal(24, mixed.BlurPx);
        Assert.True(mixed.PanelOpacity > light.PanelOpacity);
        Assert.True(ReadabilityRecommendation.Estimate([255, 0, 0, 255])?.BlurPx > dark.BlurPx);
        Assert.Throws<ArgumentException>(() => ReadabilityRecommendation.Estimate([1, 2, 3]));
    }

    [Fact]
    public void AppearanceOnlyPersistsUserChoicesAndRoundTripsEveryRegion()
    {
        var editor = new WallpaperEditorViewModel(new AppTextProvider());
        var before = SettingsV3.CreateDefault();
        editor.ApplySettings(before);
        var codec = new SettingsDocumentCodec(null);
        var original = Encoding.UTF8.GetString(codec.SerializeVersion3(before));
        Assert.DoesNotContain("appearance", original, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("automaticReadability", original, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<System.Text.Json.JsonException>(() =>
            codec.DeserializeVersion2("""{"schemaVersion":2,"profiles":[{"appearance":{}}]}"""u8.ToArray()));
        editor.ApplyPreset(editor.Presets[4]);
        editor.AutomaticReadability = true;
        editor.SetTint(false, 0x184870);
        editor.SetTint(true, 0xffddcc);
        var draft = editor.ProjectOnto(before);
        Assert.False(SettingsV3Comparer.UiDirtyEquals(before, draft));
        var copy = codec.DeserializeVersion3(codec.SerializeVersion3(draft));
        Assert.True(SettingsV3Comparer.DurableEquals(draft, copy));
        Assert.True(copy.AutomaticReadability);
        var profile = copy.ResolveProfile(SemanticRegion.Global);
        Assert.Equal(0x184870, profile.Appearance!.DarkTint);
        Assert.Equal(0xffddcc, profile.Appearance.LightTint);
        Assert.Equal(editor.SidebarGlass, profile.Appearance.Sidebar);
        Assert.Equal(editor.ConversationGlass, profile.Appearance.Conversation);
        Assert.Equal(editor.ComposerGlass, profile.Appearance.Composer);
        Assert.Throws<SettingsValidationException>(() =>
            (profile with { Appearance = new() { Sidebar = new(.1, double.NaN) } }).Validate());
        Assert.Throws<SettingsValidationException>(() =>
            (profile with { Appearance = new() { DarkTint = 0x1000000 } }).Validate());
        editor.ApplyPreset(editor.Presets[1]);
        Assert.True(SettingsV3Comparer.DurableEquals(before, editor.ProjectOnto(before)));
    }

    [Fact]
    public void AppearanceManualAdjustmentsStartAtTheDisplayedValueAndDoNotEditOtherRegions()
    {
        var editor = new WallpaperEditorViewModel(new AppTextProvider()) { AutomaticReadability = true };
        var edits = 0;
        editor.DraftChanged += (_, _) => edits++;
        editor.SetRecommendation(new(.89, 17, .37, .26));
        editor.SelectedArea = 2;
        Assert.Equal(0, edits);
        Assert.Equal(.89, editor.SelectedOpacity);
        editor.SelectedOpacity = .4;
        Assert.True(editor.AutomaticReadability);
        editor.SetRecommendation(new(.70, 7, .15, .52));
        Assert.Equal(new(.40, 17), editor.ConversationGlass);
        Assert.Equal(new(.70, 7), editor.ComposerGlass);
        Assert.Equal(1, edits);
        editor.ResetArea();
        Assert.Null(editor.Appearance);
        Assert.Equal(7, editor.SelectedBlur);
        editor.SelectedArea = 0;
        editor.SelectedBlur = 9;
        Assert.Equal(3, edits);
        Assert.False(editor.AutomaticReadability);
        Assert.Equal(.70, editor.PanelOpacity);
        Assert.Equal(.15, editor.DarkOverlay);
        Assert.Equal(.52, editor.LightOverlay);
        Assert.Equal(9, editor.BlurPx);
    }
}

public sealed partial class MainWindowLayoutTests
{
    [Fact]
    public void AppearanceAreaSwitchAndTintConfirmationDoNotCommitIntermediateValues()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                ArrangeWindow(window, 1180, 840);
                var editor = fixture.ViewModel.Editor;
                var pane = window.InspectorPane;
                editor.ApplyPreset(editor.Presets[4]);
                pane.AreaPicker.SelectedIndex = 1;
                ArrangeWindow(window, 1180, 840);
                Assert.Equal(.36, pane.PanelOpacitySlider.Value);
                Assert.Equal(.36, window.PreviewView.LeftGlassSurface.Opacity);
                Assert.Equal(.82, window.PreviewView.ComposerGlassSurface.Opacity);
                pane.AreaPicker.SelectedIndex = 0;
                Assert.Equal(.66, pane.PanelOpacitySlider.Value);
                Assert.Equal(.66, editor.PanelOpacity);
                Assert.Same(editor.Presets[4], editor.CurrentPreset);
                pane.InspectorScroller.ScrollToBottom();
                ArrangeWindow(window, 1180, 840);
                pane.DarkTintButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.True(pane.TintFlyout.IsOpen);
                pane.TintInput.Text = "#12XX00";
                Assert.False(pane.ConfirmTint.IsEnabled);
                pane.TintInput.Text = "#26509a";
                Assert.True(pane.ConfirmTint.IsEnabled);
                Assert.Null(editor.Appearance!.DarkTint);
                pane.ConfirmTint.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal("#26509A", editor.DarkTintHex);
                Assert.False(pane.TintFlyout.IsOpen);
                fixture.ViewModel.UndoCommand.Execute(null);
                Assert.Same(editor.Presets[4], editor.CurrentPreset);
            }
            finally
            {
                CloseWindow(window, fixture);
            }
        });
    }
}
