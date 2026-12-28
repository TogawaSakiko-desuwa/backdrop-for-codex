using System.IO;
using BackdropForCodex.App.Services.Preferences;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowViewModelTests
{
    [Theory]
    [InlineData("1.5.5", false)]
    [InlineData("1.6.0+preview.local.12", false)]
    [InlineData("1.6.0-preview.1", false)]
    [InlineData("1.6.0-preview.local.20261216.2", true)]
    [InlineData("1.6.0-preview.local.20261216.2+git", true)]
    [InlineData("1.7.0-rc.1", true)]
    [InlineData("1.7.0-RC.2+git", true)]
    [InlineData("1.7.0+build-rc.1", false)]
    public void LocalPreviewsAndCandidatesUseSeparateSettingsAndUiPreferences(string version, bool preview)
    {
        var root = Path.Combine(Path.GetTempPath(), "Backdrop-PathTest");
        var paths = AppStoragePaths.Resolve(root, version);
        var stable = Path.Combine(root, "CodexWallpaper");
        var folder = preview ? Path.Combine(stable, "Preview") : stable;
        Assert.Equal(Path.Combine(folder, "settings.json"), paths.Settings);
        Assert.Equal(Path.Combine(folder, "ui-settings.json"), paths.Preferences);
        Assert.Equal(preview ? Path.Combine(stable, "settings.json") : null, paths.StableImport);
    }

    [Fact]
    public async Task StableImportIsReadOnlyAndDoesNotCarryHistoryOrConsentIntoThePreview()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-preview-import-");
        try
        {
            var source = (CreateLibrarySettings() with
            {
                AcceptedCdpRisk = true,
                RegionSwitchingEnabled = true,
            }).CreateSnapshot();
            var bytes = new SettingsDocumentCodec(null).SerializeVersion3(source);
            var path = Path.Combine(folder.FullName, "settings.json");
            await File.WriteAllBytesAsync(path, bytes);
            var original = SettingsV3.CreateDefault();
            var wallpaper = new FakeWallpaperApplicationService(original);
            using var preferences = new FakeAppPreferencesStore();
            using var model = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
            await model.InitializeAsync();

            Assert.False(await model.ImportStableProfilesAsync(path, _ => Task.FromResult(false)));
            Assert.False(model.IsDraftDirty);
            Assert.True(await model.ImportStableProfilesAsync(path, count => Task.FromResult(count == source.Profiles.Count)));
            var imported = wallpaper.Workspace.Draft;
            Assert.Equal(source.Profiles, imported.Profiles);
            Assert.Equal(source.RegionBindings, imported.RegionBindings);
            Assert.Empty(imported.RecentMediaIds);
            Assert.False(imported.AcceptedCdpRisk);
            Assert.False(imported.RegionSwitchingEnabled);
            Assert.True(model.IsDraftDirty);
            Assert.Equal(0, wallpaper.SaveCallCount);
            Assert.Equal(0, wallpaper.ApplyCallCount);
            model.UndoCommand.Execute(null);
            Assert.True(SettingsV3Comparer.DurableEquals(original, wallpaper.Workspace.Draft));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            Assert.Single(folder.GetFiles());
            await File.WriteAllTextAsync(path, "{\"schemaVersion\":4}");
            Assert.False(await model.ImportStableProfilesAsync(path, _ => throw new InvalidOperationException()));
            Assert.False(model.IsDraftDirty);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
