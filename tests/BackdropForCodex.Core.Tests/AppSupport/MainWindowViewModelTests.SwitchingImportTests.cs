using System.IO;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowViewModelTests
{
    [Fact]
    public async Task SwitchingImportStagesMultipleBatchesUntilExplicitSaveWithoutStartingPlayback()
    {
        using var files = new GalleryFiles();
        var first = files.Image("Sunrise.png");
        var second = files.Image("Evening.png");
        var wallpaper = new FakeWallpaperApplicationService(SettingsV3.CreateDefault());
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await editor.InitializeAsync();
        var initial = wallpaper.Workspace.Draft;
        var one = await editor.StageSwitchingFilesAsync(initial, [first.Path, first.Path], default);
        var both = await editor.StageSwitchingFilesAsync(one, [second.Path], default);

        Assert.Equal(3, both.Profiles.Count);
        Assert.Equal(2, both.MediaCatalog.Count);
        Assert.Null(SelectedMedia(both));
        Assert.Equal(initial.RegionBindings[SemanticRegion.Global], one.RegionBindings[SemanticRegion.Global]);
        Assert.Equal(first.Path, both.MediaCatalog[0].SourceIdentifier);
        Assert.Equal(one.RegionBindings[SemanticRegion.Global], both.RegionBindings[SemanticRegion.Global]);
        Assert.True(SettingsV3Comparer.DurableEquals(initial, wallpaper.Workspace.Draft));
        Assert.True(SettingsV3Comparer.DurableEquals(initial, editor.SavedDesired));
        Assert.Single(editor.ProfileCards);
        Assert.False(editor.UndoCommand.CanExecute(null));
        Assert.Equal(0, wallpaper.SaveCallCount);

        Assert.True(await editor.SaveSwitchingDraftAsync(initial, both));
        Assert.True(SettingsV3Comparer.DurableEquals(both, editor.SavedDesired));
        Assert.False(editor.IsDraftDirty);
        Assert.Equal(1, wallpaper.SaveCallCount);
        Assert.Equal(0, wallpaper.ApplyCallCount);
    }

    [Fact]
    public async Task SwitchingImportKeepsPageAndGlobalChoicesAndRejectsStaleEditors()
    {
        using var files = new GalleryFiles();
        var file = files.Image("Night.png");
        var initial = CreatePageSettings(globalHasMedia: true).CreateSnapshot();
        var wallpaper = new FakeWallpaperApplicationService(initial);
        wallpaper.SeedActive(initial);
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await editor.InitializeAsync();
        var baseline = wallpaper.Workspace.Draft;
        var staged = await editor.StageSwitchingFilesAsync(baseline, [file.Path], default);
        Assert.Equal(baseline.ResolveProfile(SemanticRegion.Global), staged.ResolveProfile(SemanticRegion.Global));
        Assert.Equal(baseline.ResolveProfile(SemanticRegion.Home), staged.ResolveProfile(SemanticRegion.Home));

        editor.CreateProfileCommand.Execute(null);
        var changed = wallpaper.Workspace.Draft;
        Assert.False(await editor.SaveSwitchingDraftAsync(baseline, staged));
        Assert.True(SettingsV3Comparer.DurableEquals(changed, wallpaper.Workspace.Draft));
        Assert.True(SettingsV3Comparer.DurableEquals(initial, editor.SavedDesired));
        Assert.Equal(0, wallpaper.SaveCallCount);
        Assert.True(await editor.SaveSwitchingDraftAsync(changed, changed));
        Assert.True(SettingsV3Comparer.DurableEquals(changed, editor.SavedDesired));
        Assert.True(SettingsV3Comparer.DurableEquals(initial, editor.ActiveSnapshot));
        Assert.Equal(1, wallpaper.SaveCallCount);
    }

    [Fact]
    public async Task SwitchingImportRejectsInvalidFilesFoldersAndCanceledBatchesWithoutPublishingAnything()
    {
        using var files = new GalleryFiles();
        var valid = files.Image("Lake.png");
        var corrupt = files.Image("Bad.png");
        await File.WriteAllTextAsync(corrupt.Path, "corrupt");
        var wallpaper = new FakeWallpaperApplicationService(SettingsV3.CreateDefault());
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences);
        await editor.InitializeAsync();
        var baseline = wallpaper.Workspace.Draft;

        await Assert.ThrowsAsync<GalleryFileException>(() =>
            editor.StageSwitchingFilesAsync(baseline, [valid.Path, corrupt.Path], default));
        await Assert.ThrowsAsync<GalleryFileException>(() =>
            editor.StageSwitchingFilesAsync(baseline, [Path.GetDirectoryName(valid.Path)!], default));
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            editor.StageSwitchingFilesAsync(baseline, [valid.Path], stop.Token));
        Assert.True(SettingsV3Comparer.DurableEquals(baseline, wallpaper.Workspace.Draft));
        Assert.False(editor.IsDraftDirty);
        Assert.Equal(0, wallpaper.SaveCallCount);
    }

    [Fact]
    public async Task SwitchingImportReportsSaveFailureAndLeavesTheDraftAvailableForRetry()
    {
        using var files = new GalleryFiles();
        var wallpaper = new FakeWallpaperApplicationService(SettingsV3.CreateDefault())
        {
            SaveFailure = new IOException("blocked"),
        };
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await editor.InitializeAsync();
        var baseline = wallpaper.Workspace.Draft;
        var staged = await editor.StageSwitchingFilesAsync(baseline, [files.Image("Sky.png").Path], default);
        Assert.False(await editor.SaveSwitchingDraftAsync(baseline, staged));
        Assert.True(SettingsV3Comparer.DurableEquals(baseline, editor.SavedDesired));
        Assert.True(SettingsV3Comparer.DurableEquals(staged, wallpaper.Workspace.Draft));
        Assert.True(editor.IsDraftDirty);
        wallpaper.SaveFailure = null;
        Assert.True(await editor.SaveSwitchingDraftAsync(staged, staged));
        Assert.False(editor.IsDraftDirty);
    }
}
