using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.Settings;

public sealed class LocalMediaProfileImportTests
{
    [Fact]
    public void AppendingReusesExistingMediaWithoutChangingOtherProfilesOrPageAssignments()
    {
        var original = WallpaperProfile.CreateDefault("Lake") with
        {
            PanelOpacity = 0.65,
            BlurPx = 17,
            FocusX = 0.9,
            FocusY = 0.1,
            SoundEnabled = true,
        };
        var saved = Media(@"C:\Pictures\Lake.jpg");
        var baseline = new SettingsV3
        {
            Profiles = [original],
            MediaCatalog = [saved],
            RecentMediaIds = [saved.MediaId],
            RegionBindings = new Dictionary<SemanticRegion, Guid>
            {
                [SemanticRegion.Global] = original.ProfileId,
                [SemanticRegion.Home] = original.ProfileId,
                [SemanticRegion.Conversation] = original.ProfileId,
            },
            RegionSwitchingEnabled = true,
            AcceptedCdpRisk = true,
        }.CreateSnapshot();

        var result = LocalMediaProfileImport.Append(baseline,
            [Media(@"C:\Pictures\lake.jpg"), Media(@"D:\Video\Lake.mp4", MediaKind.Video), saved]);
        result.Validate();
        Assert.Equal(3, result.Profiles.Count);
        Assert.Equal(original, result.Profiles[0]);
        Assert.Equal(["Lake", "lake 2", "Lake 3"], result.Profiles.Select(item => item.Name));
        Assert.Equal(2, result.MediaCatalog.Count);
        Assert.Equal(saved.MediaId, result.Profiles[1].MediaId);
        Assert.Equal(MediaKind.Video, result.FindMedia(result.Profiles[2].MediaId!.Value)!.LastKnownKind);
        Assert.Equal(result.Profiles[1], result.ResolveProfile(SemanticRegion.Global));
        Assert.Equal(original, result.ResolveProfile(SemanticRegion.Home));
        Assert.Equal(original, result.ResolveProfile(SemanticRegion.Conversation));
        Assert.Equal([saved.MediaId], result.RecentMediaIds);
        Assert.True(result.RegionSwitchingEnabled);
        Assert.True(result.AcceptedCdpRisk);
        Assert.All(result.Profiles.Skip(1), profile =>
        {
            Assert.Equal(0.65, profile.PanelOpacity);
            Assert.Equal(17, profile.BlurPx);
            Assert.Equal(0.5, profile.FocusX);
            Assert.Equal(0.5, profile.FocusY);
            Assert.False(profile.SoundEnabled);
        });
        Assert.Single(baseline.Profiles);
        Assert.Single(baseline.MediaCatalog);
        Assert.Equal(original, baseline.ResolveProfile(SemanticRegion.Global));
    }

