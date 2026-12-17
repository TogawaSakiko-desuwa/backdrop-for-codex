using BackdropForCodex.App.Services.Media;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    /// <returns>The number of repaired profiles, or null if the operation was abandoned.</returns>
    internal async Task<int?> RelinkProfilesAsync(
        IReadOnlySet<Guid> selection,
        string location,
        bool folder,
        Func<int, int, Task<bool>>? confirm,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_isDisposed || !CanEditDraft)
        {
            return null;
        }

        var baseline = _wallpaper.Workspace.Draft;
        var cards = ProfileCards.Where(card => selection.Contains(card.ProfileId) && card.CanRelink).ToArray();
        if (cards.Length == 0)
        {
            return 0;
        }

        var sources = cards.Select(card => card.ReferenceSnapshot!).DistinctBy(media => media.MediaId).ToArray();
        var matches = await Task.Run(() =>
            FindRelinkMatches(location, folder, sources, cancellationToken), cancellationToken).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        var selected = cards.Where(card => card.MediaId is { } id && matches.ContainsKey(id))
            .Select(card => card.ProfileId).ToHashSet();
        if (selected.Count == 0)
        {
            return 0;
        }

        if (!IsCurrent() || (folder && (confirm is null || !await confirm(selected.Count, cards.Length))))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent())
        {
            return null;
        }

        // Read the chosen files only after confirmation. If one can't be opened
        // there is no partial edit, even if earlier candidates were valid.
        var result = await Task.Run(async () =>
        {
            var preview = new SafeMediaPreviewService(_sourceRegistry);
            var replacements = new Dictionary<Guid, MediaReference>(matches.Count);
            foreach (var (id, entry) in matches)
            {
                replacements.Add(id, await InspectGalleryEntryAsync(preview, entry, cancellationToken)
                    .ConfigureAwait(false));
            }

            cancellationToken.ThrowIfCancellationRequested();
            var updated = LocalMediaRelink.Apply(baseline, selected, replacements);
            var paths = replacements.Values.Select(item => item.SourceIdentifier)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return (Draft: updated, Available: paths);
        }, cancellationToken).ConfigureAwait(true);

        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent())
        {
            return null;
        }

        PublishValidatedGalleryDraft(result.Draft, result.Available);
        return selected.Count;

        bool IsCurrent() => !_isDisposed && CanEditDraft &&
            SettingsV3Comparer.DurableEquals(baseline, _wallpaper.Workspace.Draft) &&
            ProfileCards.Count(card => selected.Contains(card.ProfileId) && card.CanRelink) == selected.Count;
    }

    private static IReadOnlyDictionary<Guid, LocalMediaEntry> FindRelinkMatches(
        string location, bool folder, MediaReference[] sources, CancellationToken cancellationToken)
    {
        if (!folder && (sources.Length != 1 || !LocalMediaCatalog.IsSingleMediaFile(location)))
        {
            return new Dictionary<Guid, LocalMediaEntry>();
        }

        var scan = LocalMediaCatalog.Discover([location], cancellationToken);
        if (folder)
        {
            return LocalMediaRelink.MatchFolder(sources, scan.Entries);
        }

        var match = new Dictionary<Guid, LocalMediaEntry>();
        if (scan.Entries is [var file] && file.Kind == sources[0].LastKnownKind)
        {
            match.Add(sources[0].MediaId, file);
        }

        return match;
    }
}
