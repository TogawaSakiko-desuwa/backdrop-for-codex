using System.IO;
using System.Text.Json.Serialization;

namespace BackdropForCodex.App.Services.Switching;

internal enum SwitchingMode
{
    Off,
    Playlist,
    Schedule,
    Theme,
}

internal sealed record ScheduleEntry(int MinuteOfDay, Guid ProfileId);

internal sealed record SwitchingRules
{
    [JsonRequired]
    public SwitchingMode Mode { get; init; }

    public Guid[] Playlist { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? GalleryAlbumId { get; init; }
    public int IntervalMinutes { get; init; } = 15;
    public bool Shuffle { get; init; }
    public ScheduleEntry[] Schedule { get; init; } = [];
    public Guid? LightProfileId { get; init; }
    public Guid? DarkProfileId { get; init; }

    public void Validate()
    {
        if (!Enum.IsDefined(Mode) || IntervalMinutes is < 1 or > 1440)
        {
            throw new InvalidDataException("Invalid switching mode or interval.");
        }

        if (GalleryAlbumId is { } album && album != GalleryDocument.FavoritesId && album.Version != 7 ||
            Playlist is null || (Mode == SwitchingMode.Playlist && Playlist.Length < 2) ||
            Playlist.Any(id => id.Version != 7) || Playlist.Distinct().Count() != Playlist.Length)
        {
            throw new InvalidDataException("The playlist must use unique profile identifiers.");
        }

        if (Schedule is null || Schedule.Length > 24 || (Mode == SwitchingMode.Schedule && Schedule.Length == 0) ||
            Schedule.Any(entry => entry is null || entry.MinuteOfDay is < 0 or >= 1440 || entry.ProfileId.Version != 7) ||
            Schedule.DistinctBy(entry => entry.MinuteOfDay).Count() != Schedule.Length)
        {
            throw new InvalidDataException("The schedule must use distinct start times and valid profiles.");
        }

        if (LightProfileId is { Version: not 7 } || DarkProfileId is { Version: not 7 } ||
            (Mode == SwitchingMode.Theme && (LightProfileId is null || DarkProfileId is null)))
        {
            throw new InvalidDataException("Theme switching requires a light and a dark profile.");
        }
    }
}

/// <summary>One selector per playback session. The shuffle history is never persisted.</summary>
internal sealed class SwitchingSelector(Random random)
{
    private readonly HashSet<Guid> _played = [];

    public static Guid? Resolve(SwitchingRules rules, TimeOnly localTime, bool? dark)
    {
        if (rules.Mode == SwitchingMode.Theme)
        {
            return dark switch
            {
                true => rules.DarkProfileId,
                false => rules.LightProfileId,
                null => null,
            };
        }

        return CurrentEntry(rules, localTime)?.ProfileId;
    }

    internal static ScheduleEntry? CurrentEntry(SwitchingRules rules, TimeOnly localTime)
    {
        if (rules.Mode != SwitchingMode.Schedule)
        {
            return null;
        }

        // The most recent start time may be yesterday's last entry. Use wall-clock
        // minutes so sleep, time-zone changes and DST do not require replaying ticks.
        var minute = localTime.Hour * 60 + localTime.Minute;
        return rules.Schedule.MinBy(entry => (minute - entry.MinuteOfDay + 1440) % 1440);
    }

    public Guid? Next(SwitchingRules rules, IReadOnlySet<Guid> eligible, Guid? current)
    {
        if (rules.Mode != SwitchingMode.Playlist)
        {
            return null;
        }

        var ids = rules.Playlist;
        var index = current is { } id ? Array.IndexOf(ids, id) : -1;
        if (!rules.Shuffle)
        {
            for (var step = 1; step <= ids.Length; step++)
            {
                var candidate = ids[(index + step) % ids.Length];
                if (candidate != current && eligible.Contains(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        // A tray selection also counts as played. Only exclude the previous round's
        // last item on the first draw of a new round, not for that entire round.
        if (index >= 0)
        {
            _played.Add(ids[index]);
        }

        var choices = ids.Where(item => item != current && eligible.Contains(item)).ToArray();
        if (choices.Length == 0)
        {
            return null;
        }

        var remaining = choices.Where(item => !_played.Contains(item)).ToArray();
        if (remaining.Length == 0)
        {
            _played.Clear();
            remaining = choices;
        }

        var selected = remaining[random.Next(remaining.Length)];
        _played.Add(selected);
        return selected;
    }
}
