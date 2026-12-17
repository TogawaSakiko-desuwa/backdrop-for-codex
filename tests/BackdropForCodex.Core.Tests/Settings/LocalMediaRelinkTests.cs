using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.Settings;

public sealed class LocalMediaRelinkTests
{
    [Fact]
    public void FolderMatchesOnlyUnambiguousFileNamesOfTheSameKind()
    {
        var sources = new[]
        {
            Image(@"C:\old\Lake.png"),
            Image(@"D:\old\Lake.png"),
            Image(@"C:\old\Wave.png"),
            Image(@"C:\old\Wood.png"),
            Image(@"C:\old\Dawn.png"),
        };
        var matches = LocalMediaRelink.MatchFolder(sources, [
            Entry(@"D:\new\LAKE.png"),
            Entry(@"D:\new\wave.png"),
            Entry(@"D:\new\Wood.jpg"),
            Entry(@"D:\new\Dawn.png") with { Kind = MediaKind.Video },
        ]);
        Assert.Equal(@"D:\new\wave.png", Assert.Single(matches).Value.Path);
        Assert.True(matches.ContainsKey(sources[2].MediaId));

        Assert.Empty(LocalMediaRelink.MatchFolder([sources[0]],
            [Entry(@"D:\new\Lake.png"), Entry(@"D:\other\Lake.png")]));
        Assert.Single(LocalMediaRelink.MatchFolder([sources[0], sources[0]], [Entry(@"D:\new\Lake.png")]));
    }

    [Fact]
    public void MovingAllUsesOfAFilePreservesIdentityAndUpdatesTheLinkedRecentOnSave()
    {
        var baseline = SharedSource();
        var old = baseline.MediaCatalog[0];
        var moved = Image(@"D:\new\Lake.png");
        var selection = baseline.Profiles.Take(2).Select(item => item.ProfileId).ToHashSet();
        var result = LocalMediaRelink.Apply(baseline, selection, new Dictionary<Guid, MediaReference>
        {
            [old.MediaId] = moved,
        });
        Assert.Equal(2, result.MediaCatalog.Count);
        Assert.Equal(baseline.Profiles, result.Profiles);
        Assert.Equal(baseline.RegionBindings, result.RegionBindings);
        Assert.Equal(baseline.RecentMediaIds, result.RecentMediaIds);
        Assert.Equal(moved.SourceIdentifier, result.FindMedia(result.RecentMediaIds[0])?.SourceIdentifier);
        Assert.Equal(@"C:\old\Lake.png", baseline.MediaCatalog[0].SourceIdentifier);
        Assert.Equal(baseline.MediaCatalog[1], result.MediaCatalog[1]);
    }

    [Fact]
    public void PartialRepairDoesNotRedirectUnselectedProfilesOrDuplicateAKnownTarget()
    {
        var baseline = SharedSource();
        var old = baseline.MediaCatalog[0];
        var selected = new HashSet<Guid> { baseline.Profiles[0].ProfileId };
        var split = LocalMediaRelink.Apply(baseline, selected, new Dictionary<Guid, MediaReference>
        {
            [old.MediaId] = Image(@"D:\new\Renamed.png"),
        });
        Assert.Equal(3, split.MediaCatalog.Count);
        Assert.NotEqual(old.MediaId, split.Profiles[0].MediaId);
        Assert.Equal(old.MediaId, split.Profiles[1].MediaId);
        Assert.Equal(old, split.FindMedia(split.RecentMediaIds[0]));
        Assert.Equal(baseline.Profiles[0] with { MediaId = split.MediaCatalog[^1].MediaId }, split.Profiles[0]);

        var second = baseline.MediaCatalog[1];
        var reused = LocalMediaRelink.Apply(baseline, selected, new Dictionary<Guid, MediaReference>
        {
            [old.MediaId] = Image(second.SourceIdentifier.ToUpperInvariant()),
        });
        Assert.Equal(baseline.MediaCatalog, reused.MediaCatalog);
        Assert.Equal(second.MediaId, reused.Profiles[0].MediaId);
        Assert.Equal(old.MediaId, reused.Profiles[1].MediaId);
    }

    [Fact]
    public void AWrongTypeOrProviderCannotPartiallyChangeTheDraft()
    {
        var baseline = SharedSource();
        var masks = baseline.Profiles.Select(item => item.ProfileId).ToHashSet();
        var first = baseline.MediaCatalog[0];
        var second = baseline.MediaCatalog[1];
        foreach (var invalid in new[]
        {
            Image(@"D:\new\Other.mp4") with { LastKnownKind = MediaKind.Video },
            Image(@"D:\new\Other.png") with
            {
                SourceIdentifier = "123",
                SourceKind = MediaSourceKind.WallpaperEngineWorkshopProject,
            },
        })
        {
            Assert.Throws<ArgumentException>(() => LocalMediaRelink.Apply(
                baseline, masks, new Dictionary<Guid, MediaReference>
                {
                    [first.MediaId] = Image(@"D:\new\Lake.png"),
                    [second.MediaId] = invalid,
                }));
            Assert.Equal(first, baseline.MediaCatalog[0]);
        }
    }

    private static SettingsV3 SharedSource()
    {
        var first = Image(@"C:\old\Lake.png");
        var second = Image(@"C:\old\Dawn.png");
        var main = WallpaperProfile.CreateDefault("Main") with
        {
            MediaId = first.MediaId,
            FocusX = .83,
            BlurPx = 19,
            PanelOpacity = .65,
        };
        var home = main with { Name = "Home", ProfileId = Guid.CreateVersion7(), FocusY = .35 };
        return new SettingsV3
        {
            Profiles = [main, home, WallpaperProfile.CreateDefault("Other") with { MediaId = second.MediaId }],
            MediaCatalog = [first, second],
            RecentMediaIds = [first.MediaId],
            RegionBindings = new Dictionary<SemanticRegion, Guid>
            {
                [SemanticRegion.Global] = main.ProfileId,
                [SemanticRegion.Home] = home.ProfileId,
            },
            RegionSwitchingEnabled = true,
        }.CreateSnapshot();
    }

    private static LocalMediaEntry Entry(string path) =>
        new(path, Path.GetFileName(path), MediaKind.Image, DateTime.UnixEpoch);

    private static MediaReference Image(string path) => new()
    {
        MediaId = Guid.CreateVersion7(),
        SourceKind = MediaSourceKind.LocalFile,
        LastKnownKind = MediaKind.Image,
        SourceIdentifier = path,
    };
}
