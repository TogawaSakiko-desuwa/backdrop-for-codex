using System.IO;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.Services.Switching;

// Folder membership is discovered afresh. Never serialize a directory listing or a launch grant.
internal sealed record GalleryAlbum(Guid Id, string Name, string? Folder, string[] Files);

internal sealed record GalleryDocument
{
    internal static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    internal static readonly Guid FavoritesId = Guid.Empty;
    // Stable across sessions so switching rules can refer to Studio without saving an album.
    internal static readonly Guid StudioId = new("0196b1ad-9236-7307-a06d-8333e98de920");
    public string[] Favorites { get; init; } = [];
    public GalleryAlbum[] Albums { get; init; } = [];

    internal void Validate()
    {
        if (Albums is null || Albums.Length > 128 ||
            Albums.Any(a => a is null || a.Id.Version != 7 || a.Id == StudioId || string.IsNullOrWhiteSpace(a.Name) ||
                a.Name.Length > 255 || a.Name.Any(char.IsControl) || a.Files is null ||
                (a.Folder is not null && (!ValidPath(a.Folder) || a.Files.Length != 0))) ||
            Albums.DistinctBy(a => a.Id).Count() != Albums.Length ||
            Albums.Where(a => a.Folder is not null).DistinctBy(a => a.Folder, Paths).Count() !=
                Albums.Count(a => a.Folder is not null) ||
            Albums.Where(a => a.Folder is null).DistinctBy(a => a.Name.Trim(), Paths).Count() !=
                Albums.Count(a => a.Folder is null))
        {
            throw new InvalidDataException("Invalid gallery collections.");
        }

        foreach (var files in Albums.Select(a => a.Files).Prepend(Favorites))
        {
            if (files is null || files.Length > 16384 || files.Any(p =>
                    !ValidPath(p) || LocalMediaCatalog.InferKind(p) == MediaKind.None) ||
                files.Distinct(Paths).Count() != files.Length)
            {
                throw new InvalidDataException("Invalid gallery paths.");
            }
        }
    }

    internal static bool ValidPath(string? path)
    {
        if (!LocalMediaCatalog.IsLocalPath(path))
        {
            return false;
        }

        try
        {
            return Paths.Equals(path, Path.GetFullPath(path!));
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public GalleryDocument ToggleFavorites(IEnumerable<string> paths)
    {
        var selected = paths.ToArray();
        var current = Favorites.ToHashSet(Paths);
        return this with
        {
            Favorites = (selected.All(current.Contains)
                ? Favorites.Except(selected, Paths)
                : Favorites.Union(selected, Paths)).ToArray(),
        };
    }

    public GalleryDocument AddGroup(string name, IEnumerable<string> paths, out Guid id)
    {
        id = Guid.CreateVersion7();
        return this with { Albums = [.. Albums, new(id, name.Trim(), null, paths.Distinct(Paths).ToArray())] };
    }

    public GalleryDocument Watch(string folder, out Guid id)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        id = Guid.CreateVersion7();
        var name = Path.GetFileName(folder);
        return this with { Albums = [.. Albums, new(id, string.IsNullOrEmpty(name) ? folder : name, folder, [])] };
    }

    public GalleryDocument ChangeMembers(Guid id, IEnumerable<string> paths, bool add) => this with
    {
        Albums = Albums.Select(a => a.Id != id || a.Folder is not null ? a : a with
        {
            Files = (add ? a.Files.Union(paths, Paths) : a.Files.Except(paths, Paths)).ToArray(),
        }).ToArray(),
    };

    public GalleryDocument Remove(Guid id) => this with { Albums = Albums.Where(a => a.Id != id).ToArray() };

    public GalleryDocument Replace(string original, string? replacement)
    {
        string[] Update(string[] files) => files.Select(s => Paths.Equals(original, s) ? replacement : s)
            .OfType<string>().Distinct(Paths).ToArray();

        return this with
        {
            Favorites = Update(Favorites),
            Albums = Albums.Where(a => replacement is not null || !Paths.Equals(a.Folder, original))
                .Select(a => Paths.Equals(a.Folder, original) ? a with { Folder = replacement }
                    : a with { Files = Update(a.Files) }).ToArray(),
        };
    }
}

internal sealed record MissingGalleryItem(string Path, bool Folder)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

internal sealed record GallerySnapshot(
    IReadOnlyDictionary<Guid, LocalMediaScan> Scans, MissingGalleryItem[] Missing)
{
    public static GallerySnapshot Empty { get; } = new(new Dictionary<Guid, LocalMediaScan>(), []);

    internal static bool IsStudioOutput(string path, string? studioFolder) =>
        studioFolder is not null &&
        (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
         path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) &&
        GalleryDocument.Paths.Equals(Path.GetDirectoryName(path), studioFolder);

    internal static GallerySnapshot Read(GalleryDocument document, string? studioFolder, CancellationToken cancellation)
    {
        var missing = new Dictionary<string, MissingGalleryItem>(GalleryDocument.Paths);
        var scans = new Dictionary<Guid, LocalMediaScan>();
        var cached = new Dictionary<string, LocalMediaEntry?>(GalleryDocument.Paths);
        LocalMediaScan Fetch(string[] files)
        {
            var entries = new List<LocalMediaEntry>(files.Length);
            foreach (var path in files)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!cached.TryGetValue(path, out var entry))
                {
                    // A saved file that turns into a folder is not consent to add its contents.
                    entry = LocalMediaCatalog.IsSingleMediaFile(path)
                        ? LocalMediaCatalog.Discover([path], cancellation).Entries.FirstOrDefault(
                            e => GalleryDocument.Paths.Equals(path, e.Path)) : null;
                    cached.Add(path, entry);
                }

                if (entry is not null)
                {
                    entries.Add(entry);
                }
                else
                {
                    missing.TryAdd(path, new(path, false));
                }
            }

            return new(entries, 0, false);
        }

