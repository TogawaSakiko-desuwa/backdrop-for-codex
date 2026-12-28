using System.IO;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.App.Services.Switching;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal void ConfirmSwitching(SwitchingMode mode, bool needsApply)
    {
        if (IsStatusOpen && StatusTone != UiStatusTone.Success)
        {
            return;
        }

        var key = mode switch
        {
            SwitchingMode.Playlist => "SmartEditor_Playlist",
            SwitchingMode.Theme => "SmartEditor_Theme",
            SwitchingMode.Schedule => "SmartEditor_Schedule",
            _ => "SmartEditor_Disabled",
        };
        var title = _text.GetString(key);
        if (mode != SwitchingMode.Off)
        {
            title += " · " + _text.GetString(needsApply ? "SmartEditor_Pending" : "SmartEditor_Enabled");
        }

        ShowStatus(title, needsApply ? ApplyButtonText : title, UiStatusTone.Success);
    }

    // The dialog can append several batches to its own copy. Canceling it never
    // needs to undo a change in the workbench or in the user's saved profiles.
    internal Task<SettingsV3> StageSwitchingFilesAsync(
        SettingsV3 baseline, string[] paths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(paths);
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        var inputs = paths.ToArray();
        return Task.Run(async () =>
        {
            if (inputs.Length == 0 || inputs.Any(path => !LocalMediaCatalog.IsLocalPath(path)))
            {
                throw new InvalidDataException("Select local wallpaper files.");
            }

            var selected = inputs.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            LocalMediaProfileImport.EnsureSelectionCanFit(selected.Length);
            foreach (var path in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // The gallery also accepts folders. Here the user picked individual
                // files, so never expand a folder into an unrequested collection.
                if (!LocalMediaCatalog.IsSingleMediaFile(path))
                {
                    throw new GalleryFileException(Path.GetFileName(path), new IOException("Unavailable wallpaper."));
                }
            }

            var scan = LocalMediaCatalog.Discover(selected, cancellationToken);
            if (scan.Truncated || scan.UnavailableSources != 0 ||
                !scan.Entries.Select(entry => entry.Path).SequenceEqual(selected, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The selected wallpaper files changed during import.");
            }

            var preview = new SafeMediaPreviewService(_sourceRegistry);
            var media = new List<MediaReference>(selected.Length);
            foreach (var entry in scan.Entries)
            {
                media.Add(await InspectGalleryEntryAsync(preview, entry, cancellationToken).ConfigureAwait(false));
            }

            cancellationToken.ThrowIfCancellationRequested();
            var staged = LocalMediaProfileImport.Append(baseline, media);
            // Imports are staged before the user can reorder or remove entries.
            // The dialog binds Global from the final selection at save time.
            return (staged with { RegionBindings = baseline.RegionBindings }).CreateSnapshot();
        }, cancellationToken);
    }

    internal async Task<bool> SaveSwitchingDraftAsync(SettingsV3 baseline, SettingsV3 staged)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(staged);
        if (_isDisposed || !CanEditDraft || IsBusy ||
            !SettingsV3Comparer.DurableEquals(baseline, _wallpaper.Workspace.Draft))
        {
            return false;
        }

        if (!SettingsV3Comparer.UiDirtyEquals(baseline, staged))
        {
            var imported = staged.MediaCatalog.Skip(baseline.MediaCatalog.Count)
                .Select(media => media.SourceIdentifier).ToHashSet(StringComparer.OrdinalIgnoreCase);
            PublishValidatedGalleryDraft(staged, imported);
        }

        if (!SettingsV3Comparer.DurableEquals(staged, _wallpaper.Workspace.Draft))
        {
            return false;
        }

        await SaveDraftAsync().ConfigureAwait(true);
        // The regular Save path reports failures in the workbench and retains the
        // draft for retry. Only publish rules after the selected profiles persisted.
        var current = _wallpaper.Workspace;
        return !_isDisposed && SettingsV3Comparer.UiDirtyEquals(staged, current.SavedDesired) &&
            SettingsV3Comparer.UiDirtyEquals(staged, current.Draft);
    }
}
