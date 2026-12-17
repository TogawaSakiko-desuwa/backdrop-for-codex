using System.Collections.ObjectModel;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.Core.Settings;

/// <summary>Reconnects selected profiles after local files have moved. Never touches the files.</summary>
public static class LocalMediaRelink
{
    private static readonly SettingsDocumentCodec Codec = new(null);

    public static IReadOnlyDictionary<Guid, LocalMediaEntry> MatchFolder(
        IEnumerable<MediaReference> sources,
        IEnumerable<LocalMediaEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(entries);
        var candidates = entries
            .GroupBy(entry => Path.GetFileName(entry.Path), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
        var matches = new Dictionary<Guid, LocalMediaEntry>();
        var groups = sources.Where(source => source.SourceKind == MediaSourceKind.LocalFile)
            .DistinctBy(source => source.MediaId)
            .GroupBy(source => Path.GetFileName(source.SourceIdentifier), StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            // A shared base name is ambiguous. Never infer a match from a display
            // name, extension change, similar spelling or directory order.
            if (group.Count() == 1 && candidates.TryGetValue(group.Key, out var target) &&
                target.Kind == group.First().LastKnownKind)
            {
                matches.Add(group.First().MediaId, target);
            }
        }

        return new ReadOnlyDictionary<Guid, LocalMediaEntry>(matches);
    }

    public static SettingsV3 Apply(
        SettingsV3 draft,
        IReadOnlySet<Guid> selectedProfiles,
        IReadOnlyDictionary<Guid, MediaReference> replacements)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(selectedProfiles);
        ArgumentNullException.ThrowIfNull(replacements);
        if (replacements.Count == 0)
        {
            return draft;
        }

        var catalog = draft.MediaCatalog.ToList();
        var byId = catalog.Select((item, index) => (item.MediaId, index))
            .ToDictionary(pair => pair.MediaId, pair => pair.index);
        var byPath = new Dictionary<string, MediaReference>(StringComparer.OrdinalIgnoreCase);
        foreach (var media in catalog.Where(item => item.SourceKind == MediaSourceKind.LocalFile))
        {
            byPath.TryAdd(media.SourceIdentifier, media);
        }

        var selected = new HashSet<Guid>();
        var retained = new HashSet<Guid>();
        foreach (var profile in draft.Profiles)
        {
            if (profile.MediaId is { } id)
            {
                (selectedProfiles.Contains(profile.ProfileId) ? selected : retained).Add(id);
            }
        }

        var validated = replacements.ToDictionary(
            pair => pair.Key, pair => LocalMediaProfileImport.ValidateLocalReference(pair.Value));
        var destinations = validated.Values.Select(item => item.SourceIdentifier)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var remapped = new Dictionary<Guid, Guid>();
        foreach (var (id, replacement) in validated)
        {
            if (!selected.Contains(id) || !byId.TryGetValue(id, out var index) ||
                catalog[index].SourceKind != MediaSourceKind.LocalFile ||
                catalog[index].LastKnownKind != replacement.LastKnownKind)
            {
                throw new ArgumentException("A replacement must match the selected local source.", nameof(replacements));
            }

            if (byPath.TryGetValue(replacement.SourceIdentifier, out var existing))
            {
                if (existing.LastKnownKind != replacement.LastKnownKind)
                {
                    throw new ArgumentException("The catalog contains a different media type.", nameof(replacements));
                }

                remapped.Add(id, existing.MediaId);
                continue;
            }

            var updated = replacement;
            if (retained.Contains(id) || destinations.Contains(catalog[index].SourceIdentifier))
            {
                // An unselected profile still uses the old record. Split just the
                // repaired profiles without silently changing that other reference.
                updated = replacement with { MediaId = Guid.CreateVersion7() };
                catalog.Add(updated);
            }
            else
            {
                // Keep the original identity, including any recent-item reference.
                byPath.Remove(catalog[index].SourceIdentifier);
                updated = replacement with { MediaId = id };
                catalog[index] = updated;
            }

            byPath.Add(updated.SourceIdentifier, updated);
            remapped.Add(id, updated.MediaId);
        }

        var profiles = draft.Profiles.Select(profile =>
            selectedProfiles.Contains(profile.ProfileId) && profile.MediaId is { } id &&
            remapped.TryGetValue(id, out var replacementId) && replacementId != id
                ? profile with { MediaId = replacementId }
                : profile).ToArray();
        var result = (draft with { Profiles = profiles, MediaCatalog = catalog }).CreateSnapshot();
        _ = Codec.SerializeVersion3(result);
        return result;
    }
}
