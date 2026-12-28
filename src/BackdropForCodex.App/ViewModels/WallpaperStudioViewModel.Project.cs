using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.App.ViewModels;

internal sealed partial class WallpaperStudioViewModel
{
    private Task<string?>? _sourceHash;

    // The compare/reset image is the original media. The last successful
    // save can be a different edit, including when reopening an old project.
    private StudioProject CurrentProject =>
        new(_recipe, _size, _motion, _edits, _clip, SourcePath);

    internal StudioProject SavedProject { get; private set; }
    internal bool HasUnsavedEdits => !SavedProject.Matches(CurrentProject);
    internal event EventHandler? DocumentChanged;

    internal StudioProject? MissingSource { get; set; }
    internal StudioProject.VerifiedSource? VerifiedSource { get; private set; }
    public bool CanLocateSource => MissingSource is not null;

    internal async Task<StudioDraftEdit> CaptureDraftAsync(CancellationToken token)
    {
        var document = CurrentProject;
        var saved = SavedProject;
        var fallback = MissingSource is { ExpectedSourceHash: { } originalHash } original
            ? new StudioDraftFallback(original, originalHash) : null;
        // Photos are immutable snapshots and the video lease pins its input.
        // A long video must only be hashed once, even during a slider drag.
        if (_sourceHash is null or { IsFaulted: true } or { IsCanceled: true })
        {
            _sourceHash = StudioProject.SourceHashAsync(_photo, _video, _lifetime.Token);
        }

        return new StudioDraftEdit(document, saved, await _sourceHash.WaitAsync(token), fallback);
    }

    private async Task<bool> CanSaveCopyAsync(string path, IReadOnlyList<string?>? protectedPaths,
        string? studioFolder, CancellationToken token)
    {
        var extension = ProducesVideo ? ".mp4" : ".png";
        var problem = await Task.Run(() =>
        {
            var resolved = LocalFileExport.ResolveDestination(path, extension);
            var destination = Path.GetFullPath(path);
            bool IsDestination(string? candidate) => LocalMediaCatalog.IsLocalPath(candidate) &&
                (string.Equals(destination, Path.GetFullPath(candidate!), StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(resolved, Path.GetFullPath(candidate!), StringComparison.OrdinalIgnoreCase));
            if (IsDestination(SourcePath) || IsDestination(MissingSource?.SourcePath) ||
                protectedPaths?.Any(IsDestination) == true)
            {
                return "Studio_KeepOriginal";
            }

            var isStudioOutput = StudioProject.IsOutput(studioFolder, resolved) ||
                StudioProject.IsOutput(studioFolder, destination);
            return StudioProject.HasArchive(resolved, requireUsableDirectory: isStudioOutput) ||
                !string.Equals(destination, resolved, StringComparison.OrdinalIgnoreCase) &&
                StudioProject.HasArchive(destination, requireUsableDirectory: isStudioOutput)
                ? "Project_KeepOutput" : null;
        }, token);
        token.ThrowIfCancellationRequested();
        if (problem is null)
        {
            return true;
        }

        ShowError(problem);
        return false;
    }

    internal async Task<bool> ExportProjectAsync(string output)
    {
        if (!CanEdit)
        {
            return false;
        }

        var project = CurrentProject;
        string? staged = null;
        try
        {
            staged = StudioProject.Stage(output);
            var publishing = false;
            var success = await ExportAsync(staged, overwrite: false, token =>
            {
                publishing = true;
                return project.PublishAsync(staged, output, _photo, _video, token);
            });
            if (!success && publishing && Error is not null)
            {
                ShowError("Project_SaveFailed");
            }

            return success;
        }
        catch (Exception error) when (ProjectUnavailable(error))
        {
            ShowError("Project_SaveFailed");
            return false;
        }
        finally
        {
            if (staged is not null && File.Exists(staged))
            {
                File.Delete(staged);
            }
        }
    }

    internal static bool ProjectUnavailable(Exception error) => error is IOException or UnauthorizedAccessException or
        InvalidDataException or ArgumentException or NotSupportedException or MediaValidationException or
        CryptographicException or JsonException;

    internal static async Task<WallpaperStudioViewModel> OpenProjectAsync(
        IAppTextProvider text, StudioProject project, CancellationToken token, StudioProject? saved = null)
    {
        if (project.SourcePath is not { } path || project.Photo is not { } edits)
        {
            var baseline = saved ?? project;
            var design = new WallpaperStudioViewModel(text, baseline.Recipe, baseline.Size, baseline.Motion);
            if (saved is not null)
            {
                design.ApplyDocument(new StudioState(project.Recipe, project.Size, project.Motion, null, null), true);
            }

            return design;
        }

        PhotoArtwork? photo = null;
        VideoArtwork? video = null;
        WallpaperStudioViewModel? model = null;
        try
        {
            if (LocalMediaCatalog.InferKind(path) == MediaKind.Video)
            {
                video = await VideoArtwork.OpenAsync(path, token);
            }
            else
            {
                photo = await PhotoArtwork.OpenAsync(path, token);
            }

            var source = await project.VerifySourceAsync(photo, video, token);
            token.ThrowIfCancellationRequested();
            if (project.Clip is { } clip)
            {
                clip.Validate(video?.Duration ?? TimeSpan.FromSeconds(PhotoSeconds));
                // A work in progress may still need trimming before it can be exported.
                if (saved is null && (clip.Duration < VideoEditor.MinimumDuration || clip.Duration > VideoEditor.MaximumDuration) ||
                    (photo is not null && (clip.Start != TimeSpan.Zero || clip.End != TimeSpan.FromSeconds(PhotoSeconds))))
                {
                    throw new InvalidDataException("The saved motion range is unavailable.");
                }
            }

            model = new WallpaperStudioViewModel(text, project.Recipe, project.Size, photo: photo, video: video);
            video = null; // Owned by the editor from here on.
            var native = model.Oriented(edits);
            if (project.Size != (project.Clip is null ? native : VideoSize(native)) &&
                !ArtworkSize.Sizes.Contains(project.Size))
            {
                throw new InvalidDataException("The saved canvas is unavailable.");
            }

            // Keep the true source as the compare/reset baseline. Reopening a
            // project should neither flatten the crop nor create an undo entry.
            model.ApplyDocument(new StudioState(project.Recipe, project.Size, project.Motion, edits, project.Clip), true);
            model.SavedProject = saved is null ? model.CurrentProject : saved with { SourcePath = model.SourcePath };
            model.VerifiedSource = source;
            model._sourceHash = Task.FromResult(project.ExpectedSourceHash);
            return model;
        }
        catch
        {
            model?.Dispose();
            video?.Dispose();
            throw;
        }
    }
}
