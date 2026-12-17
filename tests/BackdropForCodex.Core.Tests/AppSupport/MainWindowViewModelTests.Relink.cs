using System.IO;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowViewModelTests
{
    [Fact]
    public async Task RelinkFolderReviewsOnlyTheMissingMatchesAndPublishesOneUndoStep()
    {
        using var files = new GalleryFiles();
        var lake = files.Image("Lake.png");
        var dawn = files.Image("Dawn.png");
        var other = files.Image("Other.png");
        var initial = MovedFiles(lake, dawn, other);
        var wallpaper = new FakeWallpaperApplicationService(initial);
        wallpaper.SeedActive(initial);
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences);
        await editor.InitializeAsync();
        var active = editor.ActiveSnapshot;
        var baseline = editor.ConfigurationState.Draft;
        var selection = editor.ProfileCards.Take(3).Select(card => card.ProfileId).ToHashSet();
        Assert.Equal(3, editor.ProfileCards.Count(card => card.IsMissing));
        File.Delete(dawn.Path);
        var reviews = 0;
        var repaired = await editor.RelinkProfilesAsync(selection, Path.GetDirectoryName(lake.Path)!, true,
            (matched, total) =>
            {
                Assert.Equal(1, matched);
                Assert.Equal(2, total);
                Assert.Equal(3, editor.ProfileCards.Count(card => card.IsMissing));
                reviews++;
                return Task.FromResult(true);
            }, default);

        Assert.Equal(1, reviews);
        Assert.Equal(1, repaired);
        Assert.Equal(lake.Path, editor.Editor.SelectedMediaPath);
        Assert.False(editor.ProfileCards[1].IsMissing);
        Assert.True(editor.ProfileCards[2].IsMissing);
        Assert.True(editor.ProfileCards[3].IsMissing);
        Assert.Equal(initial.RegionBindings, editor.ConfigurationState.Draft.RegionBindings);
        Assert.Equal(initial.Profiles, editor.ConfigurationState.Draft.Profiles);
        Assert.True(editor.IsDraftDirty);
        Assert.True(SettingsV3Comparer.DurableEquals(initial, editor.SavedDesired));
        Assert.True(SettingsV3Comparer.DurableEquals(active, editor.ActiveSnapshot));

        editor.UndoCommand.Execute(null);
        Assert.False(editor.UndoCommand.CanExecute(null));
        Assert.True(SettingsV3Comparer.DurableEquals(baseline, editor.ConfigurationState.Draft));
        Assert.Equal(3, editor.ProfileCards.Count(card => card.IsMissing));
        editor.RedoCommand.Execute(null);
        Assert.Equal(lake.Path, editor.Editor.SelectedMediaPath);
        Assert.Equal(0, wallpaper.SaveCallCount);
        Assert.Equal(0, wallpaper.ApplyCallCount);
    }

    [Fact]
    public async Task RelinkSingleFileCanChangeItsNameWithoutEditingOtherProfiles()
    {
        using var files = new GalleryFiles();
        var first = files.Image("Old.png");
        var renamed = files.Image("新名字.png");
        var initial = MovedFiles(first, renamed);
        var wallpaper = new FakeWallpaperApplicationService(initial);
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences);
        await editor.InitializeAsync();
        var id = editor.ProfileCards[1].ProfileId;
        var selected = new HashSet<Guid> { id };
        Assert.Equal(1, await editor.RelinkProfilesAsync(selected, renamed.Path, false, null, default));
        Assert.Equal("Old", editor.ProfileCards[1].Name);
        Assert.Equal(renamed.Path, editor.ProfileCards[1].PreviewPath);
        Assert.True(editor.ProfileCards[2].IsMissing);
        Assert.Equal(0, await editor.RelinkProfilesAsync(selected, first.Path, false, null, default));
        Assert.Equal(renamed.Path, editor.ProfileCards[1].PreviewPath);
    }

    [Fact]
    public async Task RelinkDoesNotPublishOnNoMatchInvalidFileOrCancellation()
    {
        using var files = new GalleryFiles();
        using var empty = new GalleryFiles();
        var one = files.Image("One.png");
        var two = files.Image("Two.png");
        var initial = MovedFiles(one, two);
        var wallpaper = new FakeWallpaperApplicationService(initial);
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences);
        await editor.InitializeAsync();
        var ids = editor.ProfileCards.Select(card => card.ProfileId).ToHashSet();
        var folder = Path.GetDirectoryName(one.Path)!;
        var unrelated = Path.GetDirectoryName(empty.Image("New.png").Path)!;
        Assert.Equal(0, await editor.RelinkProfilesAsync(ids, unrelated, true,
            (_, _) => throw new InvalidOperationException(), default));
        Assert.Null(await editor.RelinkProfilesAsync(ids, folder, true,
            (_, _) => Task.FromResult(false), default));
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            editor.RelinkProfilesAsync(ids, folder, true, (_, _) =>
            {
                stop.Cancel();
                return Task.FromResult(true);
            }, stop.Token));

        await File.WriteAllTextAsync(two.Path, "invalid");
        var error = await Assert.ThrowsAsync<GalleryFileException>(() =>
            editor.RelinkProfilesAsync(ids, folder, true, (_, _) => Task.FromResult(true), default));
        Assert.Equal("Two.png", error.FileName);
        Assert.Equal(2, editor.ProfileCards.Count(card => card.IsMissing));
        Assert.False(editor.IsDraftDirty);
        Assert.False(editor.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task RelinkDiscardsTheReviewIfAnotherEditWins()
    {
        using var files = new GalleryFiles();
        var one = files.Image("One.png");
        var wallpaper = new FakeWallpaperApplicationService(MovedFiles(one));
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences);
        await editor.InitializeAsync();
        var ids = editor.ProfileCards.Select(card => card.ProfileId).ToHashSet();
        var folder = Path.GetDirectoryName(one.Path)!;
        var result = await editor.RelinkProfilesAsync(ids, folder, true, async (_, _) =>
        {
            editor.RenameProfilePromptAsync = _ => Task.FromResult<string?>("Keep me");
            await editor.RenameProfileCommand.ExecuteAsync(editor.ProfileCards[1]);
            return true;
        }, default);

        Assert.Null(result);
        Assert.Equal("Keep me", editor.ProfileCards[1].Name);
        Assert.True(editor.ProfileCards[1].IsMissing);
        editor.UndoCommand.Execute(null);
        Assert.False(editor.IsDraftDirty);
    }

    internal static SettingsV3 MovedFiles(params LocalMediaEntry[] entries) =>
        LocalMediaProfileImport.Append(SettingsV3.CreateDefault(), entries.Select(entry => new MediaReference
        {
            MediaId = Guid.CreateVersion7(),
            SourceKind = MediaSourceKind.LocalFile,
            LastKnownKind = entry.Kind,
            SourceIdentifier = Path.Combine(Path.GetDirectoryName(entry.Path)!, "Previous", entry.Name),
        }).ToArray());
}
