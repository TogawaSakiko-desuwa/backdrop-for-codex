using System.Text.Json;
using System.Text.Json.Nodes;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.Settings;

public sealed partial class SettingsRepositoryTests
{
    [Fact]
    public async Task FirstChangePreservesTheExactOldDocumentAndLaterSavesKeepIt()
    {
        var directoryPath = CreateTemporaryDirectory();
        try
        {
            var settingsPath = Path.Combine(directoryPath, "settings.json");
            var rollbackPath = Path.Combine(directoryPath, SettingsRepository.Version161BackupFileName);
            var version1Path = Path.Combine(directoryPath, SettingsRepository.Version1BackupFileName);
            var version2Path = Path.Combine(directoryPath, SettingsRepository.Version2BackupFileName);
            var settings = SettingsV3.CreateDefault();
            var originalBytes = new SettingsDocumentCodec(null).SerializeVersion3(settings)
                .Concat("\r\n"u8.ToArray()).ToArray();
            await File.WriteAllBytesAsync(settingsPath, originalBytes);
            await File.WriteAllTextAsync(version1Path, "V1 migration original");
            await File.WriteAllTextAsync(version2Path, "V2 migration original");

            using (var firstRun = new SettingsRepository(settingsPath))
            {
                Assert.IsType<SettingsLoadResult.Ready>(await firstRun.LoadAsync());
                Assert.False(File.Exists(rollbackPath));
                settings = await firstRun.SaveAsync(settings with { AcceptedCdpRisk = true });
            }

            using var nextRun = new SettingsRepository(settingsPath);
            var changed = await nextRun.SaveAsync(settings with
            {
                AutomaticReadability = true,
                Profiles = [settings.Profiles[0] with { Appearance = new WallpaperAppearance { DarkTint = 0x010203 } }],
            });
            await nextRun.SaveAsync(changed with { AcceptedCdpRisk = false });

            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(rollbackPath));
            Assert.True(File.GetAttributes(rollbackPath).HasFlag(FileAttributes.ReadOnly));
            Assert.Equal("V1 migration original", await File.ReadAllTextAsync(version1Path));
            Assert.Equal("V2 migration original", await File.ReadAllTextAsync(version2Path));
            Assert.Empty(Directory.GetFiles(directoryPath, "*.tmp"));
        }
        finally
        {
            DeleteTemporaryDirectory(directoryPath);
        }
    }

    [Theory]
    [InlineData("AutomaticReadability")]
    [InlineData("Appearance")]
    public async Task ExplicitNewPropertiesMeanTheSourceIsAlreadyIncompatible(string property)
    {
        var directoryPath = CreateTemporaryDirectory();
        try
        {
            var settingsPath = Path.Combine(directoryPath, "settings.json");
            var rollbackPath = Path.Combine(directoryPath, SettingsRepository.Version161BackupFileName);
            var settings = SettingsV3.CreateDefault();
            var json = JsonNode.Parse(new SettingsDocumentCodec(null).SerializeVersion3(settings))!;
            if (property == "AutomaticReadability")
            {
                json[property] = false;
            }
            else
            {
                json["profiles"]![0]![property] = null;
            }

            await File.WriteAllBytesAsync(settingsPath, JsonSerializer.SerializeToUtf8Bytes(json));
            using var repository = new SettingsRepository(settingsPath);
            Assert.IsType<SettingsLoadResult.Ready>(await repository.LoadAsync());

            await repository.SaveAsync(settings with { AutomaticReadability = true });

            Assert.False(File.Exists(rollbackPath));
        }
        finally
        {
            DeleteTemporaryDirectory(directoryPath);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveRefusesAnUnusableBackupDestinationAndCanBeRetried(bool occupiedByDirectory)
    {
        var directoryPath = CreateTemporaryDirectory();
        try
        {
            var settingsPath = Path.Combine(directoryPath, "settings.json");
            var rollbackPath = Path.Combine(directoryPath, SettingsRepository.Version161BackupFileName);
            using var repository = new SettingsRepository(settingsPath);
            var settings = await repository.SaveAsync(SettingsV3.CreateDefault());
            var originalBytes = await File.ReadAllBytesAsync(settingsPath);
            if (occupiedByDirectory)
            {
                Directory.CreateDirectory(rollbackPath);
            }
            else
            {
                // This is a valid old-shaped document from a different settings folder.
                await File.WriteAllBytesAsync(
                    rollbackPath, new SettingsDocumentCodec(null).SerializeVersion3(SettingsV3.CreateDefault()));
            }

            var updated = settings with { AutomaticReadability = true };
            var failure = await Assert.ThrowsAsync<SettingsRepositoryException>(() => repository.SaveAsync(updated));
            Assert.Equal(SettingsRepositoryFailureReason.RollbackBackupUnavailable, failure.Reason);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(settingsPath));
            Assert.Empty(Directory.GetFiles(directoryPath, "*.tmp"));
            Assert.Equal(occupiedByDirectory, Directory.Exists(rollbackPath));
            Assert.Equal(!occupiedByDirectory, File.Exists(rollbackPath));

            var movedAside = Path.Combine(directoryPath, "preserved-conflict");
            if (occupiedByDirectory)
            {
                Directory.Move(rollbackPath, movedAside);
            }
            else
            {
                File.Move(rollbackPath, movedAside);
            }

            await repository.SaveAsync(updated);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(rollbackPath));
        }
        finally
        {
            DeleteTemporaryDirectory(directoryPath);
        }
    }

    [Fact]
    public async Task SaveCannotPublishWhileTheExistingRollbackBackupIsLocked()
    {
        var directoryPath = CreateTemporaryDirectory();
        try
        {
            var settingsPath = Path.Combine(directoryPath, "settings.json");
            var rollbackPath = Path.Combine(directoryPath, SettingsRepository.Version161BackupFileName);
            using var repository = new SettingsRepository(settingsPath);
            var settings = await repository.SaveAsync(SettingsV3.CreateDefault());
            var originalBytes = await File.ReadAllBytesAsync(settingsPath);
            await File.WriteAllBytesAsync(rollbackPath, originalBytes);
            using (var backupLock = new FileStream(rollbackPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var failure = await Assert.ThrowsAsync<SettingsRepositoryException>(
                    () => repository.SaveAsync(settings with { AutomaticReadability = true }));
                Assert.Equal(SettingsRepositoryFailureReason.RollbackBackupUnavailable, failure.Reason);
                Assert.Equal(originalBytes, await File.ReadAllBytesAsync(settingsPath));
            }

            await repository.SaveAsync(settings with { AutomaticReadability = true });
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(rollbackPath));
        }
        finally
        {
            DeleteTemporaryDirectory(directoryPath);
        }
    }

    [Fact]
    public async Task CompetingWriteLockBlocksBothSaveAndReset()
    {
        var directoryPath = CreateTemporaryDirectory();
        try
        {
            var settingsPath = Path.Combine(directoryPath, "settings.json");
            var rollbackPath = Path.Combine(directoryPath, SettingsRepository.Version161BackupFileName);
            using var repository = new SettingsRepository(settingsPath);
            var settings = await repository.SaveAsync(SettingsV3.CreateDefault());
            var originalBytes = await File.ReadAllBytesAsync(settingsPath);
            var writeLockPath = Path.Combine(directoryPath, SettingsRepository.WriteLockFileName);
            using (var writeLock = new FileStream(writeLockPath, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                var save = await Assert.ThrowsAsync<SettingsRepositoryException>(
                    () => repository.SaveAsync(settings with { AutomaticReadability = true }));
                var reset = await Assert.ThrowsAsync<SettingsRepositoryException>(() => repository.ResetAsync());
                Assert.Equal(SettingsRepositoryFailureReason.WriteLocked, save.Reason);
                Assert.Equal(SettingsRepositoryFailureReason.WriteLocked, reset.Reason);
                Assert.Equal(originalBytes, await File.ReadAllBytesAsync(settingsPath));
                Assert.False(File.Exists(rollbackPath));
            }

            await repository.SaveAsync(settings with { AutomaticReadability = true });
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(rollbackPath));
        }
        finally
        {
            DeleteTemporaryDirectory(directoryPath);
        }
    }

    [Fact]
    public async Task ExplicitResetKeepsAnUnrelatedFileAtTheRollbackPath()
    {
        var directoryPath = CreateTemporaryDirectory();
        try
        {
            var settingsPath = Path.Combine(directoryPath, "settings.json");
            var rollbackPath = Path.Combine(directoryPath, SettingsRepository.Version161BackupFileName);
            using var repository = new SettingsRepository(settingsPath);
            await repository.SaveAsync(SettingsV3.CreateDefault());
            await File.WriteAllTextAsync(rollbackPath, "This is an unrelated file.");
            File.SetAttributes(rollbackPath, File.GetAttributes(rollbackPath) | FileAttributes.ReadOnly);

            await repository.ResetAsync();

            Assert.False(File.Exists(settingsPath));
            Assert.Equal("This is an unrelated file.", await File.ReadAllTextAsync(rollbackPath));
            Assert.True(File.GetAttributes(rollbackPath).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            DeleteTemporaryDirectory(directoryPath);
        }
    }
}
