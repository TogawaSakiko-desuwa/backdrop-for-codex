using BackdropForCodex.Core.Media;

namespace BackdropForCodex.Core.Settings;

/// <summary>
/// Defines the three intentionally different equality boundaries used by the V3 workspace.
/// </summary>
public static class SettingsV3Comparer
{
    /// <summary>
    /// Compares every durable schema-three value. Collection order is significant except for
    /// region bindings, whose serialized meaning is a mapping.
    /// </summary>
    public static bool DurableEquals(SettingsV3? left, SettingsV3? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null ||
            left.SchemaVersion != right.SchemaVersion ||
            left.AcceptedCdpRisk != right.AcceptedCdpRisk ||
            left.AutomaticReadability != right.AutomaticReadability ||
            left.RegionSwitchingEnabled != right.RegionSwitchingEnabled ||
            !string.Equals(
                GetLastCompatibilityProfileId(left),
                GetLastCompatibilityProfileId(right),
                StringComparison.Ordinal) ||
            !ProfilesEqual(left.Profiles, right.Profiles) ||
            !MediaCatalogEqual(left.MediaCatalog, right.MediaCatalog) ||
            !left.RecentMediaIds.SequenceEqual(right.RecentMediaIds))
        {
            return false;
        }

        return RegionBindingsEqual(left.RegionBindings, right.RegionBindings);
    }

    /// <summary>
    /// Compares values whose divergence makes an editor draft dirty. Risk acceptance,
    /// recent-media ordering, and the deprecated compatibility marker are persisted
    /// independently and therefore do not make the wallpaper draft dirty.
    /// </summary>
    public static bool UiDirtyEquals(SettingsV3? left, SettingsV3? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null ||
            left.SchemaVersion != right.SchemaVersion ||
            left.RegionSwitchingEnabled != right.RegionSwitchingEnabled ||
            left.AutomaticReadability != right.AutomaticReadability ||
            !ProfilesEqual(left.Profiles, right.Profiles) ||
            !MediaCatalogEqual(left.MediaCatalog, right.MediaCatalog))
        {
            return false;
        }

        return RegionBindingsEqual(left.RegionBindings, right.RegionBindings);
    }

    /// <summary>
    /// Only compare surfaces that the runtime can display. Empty profiles always show
    /// the official background, independent of their visual settings.
    /// </summary>
    public static bool RuntimeEquivalent(SettingsV3? left, SettingsV3? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        if (!TryResolveGlobalSurface(left, out var leftProfile, out var leftMedia) ||
            !TryResolveGlobalSurface(right, out var rightProfile, out var rightMedia))
        {
            return false;
        }

        if ((left.AutomaticReadability != right.AutomaticReadability &&
             (leftMedia is not null || RegionWallpaperPlan.IsActive(left))) ||
            !SurfaceEquals(leftProfile!, leftMedia, rightProfile!, rightMedia))
        {
            return false;
        }

        var switching = RegionWallpaperPlan.IsActive(left);
        return switching == RegionWallpaperPlan.IsActive(right) &&
            (!switching ||
             (RegionEquals(left, right, SemanticRegion.Home) &&
              RegionEquals(left, right, SemanticRegion.Conversation)));
    }

    private static bool RegionEquals(SettingsV3 left, SettingsV3 right, SemanticRegion region)
    {
        var first = RegionWallpaperPlan.Resolve(left, region);
        var second = RegionWallpaperPlan.Resolve(right, region);
        return first.Applied == second.Applied &&
            SurfaceEquals(first.Profile, first.Media, second.Profile, second.Media);
    }

    private static bool SurfaceEquals(
        WallpaperProfile leftProfile,
        MediaReference? leftMedia,
        WallpaperProfile rightProfile,
        MediaReference? rightMedia)
    {
        if (leftMedia is null || rightMedia is null)
        {
            return leftMedia is null && rightMedia is null;
        }

        return MediaRuntimeEquals(leftMedia, rightMedia) &&
               (leftMedia.LastKnownContentKind is not (WallpaperContentKind.Scene or WallpaperContentKind.Web) ||
                leftProfile.PerformancePolicy == rightProfile.PerformancePolicy) &&
               leftProfile.Fit == rightProfile.Fit &&
               leftProfile.FocusX.Equals(rightProfile.FocusX) &&
               leftProfile.FocusY.Equals(rightProfile.FocusY) &&
               leftProfile.Appearance == rightProfile.Appearance &&
               leftProfile.PanelOpacity.Equals(rightProfile.PanelOpacity) &&
               leftProfile.BlurPx.Equals(rightProfile.BlurPx) &&
               leftProfile.DarkOverlay.Equals(rightProfile.DarkOverlay) &&
               leftProfile.LightOverlay.Equals(rightProfile.LightOverlay);
    }

    private static bool ProfilesEqual(
        IReadOnlyList<WallpaperProfile>? left,
        IReadOnlyList<WallpaperProfile>? right)
    {
        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        for (var index = 0; index < left.Count; index++)
        {
            if (left[index] != right[index])
            {
                return false;
            }
        }

        return true;
    }

    private static bool MediaCatalogEqual(
        IReadOnlyList<MediaReference>? left,
        IReadOnlyList<MediaReference>? right)
    {
        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        for (var index = 0; index < left.Count; index++)
        {
            if (left[index] != right[index])
            {
                return false;
            }
        }

        return true;
    }

    private static bool RegionBindingsEqual(
        IReadOnlyDictionary<SemanticRegion, Guid>? left,
        IReadOnlyDictionary<SemanticRegion, Guid>? right)
    {
        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        foreach (var binding in left)
        {
            if (!right.TryGetValue(binding.Key, out var profileId) ||
                profileId != binding.Value)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryResolveGlobalSurface(
        SettingsV3 settings,
        out WallpaperProfile? profile,
        out MediaReference? media)
    {
        profile = null;
        media = null;

        if (settings.Profiles is null ||
            settings.MediaCatalog is null ||
            settings.RegionBindings is null ||
            !settings.RegionBindings.TryGetValue(
                SemanticRegion.Global,
                out var globalProfileId))
        {
            return false;
        }

        profile = settings.Profiles.FirstOrDefault(
            candidate => candidate?.ProfileId == globalProfileId);
        if (profile is null)
        {
            return false;
        }

        if (profile.MediaId is not { } mediaId)
        {
            return true;
        }

        media = settings.MediaCatalog.FirstOrDefault(
            candidate => candidate?.MediaId == mediaId);
        return media is not null;
    }

    private static bool MediaRuntimeEquals(MediaReference left, MediaReference right)
    {
        if (left.SourceKind != right.SourceKind ||
            left.LastKnownKind != right.LastKnownKind ||
            left.LastKnownContentKind != right.LastKnownContentKind)
        {
            return false;
        }

        var comparison = left.SourceKind is
            MediaSourceKind.LocalFile or MediaSourceKind.WallpaperEngineLocalProject
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(
            left.SourceIdentifier,
            right.SourceIdentifier,
            comparison);
    }

#pragma warning disable CS0618 // Equality must include the deprecated durable field.
    private static string? GetLastCompatibilityProfileId(SettingsV3 settings) =>
        settings.LastCompatibilityProfileId;
#pragma warning restore CS0618
}