    [Fact]
    public void NamesAreUniqueSanitizedAndFitWithoutSplittingEmoji()
    {
        var prefix = new string('湖', 127) + "🌊暮";
        var draft = LocalMediaProfileImport.Append(SettingsV3.CreateDefault(),
            [
                Media($@"C:\{prefix}.png"),
                Media($@"D:\{prefix}.png"),
                Media("C:\\空\u202e  白.png"),
                Media(@"E:\.jpg"),
            ]);
        Assert.Equal(5, draft.Profiles.Count);
        Assert.Equal(5, draft.Profiles.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(new string('湖', 127), draft.Profiles[1].Name);
        Assert.EndsWith(" 2", draft.Profiles[2].Name, StringComparison.Ordinal);
        Assert.Equal("空 白", draft.Profiles[3].Name);
        Assert.All(draft.Profiles, item =>
        {
            Assert.InRange(item.Name.Length, 1, WallpaperProfile.MaximumNameLength);
            Assert.DoesNotContain('\uFFFD', item.Name.EnumerateRunes()
                .Select(rune => rune.ToString()[0]));
        });
    }

    [Fact]
    public void SameNamesUseTheFirstAvailableNumberAcrossDifferentDrivesAndLongPrefixes()
    {
        var prefix = new string('S', WallpaperProfile.MaximumNameLength);
        var files = new[]
        {
            Media(@"C:\Lake.png"),
            Media(@"C:\Lake 3.png"),
            Media(@"D:\Lake.png"),
            Media(@"E:\LAKE.png"),
        }.Concat(Enumerable.Range(0, 480).Select(index =>
            Media($@"C:\{index}\{prefix}-{index}.jpg"))).ToArray();
        var result = LocalMediaProfileImport.Append(SettingsV3.CreateDefault(), files);
        Assert.Equal(["Lake", "Lake 3", "Lake 2", "LAKE 4"],
            result.Profiles.Skip(1).Take(4).Select(profile => profile.Name));
        Assert.Equal(prefix, result.Profiles[5].Name);
        Assert.Equal(prefix[..^4] + " 480", result.Profiles[^1].Name);
        Assert.Equal(result.Profiles.Count,
            result.Profiles.Select(profile => profile.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void AnInvalidMemberRejectsTheWholeImport()
    {
        var previous = SettingsV3.CreateDefault();
        var local = Media(@"C:\art\wave.png");
        var project = local with
        {
            SourceKind = MediaSourceKind.WallpaperEngineWorkshopProject,
            SourceIdentifier = "112233",
        };
        Assert.Throws<ArgumentException>(() => LocalMediaProfileImport.Append(previous, [local, project]));
        Assert.Throws<ArgumentException>(() => LocalMediaProfileImport.Append(previous, []));
        Assert.Single(previous.Profiles);
        Assert.Empty(previous.MediaCatalog);
    }

    [Fact]
    public void EarlySizeCheckUsesALowerBoundOnTheSmallestSerializedPair()
    {
        var baseline = SettingsV3.CreateDefault();
        var media = Media(@"C:\x.jpg");
        var profile = new WallpaperProfile
        {
            Name = "x",
            MediaId = media.MediaId,
            FocusX = 0,
            FocusY = 0,
            PanelOpacity = 0.6,
            BlurPx = 0,
            DarkOverlay = 0,
            LightOverlay = 0,
            SoundEnabled = true,
            Volume = 0,
            PerformancePolicy = Enum.GetValues<PerformancePolicy>()
                .MinBy(value => value.ToString().Length),
        };
        var codec = new SettingsDocumentCodec(null);
        var withPair = baseline with { Profiles = [.. baseline.Profiles, profile], MediaCatalog = [media] };
        var size = codec.SerializeVersion3(withPair).Length - codec.SerializeVersion3(baseline).Length;
        Assert.True(size >= LocalMediaProfileImport.MinimumPairBytes);
        var limit = (int)(SettingsRepository.MaximumDocumentBytes / LocalMediaProfileImport.MinimumPairBytes);
        LocalMediaProfileImport.EnsureSelectionCanFit(limit);
        Assert.Throws<SettingsRepositoryException>(() => LocalMediaProfileImport.EnsureSelectionCanFit(limit + 1));
    }

    [Fact]
    public void ImportChecksTheExactSaveBudgetBeforePublishingTheDraft()
    {
        var initial = SettingsV3.CreateDefault();
        var inputs = Enumerable.Range(1, 1_500)
            .Select(index => Media($@"C:\{new string('暮', 120)}-{index}.jpg")).ToArray();
        Assert.Throws<SettingsRepositoryException>(() => LocalMediaProfileImport.Append(initial, inputs));
        Assert.Single(initial.Profiles);
        Assert.Empty(initial.MediaCatalog);
    }

    private static MediaReference Media(string path, MediaKind kind = MediaKind.Image) =>
        new()
        {
            MediaId = Guid.CreateVersion7(),
            SourceIdentifier = path,
            SourceKind = MediaSourceKind.LocalFile,
            LastKnownKind = kind,
        };
}
