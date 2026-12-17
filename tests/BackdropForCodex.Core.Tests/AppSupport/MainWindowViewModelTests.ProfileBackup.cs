using System.IO;
using System.Security.Cryptography;
using System.Text;
using BackdropForCodex.App.Services.Preferences;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowViewModelTests
{
    [Fact]
    public async Task ProfileBackupRestoresTheDraftInOneUndoableEditWithoutSavingOrLaunching()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-archive-");
        try
        {
            var original = CreateLibrarySettings();
            var wallpaper = new FakeWallpaperApplicationService(original);
            wallpaper.SeedActive(original);
            using var preferences = new FakeAppPreferencesStore();
            using var model = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
            await model.InitializeAsync();
            model.Editor.BlurPx = 21;
            var path = Path.Combine(folder.FullName, "profiles.backdrop");
            Assert.True(await model.SaveProfileBackupAsync(path, false));
            var backedUp = wallpaper.Workspace.Draft;
            model.Editor.BlurPx = 22;
            Assert.False(await model.RestoreProfileBackupAsync(path, _ => Task.FromResult(false)));
            Assert.Equal(22, model.Editor.BlurPx);
            Assert.False(await model.RestoreProfileBackupAsync(path, _ =>
            {
                model.Editor.BlurPx = 23;
                return Task.FromResult(true);
            }));
            Assert.Equal(23, model.Editor.BlurPx);
            var prior = wallpaper.Workspace.Draft;
            Assert.True(await model.RestoreProfileBackupAsync(path, count =>
                Task.FromResult(count == original.Profiles.Count)));
            Assert.Equal(backedUp.Profiles, wallpaper.Workspace.Draft.Profiles);
            Assert.Equal(21, model.Editor.BlurPx);
            Assert.Equal(original.RecentMediaIds, wallpaper.Workspace.Draft.RecentMediaIds);
            Assert.True(model.IsDraftDirty);
            model.UndoCommand.Execute(null);
            Assert.True(SettingsV3Comparer.DurableEquals(prior, wallpaper.Workspace.Draft));
            Assert.True(SettingsV3Comparer.DurableEquals(original, model.ActiveSnapshot));
            Assert.True(SettingsV3Comparer.DurableEquals(original, model.SavedDesired));
            Assert.Equal(0, wallpaper.SaveCallCount);
            Assert.Equal(0, wallpaper.ApplyCallCount);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ProfileBackupFailureDoesNotPromptOrMutateAnything()
    {
        var original = CreateLibrarySettings();
        var wallpaper = new FakeWallpaperApplicationService(original);
        using var preferences = new FakeAppPreferencesStore();
        using var model = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await model.InitializeAsync();
        var called = false;
        Assert.False(await model.RestoreProfileBackupAsync("settings.json", _ =>
        {
            called = true;
            return Task.FromResult(true);
        }));
        Assert.False(called);
        Assert.True(model.IsStatusOpen);
        Assert.False(model.UndoCommand.CanExecute(null));
        Assert.False(model.IsDraftDirty);
        Assert.True(SettingsV3Comparer.DurableEquals(original, wallpaper.Workspace.Draft));
    }

    [Fact]
    public async Task ProfileBackupIsProtectedAndDoesNotOverwriteOrPartiallyPublish()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-archive-");
        try
        {
            var draft = CreateLibrarySettings();
            var path = Path.Combine(folder.FullName, "looks.backdrop");
            await ProfileBackupFile.SaveAsync(path, draft, overwrite: false);
            var original = await File.ReadAllBytesAsync(path);
            Assert.DoesNotContain(@"C:\Backdrop-test", Encoding.UTF8.GetString(original), StringComparison.Ordinal);
            Assert.DoesNotContain("Sunrise", Encoding.UTF8.GetString(original), StringComparison.Ordinal);
            var restored = await ProfileBackupFile.ReadAsync(path, SettingsV3.CreateDefault());
            Assert.Equal(draft.Profiles, restored.Profiles);
            Assert.False(restored.AcceptedCdpRisk);
            Assert.False(restored.RegionSwitchingEnabled);

            var empty = SettingsV3.CreateDefault();
            await Assert.ThrowsAnyAsync<IOException>(() => ProfileBackupFile.SaveAsync(path, empty, overwrite: false));
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ProfileBackupFile.SaveAsync(path, empty, overwrite: true, cancel.Token));
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            Assert.Single(folder.GetFiles());

            original[^10] ^= 1;
            await File.WriteAllBytesAsync(path, original);
            await Assert.ThrowsAnyAsync<CryptographicException>(() => ProfileBackupFile.ReadAsync(path, empty));
            await ProfileBackupFile.SaveAsync(path, empty, overwrite: true);
            Assert.Equal(empty.Profiles, (await ProfileBackupFile.ReadAsync(path, draft)).Profiles);
            await File.WriteAllTextAsync(path, "{}");
            await Assert.ThrowsAsync<InvalidDataException>(() => ProfileBackupFile.ReadAsync(path, draft));
            using (var file = File.Create(path))
            {
                file.SetLength(2 * 1024 * 1024);
            }

            await Assert.ThrowsAsync<InvalidDataException>(() => ProfileBackupFile.ReadAsync(path, draft));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(@"relative.backdrop")]
    [InlineData(@"C:\Pictures\looks.json")]
    [InlineData(@"C:\Pictures\image.png:extra.backdrop")]
    [InlineData(@"\\server\share\backup.backdrop")]
    public void ProfileBackupRejectsUnexpectedDestinations(string path) =>
        Assert.Throws<InvalidDataException>(() => ProfileBackup.ValidateLocation(path, mustExist: false));
}
