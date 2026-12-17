using System.IO;
using System.Text;
using System.Text.Json;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.Settings;

public sealed class ProfileBackupTests
{
    [Fact]
    public void RoundTripKeepsOnlyAssignedSourcesAndUsesTheDestinationPrivacyChoices()
    {
        var image = LocalFile(@"C:\Pictures\valley.png");
        var hidden = LocalFile(@"C:\Pictures\removed.png");
        var scene = new MediaReference
        {
            MediaId = Guid.CreateVersion7(),
            SourceKind = MediaSourceKind.WallpaperEngineWorkshopProject,
            SourceIdentifier = "123456789",
            LastKnownContentKind = WallpaperContentKind.Scene,
            LastKnownDisplayName = "Light",
        };
        var official = WallpaperProfile.CreateDefault("Official");
        var landscape = new WallpaperProfile { Name = "山岚", MediaId = image.MediaId, FocusX = .35 };
        var live = new WallpaperProfile { Name = "Live", MediaId = scene.MediaId };
        var source = new SettingsV3
        {
            AcceptedCdpRisk = true,
            RegionSwitchingEnabled = true,
            Profiles = [landscape, official, live],
            MediaCatalog = [image, hidden, scene],
            RecentMediaIds = [hidden.MediaId, scene.MediaId],
            RegionBindings = new Dictionary<SemanticRegion, Guid>
            {
                [SemanticRegion.Global] = landscape.ProfileId,
                [SemanticRegion.Home] = official.ProfileId,
            },
        }.CreateSnapshot();

        var bytes = ProfileBackup.Export(source);
        Assert.DoesNotContain("removed.png", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        var restored = ProfileBackup.Restore(SettingsV3.CreateDefault(), bytes);
        Assert.Equal(source.Profiles, restored.Profiles);
        Assert.Equal(source.RegionBindings, restored.RegionBindings);
        Assert.Equal([image.MediaId, scene.MediaId], restored.MediaCatalog.Select(item => item.MediaId));
        Assert.Empty(restored.RecentMediaIds);
        Assert.False(restored.AcceptedCdpRisk);
        Assert.False(restored.RegionSwitchingEnabled);
        Assert.Equal(WallpaperContentKind.Scene, restored.FindMedia(scene.MediaId)!.LastKnownContentKind);

        var local = SettingsV3.CreateDefault() with { AcceptedCdpRisk = true, RegionSwitchingEnabled = true };
        var other = ProfileBackup.Restore(local, ProfileBackup.Export(restored));
        Assert.True(other.AcceptedCdpRisk);
        Assert.True(other.RegionSwitchingEnabled);
    }

    [Fact]
    public void OldBackupCannotRedirectARecentAfterTheFileWasRelinked()
    {
        var first = LocalFile(@"C:\Old\image.png");
        var recent = first with { SourceIdentifier = @"D:\New\image.png" };
        var source = LocalMediaProfileImport.Append(SettingsV3.CreateDefault(), [first]);
        var before = (SettingsV3.CreateDefault() with
        {
            RecentMediaIds = [recent.MediaId],
            MediaCatalog = [recent],
        }).CreateSnapshot();
        var restored = ProfileBackup.Restore(before, ProfileBackup.Export(source));
        var referenced = restored.ResolveProfile(SemanticRegion.Global).MediaId!.Value;
        Assert.NotEqual(recent.MediaId, referenced);
        Assert.Equal(first.SourceIdentifier, restored.FindMedia(referenced)!.SourceIdentifier);
        Assert.Equal(recent.SourceIdentifier, restored.FindMedia(Assert.Single(restored.RecentMediaIds))!.SourceIdentifier);
        Assert.Equal(2, restored.MediaCatalog.Count);
        var again = ProfileBackup.Restore(restored, ProfileBackup.Export(source));
        Assert.True(SettingsV3Comparer.DurableEquals(restored, again));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"schemaVersion\":4}")]
    [InlineData("{\"schemaVersion\":3,\"profiles\":[]}")]
    [InlineData("{\"schemaVersion\":3,\"schemaVersion\":3}")]
    public void InvalidDocumentsCannotEnterTheDraft(string document) =>
        Assert.Throws<InvalidDataException>(() =>
            ProfileBackup.Restore(SettingsV3.CreateDefault(), Encoding.UTF8.GetBytes(document)));

    [Fact]
    public void RejectsUnexpectedConsentAndExcessBytes()
    {
        var document = ProfileBackup.Export(SettingsV3.CreateDefault());
        var altered = JsonSerializer.SerializeToUtf8Bytes(SettingsV3.CreateDefault() with { AcceptedCdpRisk = true });
        Assert.InRange(document.Length, 10, (int)SettingsRepository.MaximumDocumentBytes);
        Assert.Throws<InvalidDataException>(() => ProfileBackup.Restore(SettingsV3.CreateDefault(), altered));
        Assert.Throws<InvalidDataException>(() => ProfileBackup.Restore(
            SettingsV3.CreateDefault(), new byte[SettingsRepository.MaximumDocumentBytes + 1]));
    }

    private static MediaReference LocalFile(string path) => new()
    {
        SourceKind = MediaSourceKind.LocalFile,
        SourceIdentifier = path,
        LastKnownKind = MediaKind.Image,
        MediaId = Guid.CreateVersion7(),
    };
}
