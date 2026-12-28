using BackdropForCodex.App.Services.Switching;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed class SwitchingRulesTests
{
    private static readonly Guid Morning = Guid.CreateVersion7();
    private static readonly Guid Evening = Guid.CreateVersion7();
    private static readonly Guid Night = Guid.CreateVersion7();
    private static readonly Guid Other = Guid.CreateVersion7();
    private readonly SwitchingSelector _selector = new(new Random(123));

    [Theory]
    [InlineData(0, 0, 2)]
    [InlineData(6, 59, 2)]
    [InlineData(7, 0, 0)]
    [InlineData(18, 29, 0)]
    [InlineData(18, 30, 1)]
    [InlineData(22, 0, 2)]
    [InlineData(23, 59, 2)]
    public void ScheduleUsesMostRecentLocalStartRegardlessOfOrder(int hour, int minute, int expected)
    {
        var rules = new SwitchingRules
        {
            Mode = SwitchingMode.Schedule,
            Schedule = [new(22 * 60, Night), new(7 * 60, Morning), new(18 * 60 + 30, Evening)],
        };
        Guid[] ids = [Morning, Evening, Night];
        Assert.Equal(ids[expected], SwitchingSelector.Resolve(rules, new TimeOnly(hour, minute, 59), dark: null));
    }

    [Fact]
    public void SingleScheduledProfileAppliesAcrossMidnightAndBeforeFirstStart()
    {
        var rules = new SwitchingRules { Mode = SwitchingMode.Schedule, Schedule = [new(300, Morning)] };
        rules.Validate();
        Assert.Equal(Morning, SwitchingSelector.Resolve(rules, TimeOnly.MaxValue, dark: true));
        Assert.Equal(Morning, SwitchingSelector.Resolve(rules, TimeOnly.MinValue, dark: false));
    }

    [Fact]
    public void ThemeWaitsForKnownAppearanceAndNeverRunsWhenDisabled()
    {
        var rules = new SwitchingRules
        {
            Mode = SwitchingMode.Theme,
            LightProfileId = Morning,
            DarkProfileId = Night,
        };
        Assert.Equal(Morning, SwitchingSelector.Resolve(rules, default, dark: false));
        Assert.Equal(Night, SwitchingSelector.Resolve(rules, default, dark: true));
        Assert.Null(SwitchingSelector.Resolve(rules, default, dark: null));
        Assert.Null(SwitchingSelector.Resolve(rules with { Mode = SwitchingMode.Off }, default, dark: true));
        Assert.Null(_selector.Next(rules, new HashSet<Guid> { Morning, Night }, Morning));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NeverSelectMissingOrCurrentProfiles(bool shuffle)
    {
        var rules = new SwitchingRules
        {
            Mode = SwitchingMode.Playlist,
            Playlist = [Morning, Evening, Night],
            Shuffle = shuffle,
        };
        var eligible = new HashSet<Guid> { Other, Morning, Night };
        Assert.Equal(Night, _selector.Next(rules, eligible, Morning));
        Assert.Equal(Morning, _selector.Next(rules, eligible, Night));
        eligible.Remove(Night);
        Assert.Null(_selector.Next(rules, eligible, Morning));
        Assert.Equal(Morning, _selector.Next(rules, eligible, Other));
        eligible.Remove(Morning);
        Assert.Null(_selector.Next(rules, eligible, null));
    }

    [Fact]
    public void OrderedSelectionStartsAtFirstEligibleAndWrapsInUserOrder()
    {
        var rules = new SwitchingRules { Mode = SwitchingMode.Playlist, Playlist = [Night, Evening, Morning] };
        var eligible = rules.Playlist.ToHashSet();
        Assert.Equal(Night, _selector.Next(rules, eligible, null));
        Assert.Equal(Night, _selector.Next(rules, eligible, Other));
        Assert.Equal(Evening, _selector.Next(rules, eligible, Night));
        Assert.Equal(Morning, _selector.Next(rules, eligible, Evening));
        Assert.Equal(Night, _selector.Next(rules, eligible, Morning));
        eligible.Remove(Evening);
        Assert.Equal(Morning, _selector.Next(rules, eligible, Evening));
    }

    [Fact]
    public void ShuffleCoversEveryEligibleProfileOncePerRoundWithoutRepeatingAtBoundaries()
    {
        var rules = new SwitchingRules
        {
            Mode = SwitchingMode.Playlist,
            Playlist = [Morning, Evening, Night, Other],
            Shuffle = true,
        };
        var eligible = new HashSet<Guid> { Morning, Evening, Night };
        Guid? current = Morning;
        for (var round = 0; round < 16; round++)
        {
            var played = new HashSet<Guid>();
            if (round == 0)
            {
                played.Add(Morning);
            }

            while (played.Count < eligible.Count)
            {
                var next = _selector.Next(rules, eligible, current);
                Assert.NotNull(next);
                Assert.NotEqual(current, next);
                Assert.Contains(next.Value, eligible);
                Assert.True(played.Add(next.Value));
                current = next;
            }
        }
    }

    [Fact]
    public void InvalidOrAmbiguousRulesFailValidation()
    {
        SwitchingRules[] invalid =
        [
            new() { Mode = (SwitchingMode)42 },
            new() { IntervalMinutes = 0 },
            new() { IntervalMinutes = 1441 },
            new() { Mode = SwitchingMode.Playlist, Playlist = [Morning] },
            new() { Playlist = [Morning, Morning] },
            new() { Playlist = [Guid.Empty] },
            new() { Playlist = null! },
            new() { Schedule = null! },
            new() { Schedule = [null!] },
            new() { Mode = SwitchingMode.Schedule },
            new() { Schedule = [new(-1, Morning)] },
            new() { Schedule = [new(1440, Morning)] },
            new() { Schedule = [new(0, Guid.Empty)] },
            new() { Schedule = [new(5, Morning), new(5, Evening)] },
            new() { Schedule = Enumerable.Range(0, 25).Select(i => new ScheduleEntry(i, Morning)).ToArray() },
            new() { Mode = SwitchingMode.Theme, LightProfileId = Night },
            new() { Mode = SwitchingMode.Theme, DarkProfileId = Night },
            new() { LightProfileId = Guid.NewGuid() },
        ];
        Assert.All(invalid, rule => Assert.Throws<InvalidDataException>(rule.Validate));
    }

    [Fact]
    public void InactiveModesRetainPartiallyConfiguredValuesAndBoundariesAreInclusive()
    {
        var rules = new SwitchingRules
        {
            Playlist = [Morning],
            LightProfileId = Morning,
            IntervalMinutes = 1,
            Schedule = [new(0, Night), new(1439, Night)],
        };
        rules.Validate();
        (rules with { Mode = SwitchingMode.Theme, DarkProfileId = Morning }).Validate();
        (rules with { Mode = SwitchingMode.Schedule, IntervalMinutes = 1440 }).Validate();
    }
}
