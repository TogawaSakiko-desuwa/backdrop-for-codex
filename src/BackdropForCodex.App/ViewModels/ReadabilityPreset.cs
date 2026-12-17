using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.ViewModels;

/// <summary>Presets are shorthand for the four existing profile values. There is no new settings field.</summary>
public sealed record ReadabilityPreset(
    string Name, double PanelOpacity, double BlurPx, double DarkOverlay, double LightOverlay)
{
    internal static IReadOnlyList<ReadabilityPreset> CreateChoices(IAppTextProvider text)
    {
        var defaults = WallpaperProfile.CreateDefault();
        return Array.AsReadOnly<ReadabilityPreset>(
        [
            new(text.GetStringOrFallback("Preset_Clear", "Clear"), .62, 0, .06, .05),
            new(text.GetStringOrFallback("Preset_Balanced", "Balanced"),
                defaults.PanelOpacity, defaults.BlurPx, defaults.DarkOverlay, defaults.LightOverlay),
            new(text.GetStringOrFallback("Preset_Frost", "Frost"), .65, 24, .22, .34),
            new(text.GetStringOrFallback("Preset_Focus", "Focus"), .91, 12, .54, .52),
        ]);
    }

    internal bool Matches(WallpaperEditorViewModel editor) =>
        Matches(editor.PanelOpacity, editor.BlurPx, editor.DarkOverlay, editor.LightOverlay);

    internal bool Matches(WallpaperProfile profile) =>
        Matches(profile.PanelOpacity, profile.BlurPx, profile.DarkOverlay, profile.LightOverlay);

    private bool Matches(double opacity, double blur, double dark, double light) =>
        Math.Abs(PanelOpacity - opacity) < .000001 &&
        Math.Abs(BlurPx - blur) < .000001 &&
        Math.Abs(DarkOverlay - dark) < .000001 &&
        Math.Abs(LightOverlay - light) < .000001;
}
