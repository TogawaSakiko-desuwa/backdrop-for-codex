namespace BackdropForCodex.Core.Settings;

/// <summary>Missing regions inherit the profile's shared glass settings.</summary>
public sealed record PanelAppearance(double Opacity, double BlurPx)
{
    internal bool IsValid => double.IsFinite(Opacity) && Opacity is >= 0 and <= 1 &&
                             double.IsFinite(BlurPx) && BlurPx is >= 0 and <= 24;
}

/// <summary>RGB values are 24-bit colors. Null follows the light or dark theme.</summary>
public sealed record WallpaperAppearance
{
    public PanelAppearance? Sidebar { get; init; }
    public PanelAppearance? Conversation { get; init; }
    public PanelAppearance? Composer { get; init; }
    public int? DarkTint { get; init; }
    public int? LightTint { get; init; }

    internal bool IsValid =>
        Sidebar is not { IsValid: false } && Conversation is not { IsValid: false } &&
        Composer is not { IsValid: false } &&
        DarkTint is not (< 0 or > 0xffffff) && LightTint is not (< 0 or > 0xffffff);
}
