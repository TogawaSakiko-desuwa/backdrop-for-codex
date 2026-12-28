using System.IO;
using BackdropForCodex.App.Services.Switching;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed class GalleryCollectionsTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Backdrop-collections-");
    private string DocumentFile => Path.Combine(_directory.FullName, "gallery.json");

    [Fact]
    public async Task StudioAlbumFollowsTopLevelExportsWithoutPersistingOrCreatingTheFolder()
    {
        var folder = Path.Combine(_directory.FullName, "Studio");
        var library = new GalleryCollections(DocumentFile, folder);
        Assert.True(await library.RefreshAsync(default));
        Assert.False(library.HasStudioArtwork);
        Assert.Empty(library.Snapshot.Missing);
        Assert.False(Directory.Exists(folder));
        var directory = Directory.CreateDirectory(folder);
        var png = Path.Combine(folder, "sun.PNG");
        var mp4 = Path.Combine(folder, "rain.mp4");
        File.WriteAllText(png, "art");
        File.WriteAllText(mp4, "video");
        File.WriteAllText(Path.Combine(folder, "draft.jpeg"), "photo");
        File.WriteAllText(Path.Combine(folder, "thumbnail.webp"), "other");
        File.WriteAllText(Path.Combine(folder, "other.webm"), "other");
        File.WriteAllText(Path.Combine(directory.CreateSubdirectory("nested").FullName, "other.png"), "nested");
        Assert.True(await library.RefreshAsync(default));
        Assert.True(library.HasStudioArtwork);
        var works = library.Snapshot.Scans[GalleryDocument.StudioId].Entries;
        Assert.Equal(2, works.Count);
        Assert.Contains(works, entry => entry.Path == png && entry.Kind == MediaKind.Image);
        Assert.Contains(works, entry => entry.Path == mp4 && entry.Kind == MediaKind.Video);
        Assert.Empty(library.Document.Albums);
        Assert.False(File.Exists(DocumentFile));
        Assert.Throws<InvalidDataException>(() => library.Save(new()
        {
            Albums = [new(GalleryDocument.StudioId, "Spoofed", null, [])],
        }));
        library.Save(library.Document.ToggleFavorites([png]).AddGroup("Sky", [png], out var group));
        Assert.DoesNotContain("rain.mp4", File.ReadAllText(DocumentFile), StringComparison.Ordinal);
        var reopened = new GalleryCollections(DocumentFile, folder);
        Assert.True(await reopened.RefreshAsync(default));
        Assert.Equal(2, reopened.Snapshot.Scans[GalleryDocument.StudioId].Entries.Count);
        Assert.Equal(png, Assert.Single(reopened.Snapshot.Scans[group].Entries).Path);
        File.Delete(mp4);
        Assert.True(await reopened.RefreshAsync(default));
        Assert.Equal(png, Assert.Single(reopened.Snapshot.Scans[GalleryDocument.StudioId].Entries).Path);
        Assert.Empty(reopened.Snapshot.Missing);
        reopened.Reset();
        Assert.True(File.Exists(png));
        Assert.True(await reopened.RefreshAsync(default));
        Assert.True(reopened.HasStudioArtwork);
    }

    [Fact]
    public async Task StudioFolderReplacedByAnImageDoesNotBecomeAnAlbum()
    {
        var file = Path.Combine(_directory.FullName, "Studio.png");
        File.WriteAllText(file, "not a directory");
        var library = new GalleryCollections(DocumentFile, file);
        Assert.True(await library.RefreshAsync(default));
        Assert.False(library.HasStudioArtwork);
        Assert.Empty(library.Snapshot.Missing);
    }

    [Fact]
    public async Task CuratedItemsReloadDeduplicateAndRelinkWithoutTouchingFiles()
    {
        var day = Path.Combine(_directory.FullName, "Day.png");
        var night = Path.Combine(_directory.FullName, "Night.mp4");
        var moved = Path.Combine(_directory.FullName, "New.png");
        File.WriteAllText(day, "day");
        File.WriteAllText(night, "night");
        var library = new GalleryCollections(DocumentFile);
        var saved = library.Document.ToggleFavorites([day, day.ToUpperInvariant()])
            .AddGroup(" Evening ", [day], out var group).ChangeMembers(group, [night, day], true);
        library.Save(saved);
        var reopened = new GalleryCollections(DocumentFile);
        Assert.Single(reopened.Document.Favorites);
        Assert.Equal("Evening", Assert.Single(reopened.Document.Albums).Name);
        Assert.True(await reopened.RefreshAsync(default));
        Assert.Equal(2, reopened.Snapshot.Scans[group].Entries.Count);
        Assert.False(await reopened.RefreshAsync(default));
        File.Move(day, moved);
        Assert.True(await reopened.RefreshAsync(default));
        Assert.Equal(day, Assert.Single(reopened.Snapshot.Missing).Path);
        Assert.Empty(reopened.Snapshot.Scans[GalleryDocument.FavoritesId].Entries);
        reopened.Save(reopened.Document.Replace(day, moved));
        Assert.True(await reopened.RefreshAsync(default));
        Assert.Empty(reopened.Snapshot.Missing);
        Assert.Equal(moved, Assert.Single(reopened.Document.Favorites));
        Assert.Contains(moved, reopened.Document.Albums[0].Files);
        reopened.Save(reopened.Document.ChangeMembers(group, [night], false).ToggleFavorites([moved]));
        Assert.Empty(reopened.Document.Favorites);
        Assert.Single(reopened.Document.Albums[0].Files);
        reopened.Reset();
        Assert.False(File.Exists(DocumentFile));
        Assert.Equal("day", File.ReadAllText(moved));
        Assert.Equal("night", File.ReadAllText(night));
    }

    [Fact]
    public async Task SyncedFolderFollowsOnlyTopLevelMediaAndForgetsRemovedFiles()
    {
        var folder = _directory.CreateSubdirectory("photos");
        var paths = new[] { Path.Combine(folder.FullName, "Image.png"), Path.Combine(folder.FullName, "Movie.webm") };
        File.WriteAllText(paths[0], "photo");
        File.WriteAllText(Path.Combine(folder.FullName, "readme.html"), "ignored");
        File.WriteAllText(Path.Combine(folder.CreateSubdirectory("nested").FullName, "other.jpg"), "child");
        var library = new GalleryCollections(DocumentFile);
        library.Save(library.Document.Watch(folder.FullName, out var id));
        Assert.True(await library.RefreshAsync(default));
        Assert.Equal(paths[0], Assert.Single(library.Snapshot.Scans[id].Entries).Path);
        File.WriteAllText(paths[1], "movie");
        Assert.True(await library.RefreshAsync(default));
        Assert.Equal(2, library.Snapshot.Scans[id].Entries.Count);
        Assert.DoesNotContain("Movie.webm", File.ReadAllText(DocumentFile), StringComparison.Ordinal);
        File.Delete(paths[0]);
        Assert.True(await library.RefreshAsync(default));
        Assert.Equal(paths[1], Assert.Single(library.Snapshot.Scans[id].Entries).Path);
        var renamed = Path.Combine(_directory.FullName, "renamed");
        folder.MoveTo(renamed);
        Assert.True(await library.RefreshAsync(default));
        var missing = Assert.Single(library.Snapshot.Missing);
        Assert.True(missing.Folder);
        library.Save(library.Document.Replace(missing.Path, renamed));
        Assert.True(await library.RefreshAsync(default));
        Assert.Single(library.Snapshot.Scans[id].Entries);
        library.Save(library.Document.Remove(id));
        Assert.True(await library.RefreshAsync(default));
        Assert.False(library.Snapshot.Scans.ContainsKey(id));
        Assert.True(Directory.Exists(renamed));
    }

    [Fact]
    public async Task AFileReplacedWithAFolderCannotGrantDiscoveryOfOtherPhotos()
    {
        var path = _directory.CreateSubdirectory("a.png");
        File.WriteAllText(Path.Combine(path.FullName, "other.jpg"), "other");
        var library = new GalleryCollections(DocumentFile);
        library.Save(library.Document.ToggleFavorites([path.FullName]));
        Assert.True(await library.RefreshAsync(default));
        Assert.Empty(library.Snapshot.Scans[GalleryDocument.FavoritesId].Entries);
        Assert.False(Assert.Single(library.Snapshot.Missing).Folder);
    }

    [Fact]
    public void InvalidAndForeignDocumentsAreProtectedUntilExplicitReset()
    {
        File.WriteAllText(DocumentFile, "broken");
        var library = new GalleryCollections(DocumentFile);
        Assert.True(library.Protected);
        Assert.Throws<InvalidDataException>(() => library.Save(new()));
        Assert.Equal("broken", File.ReadAllText(DocumentFile));
        library.Reset();
        Assert.Throws<InvalidDataException>(() => library.Save(new() { Favorites = [@"\\server\share\image.png"] }));
        Assert.Throws<InvalidDataException>(() => library.Save(new() { Favorites = [@"C:\a.html"] }));
        var group = library.Document.AddGroup("Day", [], out _);
        Assert.Throws<InvalidDataException>(() => library.Save(group.AddGroup("day", [], out _)));
        Assert.False(File.Exists(DocumentFile));
    }

    [Fact]
    public void InvalidDocumentDiscoveredDuringSaveOffersTheSameProtectedRecovery()
    {
        var library = new GalleryCollections(DocumentFile);
        var original = library.Document.AddGroup("Original", [], out _);
        library.Save(original);
        File.WriteAllText(DocumentFile, "invalid external edit");

        var update = original.AddGroup("New", [], out _);
        Assert.Throws<InvalidDataException>(() => library.Save(update));
        Assert.True(library.Protected);
        Assert.Same(original, library.Document);
        Assert.Equal("invalid external edit", File.ReadAllText(DocumentFile));
        library.Reset();
        Assert.False(library.Protected);
        Assert.False(File.Exists(DocumentFile));
    }

    [Fact]
    public void AlbumRotationMatchesOnlyAuthorizedLocalSourcesAndPreservesOrder()
    {
        string[] names = ["day", "evening", "night"];
        var media = names.Select(name => new MediaReference
        {
            MediaId = Guid.CreateVersion7(),
            SourceIdentifier = Path.Combine(_directory.FullName, name + ".png"),
            LastKnownKind = MediaKind.Image,
        }).ToArray();
        var profiles = media.Select(m => new WallpaperProfile
        {
            ProfileId = Guid.CreateVersion7(),
            MediaId = m.MediaId,
            Name = m.MediaId.ToString(),
        }).ToArray();
        var settings = new SettingsV3
        {
            Profiles = profiles,
            MediaCatalog = media,
            RegionBindings = new Dictionary<SemanticRegion, Guid> { [SemanticRegion.Global] = profiles[0].ProfileId },
        }.CreateSnapshot();
        var paths = new[] { media[0].SourceIdentifier, media[2].SourceIdentifier, @"C:\unapplied.png" };
        Assert.Equal([profiles[2].ProfileId, profiles[0].ProfileId],
            GalleryCollections.MatchProfiles(paths, settings, [profiles[2].ProfileId]));
        Assert.Empty(GalleryCollections.MatchProfiles([@"C:\unapplied.png"], settings, []));
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
