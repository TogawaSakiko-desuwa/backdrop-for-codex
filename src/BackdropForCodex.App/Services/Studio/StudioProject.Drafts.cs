using System.IO;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.App.Services.Studio;

internal sealed record StudioDraftFallback(StudioProject Project, string SourceHash);

internal sealed record StudioDraftEdit(StudioProject Current, StudioProject Saved, string? SourceHash,
    StudioDraftFallback? RenderedFallback = null)
{
    internal void Validate()
    {
        if (Current is null || Saved is null || Current.SourcePath != Saved.SourcePath)
        {
            throw new InvalidDataException("Invalid studio draft.");
        }

        Current.Validate(SourceHash);
        Saved.Validate(SourceHash);
        if (RenderedFallback is { } fallback)
        {
            if (Current.SourcePath is null || fallback.Project?.SourcePath is null)
            {
                throw new InvalidDataException("Invalid original source for the rendered fallback.");
            }

            fallback.Project.Validate(fallback.SourceHash);
        }
    }
}

// A second session can be set aside while its source is temporarily unavailable.
// Both sessions share one encrypted, size-limited, atomically published checkpoint.
internal sealed record StudioDraft(StudioDraftEdit Active, StudioDraftEdit? Other, StudioDraft? Deferred = null)
{
    internal void Validate()
    {
        if (Active is null || Deferred?.Deferred is not null)
        {
            throw new InvalidDataException("Invalid studio recovery sessions.");
        }

        Active.Validate();
        Other?.Validate();
        if (Other is { } other && (Active.Current.SourcePath is null) == (other.Current.SourcePath is null))
        {
            throw new InvalidDataException("Duplicate studio draft source.");
        }

        Deferred?.Validate();
    }
}

internal sealed partial record StudioProject
{
    private sealed record Recovery(int Version, StudioDraft Draft);

    internal static string DraftPath(string folder) => Path.Combine(folder, ".projects", "Recovery.draft");

    // The workbench opens synchronously on the common path with no recovery file.
    internal static bool DraftExists(string folder)
    {
        var path = DraftPath(folder);
        try
        {
            LocalFileExport.ValidateDirectory(Path.GetDirectoryName(path)!);
            if ((File.GetAttributes(path) & (UnsafeAttributes | FileAttributes.Directory)) != 0)
            {
                throw new InvalidDataException("Invalid studio draft path.");
            }

            return true;
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    internal static Task<StudioDraft?> ReadDraftAsync(string folder, CancellationToken token) =>
        Task.Run(() =>
        {
            var path = DraftPath(folder);
            var recovery = ReadProtected<Recovery>(path, Purpose(path));
            if (recovery is null)
            {
                return null;
            }

            if (recovery is not { Version: 1, Draft: { Active: not null } draft })
            {
                throw new InvalidDataException("Unsupported studio draft.");
            }

            draft.Validate();
            return draft;
        }, token);

    internal static Task WriteDraftAsync(string folder, StudioDraft? draft, CancellationToken token) =>
        Task.Run(() =>
        {
            var path = DraftPath(folder);
            if (draft is null)
            {
                if (DraftExists(folder))
                {
                    token.ThrowIfCancellationRequested();
                    File.Delete(path);
                }

                return;
            }

            draft.Validate();
            EnsureFolder(folder);
            EnsureFolder(Path.GetDirectoryName(path)!);
            WriteProtected(path, Purpose(path), new Recovery(1, draft), overwrite: true, token);
        }, token);
}
