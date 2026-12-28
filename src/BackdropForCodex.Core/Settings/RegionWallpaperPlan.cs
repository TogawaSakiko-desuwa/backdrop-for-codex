using BackdropForCodex.Core.Media;

namespace BackdropForCodex.Core.Settings;

public sealed record ResolvedRegionBinding(
    SemanticRegion Observed,
    SemanticRegion Applied,
    WallpaperProfile Profile,
    MediaReference? Media);

/// <summary>
/// The preview supports only direct media. A manually selected Scene or Web project retains
/// its existing activation path. A regional change can never authorize a project window.
/// </summary>
public static class RegionWallpaperPlan
{
    internal static bool IsUnavailable(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or NotSupportedException or
            WallpaperEngineUnavailableException or WallpaperEngineProjectUnavailableException;

    public static bool IsActive(SettingsV3 settings) => IsActive(settings, observing: false);

    internal static bool IsActive(SettingsV3 settings, bool observing)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.RegionSwitchingEnabled)
        {
            return false;
        }

        var global = settings.ResolveProfile(SemanticRegion.Global);
        return CanBind(settings, global) &&
            (IsOverride(SemanticRegion.Home) || IsOverride(SemanticRegion.Conversation));

        bool IsOverride(SemanticRegion region)
        {
            // A matching profile alone does not start observation on Apply. During
            // rotation Global can temporarily equal an explicitly pinned page.
            if (!settings.RegionBindings.TryGetValue(region, out var id) || (!observing && id == global.ProfileId))
            {
                return false;
            }

            var profile = settings.ResolveProfile(region);
            return (global.MediaId.HasValue || profile.MediaId.HasValue) && CanBind(settings, profile);
        }
    }

    public static bool CanBind(SettingsV3 settings, WallpaperProfile profile)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(profile);
        return profile.MediaId is not { } id ||
            settings.FindMedia(id) is
            {
                LastKnownKind: MediaKind.Image or MediaKind.Video,
                LastKnownContentKind: WallpaperContentKind.Image or WallpaperContentKind.Video
                    or WallpaperContentKind.Unknown,
            };
    }

    public static ResolvedRegionBinding Resolve(SettingsV3 settings, SemanticRegion observed) =>
        Resolve(settings, observed, observing: false);

    internal static ResolvedRegionBinding Resolve(SettingsV3 settings, SemanticRegion observed, bool observing)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var applied = SemanticRegion.Global;
        if (observed is SemanticRegion.Home or SemanticRegion.Conversation &&
            IsActive(settings, observing) && settings.RegionBindings.ContainsKey(observed) &&
            CanBind(settings, settings.ResolveProfile(observed)))
        {
            applied = observed;
        }

        var profile = settings.ResolveProfile(applied);
        return new ResolvedRegionBinding(
            observed,
            applied,
            profile,
            profile.MediaId is { } mediaId ? settings.FindMedia(mediaId) : null);
    }
}
