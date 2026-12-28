using System.Globalization;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.Core.Settings;

/// <summary>Builds a single, saveable editor change from validated local references.</summary>
public static class LocalMediaProfileImport
{
    private static readonly SettingsDocumentCodec Codec = new(null);

    // In the v3 writer even the shortest local media record plus its profile
    // occupies more than 512 bytes. This floor rejects impossible selections
    // before opening files. The final decision still uses the exact payload.
    internal const int MinimumPairBytes = 512;

    public static void EnsureSelectionCanFit(int distinctFileCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(distinctFileCount);
        if ((long)distinctFileCount * MinimumPairBytes > SettingsRepository.MaximumDocumentBytes)
        {
            throw new SettingsRepositoryException("The settings document exceeds the size limit.");
        }
    }

    public static SettingsV3 Append(SettingsV3 draft, IReadOnlyList<MediaReference> selection)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.Count == 0)
        {
            throw new ArgumentException("Select at least one local file.", nameof(selection));
        }

        var template = draft.ResolveProfile(SemanticRegion.Global);
        var profiles = draft.Profiles.ToList();
        var names = new HashSet<string>(profiles.Select(item => item.Name), StringComparer.OrdinalIgnoreCase);
        var nextSuffix = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var catalog = draft.MediaCatalog.ToList();
        var byPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < catalog.Count; index++)
        {
            if (catalog[index].SourceKind == MediaSourceKind.LocalFile)
            {
                byPath.TryAdd(catalog[index].SourceIdentifier, index);
            }
        }

        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in selection)
        {
            var media = ValidateLocalReference(reference);
            var path = media.SourceIdentifier;

            if (!added.Add(path))
            {
                continue;
            }

            EnsureSelectionCanFit(added.Count);
            if (byPath.TryGetValue(path, out var index))
            {
                media = media with { MediaId = catalog[index].MediaId };
                catalog[index] = media;
            }
            else
            {
                catalog.Add(media);
            }

            // Carry across the visual treatment. Crop focus and audio belong to the
            // previous file, so each new wallpaper starts centered and silent.
            profiles.Add(new WallpaperProfile
            {
                Name = CreateName(names, nextSuffix, path),
                MediaId = media.MediaId,
                Fit = template.Fit,
                PanelOpacity = template.PanelOpacity,
                Appearance = template.Appearance,
                BlurPx = template.BlurPx,
                DarkOverlay = template.DarkOverlay,
                LightOverlay = template.LightOverlay,
                PerformancePolicy = template.PerformancePolicy,
            });
        }

        var bindings = new Dictionary<SemanticRegion, Guid>(draft.RegionBindings)
        {
            [SemanticRegion.Global] = profiles[draft.Profiles.Count].ProfileId,
        };
        var result = (draft with
        {
            Profiles = profiles,
            MediaCatalog = catalog,
            RegionBindings = bindings,
        }).CreateSnapshot();
        _ = Codec.SerializeVersion3(result);
        return result;
    }

    internal static MediaReference ValidateLocalReference(MediaReference reference)
    {
        var media = SettingsV3.CreateVersion3MediaSnapshot(reference);
        if (media.SourceKind != MediaSourceKind.LocalFile ||
            !LocalMediaCatalog.IsLocalPath(media.SourceIdentifier) ||
            media.LastKnownKind is not (MediaKind.Image or MediaKind.Video) ||
            LocalMediaCatalog.InferKind(media.SourceIdentifier) != media.LastKnownKind)
        {
            throw new ArgumentException("Expected a local image or video.", nameof(reference));
        }

        return media;
    }

    private static string CreateName(HashSet<string> names, Dictionary<string, int> nextSuffix, string path)
    {
        var stem = WallpaperDisplayNameSanitizer.Sanitize(Path.GetFileNameWithoutExtension(path));
        if (stem.Length == 0)
        {
            stem = WallpaperDisplayNameSanitizer.Sanitize(Path.GetFileName(path));
        }

        stem = TrimName(stem, WallpaperProfile.MaximumNameLength);
        if (names.Add(stem))
        {
            return stem;
        }

        for (var index = nextSuffix.GetValueOrDefault(stem, 2); ; index++)
        {
            var suffix = string.Create(CultureInfo.InvariantCulture, $" {index}");
            var candidate = TrimName(stem, WallpaperProfile.MaximumNameLength - suffix.Length) + suffix;
            if (names.Add(candidate))
            {
                nextSuffix[stem] = index + 1;
                return candidate;
            }
        }
    }

    private static string TrimName(string name, int limit)
    {
        if (name.Length <= limit)
        {
            return name;
        }

        var length = 0;
        foreach (var offset in StringInfo.ParseCombiningCharacters(name))
        {
            if (offset > limit)
            {
                break;
            }

            length = offset;
        }

        return length == 0 ? "Wallpaper" : name[..length].TrimEnd();
    }
}