        scans.Add(GalleryDocument.FavoritesId, Fetch(document.Favorites));
        if (studioFolder is not null)
        {
            var outputs = LocalMediaCatalog.Discover([studioFolder], cancellation);
            var entries = outputs.Entries.Where(entry => IsStudioOutput(entry.Path, studioFolder)).ToArray();
            // Studio creates the directory only when a work is saved. Its absence is normal.
            scans.Add(GalleryDocument.StudioId, new(entries, 0, outputs.Truncated));
        }

        foreach (var album in document.Albums)
        {
            if (album.Folder is not { } folder)
            {
                scans.Add(album.Id, Fetch(album.Files));
                continue;
            }

            var scan = LocalMediaCatalog.Discover([folder], cancellation);
            if (scan.UnavailableSources > 0 || scan.Entries.Any(e => GalleryDocument.Paths.Equals(e.Path, folder)))
            {
                missing.TryAdd(folder, new(folder, true));
                scan = new([], 1, false);
            }
            scans.Add(album.Id, scan);
        }

        return new(scans, [.. missing.Values]);
    }

    internal bool Matches(GallerySnapshot other) =>
        Scans.Count == other.Scans.Count && Missing.SequenceEqual(other.Missing) &&
        Scans.All(pair => other.Scans.TryGetValue(pair.Key, out var scan) &&
            scan.UnavailableSources == pair.Value.UnavailableSources && scan.Truncated == pair.Value.Truncated &&
            scan.Entries.SequenceEqual(pair.Value.Entries));
}

internal sealed class GalleryCollections
{
    private readonly LocalDocumentStore<GalleryDocument> _store;
    private bool _loadFailed;

    internal GalleryCollections(string path, string? studioFolder = null)
    {
        StudioFolder = GalleryDocument.ValidPath(studioFolder) ? Path.TrimEndingDirectorySeparator(studioFolder!) : null;
        _store = new(path, 4 * 1024 * 1024, document => document.Validate());
        try
        {
            Document = _store.Load();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _loadFailed = true;
        }
    }

    internal bool Protected => _loadFailed || _store.IsProtected;
    internal string? StudioFolder { get; }
    internal bool HasStudioArtwork => Snapshot.Scans.GetValueOrDefault(GalleryDocument.StudioId)?.Entries.Count > 0;
    internal GalleryDocument Document { get; private set; } = new();
    internal GallerySnapshot Snapshot { get; private set; } = GallerySnapshot.Empty;
    internal bool HasCollections => Document.Favorites.Length != 0 || Document.Albums.Length != 0;

    internal void Save(GalleryDocument document)
    {
        if (Protected)
        {
            throw new InvalidDataException("Reset unreadable gallery settings first.");
        }

        _store.Save(document);
        Document = document;
    }

    internal void Reset()
    {
        _store.Reset();
        _loadFailed = false;
        Document = new();
        Snapshot = GallerySnapshot.Empty;
    }

    internal async Task<bool> RefreshAsync(CancellationToken cancellation)
    {
        var document = Document;
        var prior = Snapshot;
        var next = await Task.Run(() => GallerySnapshot.Read(document, StudioFolder, cancellation), cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (!ReferenceEquals(document, Document) || !ReferenceEquals(prior, Snapshot) || next.Matches(prior))
        {
            return false;
        }

        Snapshot = next;
        return true;
    }

    // Resolve the current membership against the applied files, never against untrusted paths.
    // A new file becomes playable only after the ordinary staged import and explicit Apply.
    internal static Guid[] MatchProfiles(IEnumerable<string> paths, SettingsV3 settings, Guid[] order)
    {
        var orderedPaths = paths.ToArray();
        var available = orderedPaths.ToHashSet(GalleryDocument.Paths);
        var media = settings.MediaCatalog.Where(m => m.SourceKind == MediaSourceKind.LocalFile)
            .ToDictionary(m => m.MediaId, m => m.SourceIdentifier);
        var firstProfile = new Dictionary<string, Guid>(GalleryDocument.Paths);
        var sources = new Dictionary<Guid, string>();
        foreach (var profile in settings.Profiles)
        {
            if (profile.MediaId is { } id && media.TryGetValue(id, out var path) &&
                available.Contains(path) && RegionWallpaperPlan.CanBind(settings, profile))
            {
                firstProfile.TryAdd(path, profile.ProfileId);
                sources.Add(profile.ProfileId, path);
            }
        }

        var matching = new List<Guid>();
        foreach (var id in order)
        {
            if (sources.TryGetValue(id, out var path) && available.Remove(path))
            {
                matching.Add(id);
            }
        }

        foreach (var path in orderedPaths)
        {
            if (available.Remove(path) && firstProfile.TryGetValue(path, out var id))
            {
                matching.Add(id);
            }
        }

        return [.. matching];
    }
}
