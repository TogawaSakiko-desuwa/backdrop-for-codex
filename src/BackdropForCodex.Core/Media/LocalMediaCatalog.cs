namespace BackdropForCodex.Core.Media;

public sealed record LocalMediaEntry(
    string Path,
    string Name,
    MediaKind Kind,
    DateTime ModifiedUtc,
    long SizeBytes = 0);

public sealed record LocalMediaScan(
    IReadOnlyList<LocalMediaEntry> Entries,
    int UnavailableSources,
    bool Truncated);

/// <summary>
/// Enumerates only explicitly selected files and the top level of selected folders.
/// These records are hints for the picker. They never authorize a preview or playback.
/// </summary>
public static class LocalMediaCatalog
{
    private const int MaximumEntries = 16_384;
    private const FileAttributes ExcludedFiles =
        FileAttributes.Hidden | FileAttributes.System | FileAttributes.Offline |
        FileAttributes.ReparsePoint | FileAttributes.Device;
    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = ExcludedFiles,
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
    };

    public static MediaKind InferKind(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var extension = Path.GetExtension(path.AsSpan());
        if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".webp", StringComparison.OrdinalIgnoreCase))
        {
            return MediaKind.Image;
        }

        return extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".webm", StringComparison.OrdinalIgnoreCase)
            ? MediaKind.Video
            : MediaKind.None;
    }

    // DragOver must never probe the file system or resolve a network path.
    public static bool IsLocalPath(string? value) =>
        value is { Length: >= 3 and <= MediaReference.MaximumSourceIdentifierLength } &&
        char.IsAsciiLetter(value[0]) &&
        value[1] == ':' &&
        value[2] is '\\' or '/' &&
        !value.AsSpan(2).ContainsAny(':', '\0');

    // A dropped folder can itself be named "Album.jpg". Check only after a drop,
    // using the same local-volume and link restrictions as directory discovery.
    public static bool IsSingleMediaFile(string path)
    {
        if (!IsLocalPath(path) || InferKind(path) == MediaKind.None)
        {
            return false;
        }

        try
        {
            var attributes = ReadLocalAttributes(Path.GetFullPath(path));
            return (attributes & (FileAttributes.Directory | ExcludedFiles)) == 0;
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return false;
        }
    }

    private static FileAttributes ReadLocalAttributes(string path)
    {
        WindowsLocalFileIdentity.EnsureInputPathTargetsLocalVolume(path);
        return WindowsLocalFileIdentity.ReadAttributesWithoutLinks(path);
    }

    private static bool IsUnavailable(Exception exception) => exception is
        IOException or InvalidDataException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or System.Security.SecurityException;

    public static LocalMediaScan Discover(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken = default) =>
        Discover(paths, MaximumEntries, cancellationToken);

    internal static LocalMediaScan Discover(
        IReadOnlyList<string> paths,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        cancellationToken.ThrowIfCancellationRequested();
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<LocalMediaEntry>();
        var unavailable = 0;
        var truncated = false;
        foreach (var input in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsLocalPath(input))
            {
                unavailable++;
                continue;
            }

            try
            {
                var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
                if (!sources.Add(path))
                {
                    continue;
                }

                var attributes = ReadLocalAttributes(path);
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    if ((attributes & ExcludedFiles) == 0)
                    {
                        Include(new FileInfo(path));
                    }
                }
                else
                {
                    foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", Options))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Include(file);
                        if (truncated)
                        {
                            break;
                        }
                    }
                }
            }
            catch (Exception exception) when (IsUnavailable(exception))
            {
                unavailable++;
            }

            if (truncated)
            {
                break;
            }
        }

        return new LocalMediaScan(entries.AsReadOnly(), unavailable, truncated);

        void Include(FileInfo file)
        {
            var kind = InferKind(file.Name);
            if (kind == MediaKind.None || !known.Add(file.FullName))
            {
                return;
            }

            if (entries.Count >= limit)
            {
                truncated = true;
                return;
            }

            entries.Add(new LocalMediaEntry(
                file.FullName,
                WallpaperDisplayNameSanitizer.Sanitize(file.Name),
                kind,
                file.LastWriteTimeUtc,
                file.Length));
        }
    }
}
