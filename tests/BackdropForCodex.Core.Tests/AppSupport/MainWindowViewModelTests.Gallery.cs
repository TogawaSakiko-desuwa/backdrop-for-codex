using System.IO;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowViewModelTests
{
    [Fact]
    public void LocalGalleryStartupBuildsALargeSavedCollectionOffTheWindowThreadAndPublishesOnce()
    {
        StaTest.Run(() =>
        {
            var files = Enumerable.Range(1, 64).Select(index => new MediaReference
            {
                MediaId = Guid.CreateVersion7(),
                SourceKind = MediaSourceKind.LocalFile,
                SourceIdentifier = $@"C:\Backdrop-test\Image {index}.png",
                LastKnownKind = MediaKind.Image,
            }).ToArray();
            var draft = LocalMediaProfileImport.Append(SettingsV3.CreateDefault(), files);
            var wallpaper = new FakeWallpaperApplicationService(draft);
            using var preferences = new FakeAppPreferencesStore();
            var ui = Environment.CurrentManagedThreadId;
            var foreground = 0;
            var background = 0;
            var preview = new ReferenceOnlyPreviewService
            {
                OnProbe = _ =>
                {
                    if (Environment.CurrentManagedThreadId == ui)
                    {
                        Interlocked.Increment(ref foreground);
                    }
                    else
                    {
                        Interlocked.Increment(ref background);
                    }
                },
            };
            using var editor = CreateViewModel(
                wallpaper, preferences, captureCurrentSynchronizationContext: true, previewMedia: preview);
            var changes = new List<int>();
            editor.ProfileCards.CollectionChanged += (_, _) => changes.Add(Environment.CurrentManagedThreadId);
            var ready = editor.InitializeAsync();
            StaTest.PumpUntil(() => ready.IsCompleted);
            ready.GetAwaiter().GetResult();
            Assert.Equal(65, editor.ProfileCards.Count);
            Assert.Equal("Image 1", editor.SelectedProfileCard?.Name);
            Assert.InRange(foreground, 0, 1);
            Assert.Equal(64, background);
            Assert.Equal([ui], changes);
            Assert.False(editor.IsDraftDirty);
        });
    }

    [Fact]
    public async Task LocalGalleryRejectsImpossibleBatchesBeforeOpeningAnyFile()
    {
        var files = Enumerable.Range(0, 16_384).Select(index =>
            new LocalMediaEntry($@"C:\Missing\Sample {index}.png", $"Sample {index}.png",
                MediaKind.Image, DateTime.UnixEpoch)).ToArray();
        var wallpaper = new FakeWallpaperApplicationService(SettingsV3.CreateDefault());
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await editor.InitializeAsync();
        await Assert.ThrowsAsync<SettingsRepositoryException>(() =>
            editor.UseGalleryAsync(files, createProfiles: true, default));
        Assert.False(editor.IsDraftDirty);
        Assert.Single(editor.ProfileCards);
    }

    [Fact]
    public async Task LocalGalleryRenamingAnImportedProfileDoesNotReopenTheEntireFolder()
    {
        using var files = new GalleryFiles();
        var items = Enumerable.Range(1, 32).Select(index => files.Image($"Lake {index}.png")).ToArray();
        var wallpaper = new FakeWallpaperApplicationService(SettingsV3.CreateDefault());
        using var preferences = new FakeAppPreferencesStore();
        var preview = new ReferenceOnlyPreviewService();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: preview);
        await editor.InitializeAsync();
        var changes = 0;
        editor.ProfileCards.CollectionChanged += (_, _) => Interlocked.Increment(ref changes);
        var initial = preview.ProbeCount;
        Assert.True(await editor.UseGalleryAsync(items, createProfiles: true, default));
        Assert.InRange(preview.ProbeCount - initial, 0, 1);
        Assert.Equal(1, changes);
        var first = editor.ProfileCards[1];
        var before = preview.ProbeCount;
        editor.RenameProfilePromptAsync = _ => Task.FromResult<string?>("Summer");
        await editor.RenameProfileCommand.ExecuteAsync(editor.ProfileCards[^1]);
        Assert.Same(first, editor.ProfileCards[1]);
        Assert.Equal("Summer", editor.ProfileCards[^1].Name);
        Assert.Equal(before, preview.ProbeCount);
        Assert.Equal(2, changes);

        var last = editor.ProfileCards[^1];
        editor.NotifyProfileMediaChanged(items[3].Path);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref changes) >= 3, TimeSpan.FromSeconds(5)));
        Assert.Same(first, editor.ProfileCards[1]);
        Assert.Same(last, editor.ProfileCards[^1]);
        Assert.Equal(before + 1, preview.ProbeCount);
    }

    [Fact]
    public async Task LocalGalleryCreatesTheSelectedProfilesAsOneReversibleDraftEdit()
    {
        using var files = new GalleryFiles();
        var morning = files.Image("Morning.png");
        var evening = files.Image("Evening.png");
        var initial = CreatePageSettings(globalHasMedia: true);
        var wallpaper = new FakeWallpaperApplicationService(initial);
        wallpaper.SeedActive(initial);
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await editor.InitializeAsync();
        var baseline = wallpaper.Workspace.Draft;
        var active = editor.ActiveSnapshot;
        var home = baseline.ResolveProfile(SemanticRegion.Home);

        Assert.True(await editor.UseGalleryAsync([morning, evening], createProfiles: true, default));
        var imported = wallpaper.Workspace.Draft;
        Assert.Equal(4, editor.ProfileCards.Count);
        Assert.Equal("Morning", editor.SelectedProfileCard?.Name);
        Assert.Equal(morning.Path, editor.Editor.SelectedMediaPath);
        Assert.Equal("Evening", editor.ProfileCards[3].Name);
        Assert.Equal(home.ProfileId, editor.Regions.Home?.ProfileId);
        Assert.True(editor.IsDraftDirty);
        Assert.True(editor.UndoCommand.CanExecute(null));
        editor.UndoCommand.Execute(null);
        Assert.False(editor.UndoCommand.CanExecute(null));
        Assert.Equal(2, editor.ProfileCards.Count);
        Assert.False(editor.IsDraftDirty);
        Assert.True(SettingsV3Comparer.DurableEquals(baseline, wallpaper.Workspace.Draft));
        editor.RedoCommand.Execute(null);
        Assert.True(SettingsV3Comparer.DurableEquals(imported, wallpaper.Workspace.Draft));
        Assert.True(SettingsV3Comparer.DurableEquals(active, editor.ActiveSnapshot));
        Assert.Equal(0, wallpaper.SaveCallCount);
        Assert.Equal(0, wallpaper.ApplyCallCount);
    }

    [Fact]
    public async Task LocalGalleryUsesOneFileInTheCurrentProfileWithoutCreatingAnotherProfile()
    {
        using var files = new GalleryFiles();
        var image = files.Image("静夜.png");
        var wallpaper = new FakeWallpaperApplicationService(SettingsV3.CreateDefault());
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences);
        await editor.InitializeAsync();
        var originalId = editor.SelectedProfileCard?.ProfileId;

        Assert.True(await editor.UseGalleryAsync([image], createProfiles: false, default));
        Assert.Equal(image.Path, editor.Editor.SelectedMediaPath);
        Assert.Equal(originalId, Assert.Single(editor.ProfileCards).ProfileId);
        Assert.False(editor.Editor.AcceptedCdpRisk);
        Assert.True(editor.IsDraftDirty);
        editor.UndoCommand.Execute(null);
        Assert.False(editor.IsDraftDirty);
        Assert.False(editor.Editor.HasSelectedMedia);
        Assert.Equal(0, wallpaper.SaveCallCount);
        Assert.Equal(0, wallpaper.ApplyCallCount);
    }

    [Fact]
    public async Task LocalGalleryRevalidatesAllSelectedFilesBeforePublishingAnything()
    {
        using var files = new GalleryFiles();
        var valid = files.Image("valid.png");
        var changed = files.Image("changed.png");
        var wallpaper = new FakeWallpaperApplicationService(SettingsV3.CreateDefault());
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences);
        await editor.InitializeAsync();
        var initial = wallpaper.Workspace.Draft;
        await File.WriteAllTextAsync(changed.Path, "corrupt");
        var failure = await Assert.ThrowsAsync<GalleryFileException>(() =>
            editor.UseGalleryAsync([valid, changed], createProfiles: true, default));
        Assert.Equal("changed.png", failure.FileName);

        File.Delete(changed.Path);
        await Assert.ThrowsAsync<GalleryFileException>(() =>
            editor.UseGalleryAsync([changed], createProfiles: false, default));
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            editor.UseGalleryAsync([valid], createProfiles: true, stop.Token));
        Assert.True(SettingsV3Comparer.DurableEquals(initial, wallpaper.Workspace.Draft));
        Assert.False(editor.UndoCommand.CanExecute(null));
        Assert.False(editor.IsDraftDirty);
        Assert.Single(editor.ProfileCards);
    }

    private sealed class GalleryFiles : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Backdrop-gallery-selection-");

        public LocalMediaEntry Image(string name)
        {
            var path = Path.Combine(_root.FullName, name);
            File.WriteAllBytes(path, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
            return Assert.Single(LocalMediaCatalog.Discover([path]).Entries);
        }

        public void Dispose() => _root.Delete(recursive: true);
    }
}
