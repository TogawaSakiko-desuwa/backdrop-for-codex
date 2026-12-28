using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.App.Services.Studio;

// Only the local account's Studio folder can host a project. The media itself
// is a portable, flattened export. It never contains a path to the original.
internal sealed partial record StudioProject(
    ArtworkRecipe Recipe, ArtworkSize Size, ArtworkMotion Motion,
    PhotoEdits? Photo, VideoEdits? Clip, string? SourcePath)
{
    private sealed record Archive(int Version, string RenderHash, string? SourceHash, StudioProject Project);

    private const int MaxArchiveBytes = 128 * 1024;
    private const string Extension = ".studio";
    private const FileAttributes UnsafeAttributes = FileAttributes.ReparsePoint | FileAttributes.Device |
        FileAttributes.Offline | (FileAttributes)0x440000; // Recall on open or read

    internal static bool IsOutput(string? folder, string path) =>
        LocalMediaCatalog.IsLocalPath(folder) && LocalMediaCatalog.IsLocalPath(path) &&
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder!)), StringComparison.OrdinalIgnoreCase) &&
        (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
         path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));

    private static byte[] Purpose(string output) =>
        SHA256.HashData(Encoding.UTF8.GetBytes("BackdropForCodex.Studio.1\n" + Path.GetFullPath(output).ToUpperInvariant()));

    internal static string ArchivePath(string output) =>
        Path.Combine(Path.GetDirectoryName(output)!, ".projects", Convert.ToHexString(Purpose(output)) + Extension);

    internal static void EnsureFolder(string directory)
    {
        try
        {
            LocalFileExport.ValidateDirectory(directory);
        }
        catch (IOException error) when (error is DirectoryNotFoundException or FileNotFoundException)
        {
            LocalFileExport.ValidateDirectory(Path.GetDirectoryName(directory)!);
            Directory.CreateDirectory(directory);
            LocalFileExport.ValidateDirectory(directory);
        }
    }

    internal static bool HasArchive(string output, bool requireUsableDirectory)
    {
        var archive = ArchivePath(output);
        try
        {
            LocalFileExport.ValidateDirectory(Path.GetDirectoryName(archive)!);
            _ = File.GetAttributes(archive);
            return true; // Even a damaged or unreadable project reserves its output name.
        }
        catch (IOException error) when (error is DirectoryNotFoundException or FileNotFoundException)
        {
            return false;
        }
        catch (InvalidDataException) when (!requireUsableDirectory)
        {
            // A same-named file or unsupported directory outside Studio cannot hold a local project.
            return false;
        }
    }

    internal static string Stage(string output)
    {
        // Images and videos are rendered out of the gallery's top-level scan.
        // They become visible only after the corresponding archive is durable.
        LocalFileExport.ValidateDirectory(Path.GetDirectoryName(output)!);
        var directory = Path.GetDirectoryName(ArchivePath(output))!;
        EnsureFolder(directory);
        return Path.Combine(directory, $"{Guid.NewGuid():N}{Path.GetExtension(output)}");
    }

    private static async Task<string> HashAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!LocalMediaCatalog.IsSingleMediaFile(path) || (File.GetAttributes(path) & UnsafeAttributes) != 0)
        {
            throw new InvalidDataException("A local studio file is unavailable.");
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length is <= 0 or > MediaFileInspector.MaximumVideoLength)
        {
            throw new InvalidDataException("Invalid studio media length.");
        }

        var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    internal static Task<string?> SourceHashAsync(PhotoArtwork? photo, VideoArtwork? video, CancellationToken token) =>
        Task.Run(async () => video is not null
            ? await HashAsync(video.SourcePath, token).ConfigureAwait(false)
            : photo?.ProjectHash(), token);

    internal Task PublishAsync(string staged, string output, PhotoArtwork? photo, VideoArtwork? video, CancellationToken token) =>
        Task.Run(async () =>
        {
            var sourceHash = await SourceHashAsync(photo, video, token).ConfigureAwait(false);
            var hash = await HashAsync(staged, token).ConfigureAwait(false);
            var archive = ArchivePath(output);
            WriteProtected(archive, Purpose(output), new Archive(1, hash, sourceHash, this), overwrite: false, token);
            try
            {
                File.Move(staged, output, overwrite: false);
            }
            catch
            {
                File.Delete(archive);
                throw;
            }
        }, token);

    private static void WriteProtected<T>(string path, byte[] purpose, T value, bool overwrite, CancellationToken token)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(value);
        var bytes = ProtectedData.Protect(data, purpose, DataProtectionScope.CurrentUser);
        if (bytes.Length > MaxArchiveBytes)
        {
            throw new InvalidDataException("The studio project exceeds the size limit.");
        }

        LocalFileExport.Write(path, Path.GetExtension(path), overwrite, stream => stream.Write(bytes), token);
    }

    private static T? ReadProtected<T>(string path, byte[] purpose) where T : class
    {
        try
        {
            LocalFileExport.ValidateDirectory(Path.GetDirectoryName(path)!);
            if ((File.GetAttributes(path) & (UnsafeAttributes | FileAttributes.Directory)) != 0)
            {
                throw new InvalidDataException("Invalid studio project path.");
            }
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > MaxArchiveBytes)
        {
            throw new InvalidDataException("Invalid studio project length.");
        }

        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var data = ProtectedData.Unprotect(bytes, purpose, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException("Empty studio project.");
    }

    internal static Task<StudioProject?> ReadAsync(string? folder, string output, CancellationToken token)
    {
        if (!IsOutput(folder, output))
        {
            return Task.FromResult<StudioProject?>(null);
        }

        return Task.Run(async () =>
        {
            if (!LocalMediaCatalog.IsSingleMediaFile(output))
            {
                return null;
            }

            var archive = ReadProtected<Archive>(ArchivePath(output), Purpose(output));
            if (archive is null)
            {
                return null; // Legacy output or ordinary media copied into Studio.
            }

            if (archive is not { Version: 1, Project: { } project } ||
                archive.RenderHash != await HashAsync(output, token).ConfigureAwait(false))
            {
                throw new InvalidDataException("The output does not match its studio project.");
            }

            project.Validate(archive.SourceHash, output);
            return project with { ExpectedSourceHash = archive.SourceHash };
        }, token);
    }

    internal string? ExpectedSourceHash { get; init; }

    internal Task<VerifiedSource> VerifySourceAsync(PhotoArtwork? photo, VideoArtwork? video, CancellationToken token) =>
        VerifiedSource.MatchAsync(this, photo, video, token);

    // Relinking accepts only a path from the decoder that produced the
    // matching fingerprint, never a raw filename returned by the picker.
    internal sealed class VerifiedSource
    {
        private VerifiedSource(string path, string hash) => (Path, Hash) = (path, hash);

        internal string Path { get; }
        internal string Hash { get; }

        internal static async Task<VerifiedSource> MatchAsync(StudioProject project,
            PhotoArtwork? photo, VideoArtwork? video, CancellationToken token)
        {
            if ((photo?.SourcePath ?? video?.SourcePath) is not { } path ||
                project.ExpectedSourceHash is not { } hash ||
                hash != await SourceHashAsync(photo, video, token).ConfigureAwait(false))
            {
                throw new InvalidDataException("The original studio source has changed.");
            }

            return new VerifiedSource(path, hash);
        }
    }

    // Keep the verified project available if its source has moved. Only the
    // normal photo/video readers can authorize and decode a replacement.
    internal StudioProject WithSource(string path)
    {
        if (SourcePath is null || !LocalMediaCatalog.IsLocalPath(path) ||
            LocalMediaCatalog.InferKind(path) != LocalMediaCatalog.InferKind(SourcePath))
        {
            throw new InvalidDataException("Choose the original media type.");
        }

        return this with { SourcePath = Path.GetFullPath(path) };
    }

    internal Task RelinkAsync(string? folder, string output, VerifiedSource source, CancellationToken token) =>
        Task.Run(async () =>
        {
            var updated = WithSource(source.Path);
            updated.Validate(ExpectedSourceHash, output);
            if (!IsOutput(folder, output) || source.Hash != ExpectedSourceHash)
            {
                throw new InvalidDataException("Mismatched studio source.");
            }

            var renderHash = await HashAsync(output, token).ConfigureAwait(false);
            if (ReadProtected<Archive>(ArchivePath(output), Purpose(output))
                    is not { Version: 1, Project: { } project } archive ||
                archive.SourceHash != ExpectedSourceHash || archive.RenderHash != renderHash || !Matches(project))
            {
                throw new InvalidDataException("The studio project changed during relinking.");
            }

            WriteProtected(ArchivePath(output), Purpose(output), archive with { Project = updated }, overwrite: true, token);
        }, token);

    internal bool Matches(StudioProject other) =>
        Recipe == other.Recipe && Size == other.Size && Motion == other.Motion && Photo == other.Photo &&
        string.Equals(SourcePath, other.SourcePath, StringComparison.OrdinalIgnoreCase) &&
        (Clip == other.Clip || Clip is { } clip && other.Clip is { } otherClip &&
            clip with { Keyframes = null } == otherClip with { Keyframes = null } &&
            (clip.Keyframes ?? []).AsSpan().SequenceEqual(otherClip.Keyframes ?? []));

    internal void Validate(string? sourceHash, string? output = null)
    {
        Recipe.Validate();
        (Motion with { Animated = true }).Validate();

        if (output is not null &&
            (Motion.Animated || Clip is not null) != (LocalMediaCatalog.InferKind(output) == MediaKind.Video))
        {
            throw new InvalidDataException("Inconsistent studio output type.");
        }

        if (SourcePath is null)
        {
            if (Photo is not null || Clip is not null || sourceHash is not null || !ArtworkSize.Sizes.Contains(Size))
            {
                throw new InvalidDataException("Invalid template project.");
            }

            return;
        }

        if (Photo is null || Motion.Animated || !LocalMediaCatalog.IsLocalPath(SourcePath) ||
            LocalMediaCatalog.InferKind(SourcePath) == MediaKind.None ||
            sourceHash is not { Length: 64 } || !sourceHash.All(char.IsAsciiHexDigit) ||
            output is not null && string.Equals(Path.GetFullPath(SourcePath), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Invalid studio source.");
        }

        Photo.Validate();
        var video = LocalMediaCatalog.InferKind(SourcePath) == MediaKind.Video;
        if (video && Clip is null || Clip is not null &&
            (Clip.Keyframes is { Length: > 32 } || video != (Clip.Effect == PhotoEffect.Still)))
        {
            throw new InvalidDataException("Invalid motion project.");
        }
    }
}

internal sealed partial class PhotoArtwork
{
    // A decoded photo is an independent snapshot. Hash that snapshot, not a
    // possible replacement of the original file while the studio was open.
    internal string ProjectHash() => Convert.ToHexString(SHA256.HashData(_original.Bytes));
}
