using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.Settings;

public sealed class RegionWallpaperPlanTests
{
    [Fact]
    public void ExistingBindingsNeverOptInAndOnlyReviewedPagesMayOverrideGlobal()
    {
        var snapshot = CreateSettings();
        Assert.False(RegionWallpaperPlan.IsActive(snapshot));
        Assert.Equal(SemanticRegion.Global, RegionWallpaperPlan.Resolve(snapshot, SemanticRegion.Home).Applied);
        var enabled = snapshot with { RegionSwitchingEnabled = true };
        Assert.True(RegionWallpaperPlan.IsActive(enabled));
        Assert.False(SettingsV3Comparer.RuntimeEquivalent(enabled, snapshot));
        var home = RegionWallpaperPlan.Resolve(enabled, SemanticRegion.Home);
        Assert.Equal(SemanticRegion.Home, home.Observed);
        Assert.Equal(SemanticRegion.Home, home.Applied);
        Assert.Null(home.Media);
        foreach (var region in new[] { SemanticRegion.Conversation, SemanticRegion.CodeAndDiff,
                     SemanticRegion.SettingsAndOther, (SemanticRegion)999 })
        {
            var binding = RegionWallpaperPlan.Resolve(enabled, region);
            Assert.Equal(SemanticRegion.Global, binding.Applied);
            Assert.Equal(snapshot.Profiles[0], binding.Profile);
            Assert.Equal(snapshot.MediaCatalog[0], binding.Media);
        }
    }

    [Fact]
    public void EmptyGlobalStillRequiresEnhancedLaunchWhenARegionUsesMedia()
    {
        var snapshot = CreateSettings();
        var enabled = snapshot with
        {
            RegionSwitchingEnabled = true,
            RegionBindings = new Dictionary<SemanticRegion, Guid>
            {
                [SemanticRegion.Global] = snapshot.Profiles[1].ProfileId,
                [SemanticRegion.Conversation] = snapshot.Profiles[0].ProfileId,
            },
        };
        var request = RuntimeActivationRequest.Create(1, enabled);
        Assert.Null(request.Media);
        Assert.False(request.IsOfficial);
        Assert.True(request.UsesRegionSwitching);

        var empty = enabled with { Profiles = [snapshot.Profiles[0] with { MediaId = null }, snapshot.Profiles[1]] };
        Assert.True(RuntimeActivationRequest.Create(2, empty).IsOfficial);
        Assert.False(RegionWallpaperPlan.IsActive(empty));
        Assert.True(RuntimeActivationRequest.Create(3, enabled with { RegionSwitchingEnabled = false }).IsOfficial);
    }

    [Fact]
    public void RuntimeEqualityIncludesOnlyParticipatingRegionSurfaces()
    {
        var snapshot = CreateSettings() with { RegionSwitchingEnabled = true };
        var home = snapshot.Profiles[1] with { MediaId = snapshot.MediaCatalog[0].MediaId, BlurPx = 1 };
        var updated = snapshot with { Profiles = [snapshot.Profiles[0], home] };
        Assert.False(SettingsV3Comparer.RuntimeEquivalent(snapshot, updated));
        Assert.True(SettingsV3Comparer.RuntimeEquivalent(updated,
            updated with { Profiles = [snapshot.Profiles[0], home with { Name = "Renamed" }] }));
        Assert.False(SettingsV3Comparer.RuntimeEquivalent(updated,
            updated with { Profiles = [snapshot.Profiles[0], home with { BlurPx = 2 }] }));
        Assert.True(SettingsV3Comparer.RuntimeEquivalent(snapshot,
            snapshot with { Profiles = [snapshot.Profiles[0], snapshot.Profiles[1] with { BlurPx = 2 }] }));
    }

    [Theory]
    [InlineData(WallpaperContentKind.Scene)]
    [InlineData(WallpaperContentKind.Web)]
    public void AutomaticChangesNeverStartDynamicProjects(WallpaperContentKind kind)
    {
        var snapshot = CreateSettings();
        var dynamicMedia = new MediaReference
        {
            MediaId = Guid.CreateVersion7(),
            SourceKind = MediaSourceKind.WallpaperEngineWorkshopProject,
            SourceIdentifier = "123456789",
            LastKnownContentKind = kind,
        };
        var enabled = snapshot with
        {
            RegionSwitchingEnabled = true,
            MediaCatalog = [snapshot.MediaCatalog[0], dynamicMedia],
            Profiles = [snapshot.Profiles[0], snapshot.Profiles[1] with { MediaId = dynamicMedia.MediaId }],
        };
        Assert.False(RegionWallpaperPlan.IsActive(enabled));
        Assert.Equal(SemanticRegion.Global, RegionWallpaperPlan.Resolve(enabled, SemanticRegion.Home).Applied);

        var dynamicGlobal = enabled with
        {
            RegionBindings = new Dictionary<SemanticRegion, Guid>
            {
                [SemanticRegion.Global] = enabled.Profiles[1].ProfileId,
                [SemanticRegion.Home] = enabled.Profiles[0].ProfileId,
            },
        };
        Assert.False(RegionWallpaperPlan.IsActive(dynamicGlobal));
    }

    private static SettingsV3 CreateSettings()
    {
        var media = new MediaReference
        {
            MediaId = Guid.CreateVersion7(),
            SourceKind = MediaSourceKind.LocalFile,
            SourceIdentifier = Path.GetFullPath("background.png"),
            LastKnownKind = MediaKind.Image,
        };
        var global = WallpaperProfile.CreateDefault() with { MediaId = media.MediaId };
        var home = WallpaperProfile.CreateDefault("Official");
        return new SettingsV3
        {
            Profiles = [global, home],
            MediaCatalog = [media],
            RegionBindings = new Dictionary<SemanticRegion, Guid>
            {
                [SemanticRegion.Global] = global.ProfileId,
                [SemanticRegion.Home] = home.ProfileId,
                [SemanticRegion.CodeAndDiff] = home.ProfileId,
                [SemanticRegion.SettingsAndOther] = home.ProfileId,
            },
        }.CreateSnapshot();
    }
}
