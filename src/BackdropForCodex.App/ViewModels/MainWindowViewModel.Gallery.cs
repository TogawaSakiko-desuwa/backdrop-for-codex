using System.IO;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.ViewModels;

internal sealed class GalleryFileException(string fileName, Exception cause)
    : IOException("The selected media could not be opened.", cause)
{
    public string FileName { get; } = fileName;
}

public sealed partial class MainWindowViewModel
{
    private IReadOnlySet<string>? _validatedGalleryPaths;

    internal async Task<bool> UseGalleryAsync(
        IReadOnlyList<LocalMediaEntry> files,
        bool createProfiles,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_isDisposed || !CanEditDraft || files.Count == 0 || (!createProfiles && files.Count != 1))
        {
            return false;
        }

        var selected = files.ToArray();
        var baseline = _wallpaper.Workspace.Draft;
        var result = await Task.Run(async () =>
        {
            if (createProfiles)
            {
                // LocalMediaCatalog deduplicates the selected paths before display.
                LocalMediaProfileImport.EnsureSelectionCanFit(selected.Length);
            }

            var preview = new SafeMediaPreviewService(_sourceRegistry);
            var references = new List<MediaReference>(selected.Length);
            foreach (var entry in selected)
            {
                references.Add(await InspectGalleryEntryAsync(preview, entry, cancellationToken)
                    .ConfigureAwait(false));
            }

            cancellationToken.ThrowIfCancellationRequested();
            var updated = createProfiles ? LocalMediaProfileImport.Append(baseline, references) : null;
            var available = references.Select(item => item.SourceIdentifier)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return (Draft: updated, First: references[0], Available: available);
        }, cancellationToken).ConfigureAwait(true);

        cancellationToken.ThrowIfCancellationRequested();
        if (_isDisposed || !CanEditDraft ||
            !SettingsV3Comparer.DurableEquals(baseline, _wallpaper.Workspace.Draft))
        {
            return false;
        }

        if (result.Draft is not null)
        {
            PublishValidatedGalleryDraft(result.Draft, result.Available);
        }
        else
        {
            SelectSource(result.First);
        }

        return true;
    }

    private static async Task<MediaReference> InspectGalleryEntryAsync(
        SafeMediaPreviewService preview, LocalMediaEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // A file can change between directory enumeration and the user's choice.
            return await preview.InspectLocalAsync(entry.Path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is
            IOException or UnauthorizedAccessException or ArgumentException or
            MediaReferenceValidationException or WallpaperSourceCapabilityException)
        {
            throw new GalleryFileException(entry.Name, exception);
        }
    }

    private void PublishValidatedGalleryDraft(SettingsV3 draft, IReadOnlySet<string> available)
    {
        // Projection can reuse the successful background probes for this one
        // publication. Media previews and playback always acquire their own lease.
        _validatedGalleryPaths = available;
        try
        {
            RestoreDraft(draft);
        }
        finally
        {
            _validatedGalleryPaths = null;
        }
    }
}
