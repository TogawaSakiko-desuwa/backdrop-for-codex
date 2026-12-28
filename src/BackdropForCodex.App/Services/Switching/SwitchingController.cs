using System.IO;
using System.Windows.Threading;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;
using Microsoft.Win32;

namespace BackdropForCodex.App.Services.Switching;

internal interface ISwitchingPlayback
{
    WallpaperWorkspaceState Workspace { get; }
    bool IsActive { get; }
    bool IsPaused { get; }
    bool? CodexUsesDarkTheme { get; }
    Task<RuntimeActivationResult> SwitchSavedProfileAsync(Guid profileId, CancellationToken cancellationToken);
}

/// <summary>
/// Dispatcher-owned playback policy. A rule never applies the editor draft or opens Codex.
/// The workspace actor rechecks the active session after this controller submits a selection.
/// </summary>
internal sealed class SwitchingController : ISwitchingController, IDisposable
{
    private readonly ISwitchingPlayback _player;
    private readonly SwitchingStore _store;
    private readonly Func<bool> _busy;
    private readonly TimeProvider _clock;
    private readonly Func<bool?> _systemTheme;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private SwitchingSelector _selector = new(Random.Shared);
    private CancellationTokenSource? _operation;
    private long _policyVersion;
    private long? _revision;
    private DateTimeOffset? _next;
    private (DateOnly Day, int Slot)? _handled;
    private bool _loadFailed;
    private bool _handledUnavailable;
    private bool _disposed;

    internal SwitchingController(ISwitchingPlayback player, SwitchingStore store, Func<bool> busy,
        TimeProvider? clock = null, Func<bool?>? systemTheme = null)
    {
        _player = player;
        _store = store;
        _busy = busy;
        _clock = clock ?? TimeProvider.System;
        _systemTheme = systemTheme ?? ReadWindowsTheme;
        try
        {
            Rules = _store.Load();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _loadFailed = true;
        }

        _timer.Tick += TimerTick;
    }

    public SwitchingRules Rules { get; private set; } = new();
    public bool NeedsReset => _loadFailed || _store.IsProtected;
    public IReadOnlyList<SwitchingProfile> Profiles => Choices(_player.Workspace.SavedDesired);
    internal bool Suspended { get; private set; }
    internal bool CanSwitch => !_disposed && _operation is null && !_busy() &&
        _player.IsActive && !_player.IsPaused &&
        _player.Workspace is
        {
            Phase: WallpaperWorkspacePhase.Idle, SavedDesired.AcceptedCdpRisk: true,
            ActiveSnapshot: { AcceptedCdpRisk: true } active
        } &&
        RegionWallpaperPlan.CanBind(active, active.ResolveProfile(SemanticRegion.Global));

    internal Guid? Current => _player.Workspace.ActiveSnapshot?.RegionBindings[SemanticRegion.Global];

    internal bool NeedsApply
    {
        get
        {
            if (Rules.Mode == SwitchingMode.Off)
            {
                return false;
            }

            var state = _player.Workspace;
            if (!_player.IsActive || !state.SavedDesired.AcceptedCdpRisk ||
                state.ActiveSnapshot is not { AcceptedCdpRisk: true } active ||
                !RegionWallpaperPlan.CanBind(active, active.ResolveProfile(SemanticRegion.Global)))
            {
                return true;
            }

            var targets = Rules.Mode switch
            {
                SwitchingMode.Playlist => Rules.Playlist,
                SwitchingMode.Schedule => Rules.Schedule.Select(slot => slot.ProfileId).ToArray(),
                _ => [Rules.LightProfileId!.Value, Rules.DarkProfileId!.Value],
            };
            var live = LiveProfiles.Select(p => p.ProfileId).ToHashSet();
            var saved = state.SavedDesired.Profiles.ToDictionary(p => p.ProfileId);
            var applied = active.Profiles.ToDictionary(p => p.ProfileId);
            return targets.Any(id => !live.Contains(id) || saved[id] != applied[id]);
        }
    }

    // A saved deletion takes effect immediately. Additions and relinks are only eligible
    // after Apply, which is when the user authorizes the new media for this session.
    internal IReadOnlyList<SwitchingProfile> LiveProfiles
    {
        get
        {
            var state = _player.Workspace;
            if (state.ActiveSnapshot is not { } active)
            {
                return [];
            }

            var saved = state.SavedDesired.Profiles.ToDictionary(p => p.ProfileId, p => p.MediaId);
            var sources = state.SavedDesired.MediaCatalog.ToDictionary(m => m.MediaId);
            return Choices(active).Where(p =>
                saved.TryGetValue(p.ProfileId, out var id) && id == p.MediaId &&
                id is { } mediaId && sources.TryGetValue(mediaId, out var latest) &&
                active.FindMedia(mediaId) is { } applied &&
                latest.SourceKind == applied.SourceKind && latest.LastKnownContentKind == applied.LastKnownContentKind &&
                string.Equals(latest.SourceIdentifier, applied.SourceIdentifier, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
    }

    internal event Action<long, bool>? SelectionCompleted;

    internal GalleryCollections? Gallery { get; set; }

    internal bool HasNext(IReadOnlyList<SwitchingProfile> liveProfiles)
    {
        if (NeedsReset || Rules.Mode != SwitchingMode.Playlist)
        {
            return false;
        }

        var current = Current;
        var playlist = CurrentPlaylist().Playlist.ToHashSet();
        return liveProfiles.Any(p => p.ProfileId != current && playlist.Contains(p.ProfileId));
    }

    private SwitchingRules CurrentPlaylist()
    {
        if (Rules.GalleryAlbumId is not { } albumId)
        {
            return Rules;
        }

        var paths = Gallery is { Protected: false } library
            ? library.Snapshot.Scans.GetValueOrDefault(albumId)?.Entries.Select(e => e.Path) ?? []
            : [];
        var confirmed = Rules.Playlist.ToHashSet();
        return Rules with
        {
            Playlist = GalleryCollections.MatchProfiles(paths, _player.Workspace.SavedDesired, Rules.Playlist)
                .Where(confirmed.Contains).ToArray(),
        };
    }

    internal static SwitchingProfile[] Choices(SettingsV3 snapshot) =>
        snapshot.Profiles.Where(p => p.MediaId.HasValue && RegionWallpaperPlan.CanBind(snapshot, p))
            .Select(p => new SwitchingProfile(p.ProfileId, p.Name) { MediaId = p.MediaId })
            .ToArray();

    internal void Start()
    {
        _timer.IsEnabled = !_disposed && Rules.Mode != SwitchingMode.Off;
    }

    public Guid StartingProfile(SwitchingRules rules)
    {
        rules.Validate();
        if (rules.Mode == SwitchingMode.Playlist)
        {
            return rules.Playlist[0];
        }

        var dark = rules.Mode == SwitchingMode.Theme ? _player.CodexUsesDarkTheme ?? _systemTheme() ?? false : (bool?)null;
        return SwitchingSelector.Resolve(rules, TimeOnly.FromDateTime(_clock.GetLocalNow().DateTime), dark)
            ?? throw new InvalidDataException("No starting wallpaper for these switching rules.");
    }

    public void Save(SwitchingRules rules)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (NeedsReset)
        {
            throw new InvalidDataException("Reset unreadable switching rules first.");
        }

        rules.Validate();
        var ids = Profiles.Select(p => p.ProfileId).ToHashSet();
        var invalid = rules.Mode switch
        {
            SwitchingMode.Playlist => rules.Playlist.Any(id => !ids.Contains(id)),
            SwitchingMode.Schedule => rules.Schedule.Any(s => !ids.Contains(s.ProfileId)),
            SwitchingMode.Theme => !ids.Contains(rules.LightProfileId!.Value) || !ids.Contains(rules.DarkProfileId!.Value),
            _ => false,
        };
        if (invalid)
        {
            throw new InvalidDataException("A selected wallpaper is no longer available.");
        }

        _store.Save(rules);
        ReplaceRules(rules with { Playlist = [.. rules.Playlist], Schedule = [.. rules.Schedule] });
    }

    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _store.Reset();
        _operation?.Cancel();
        ReplaceRules(new SwitchingRules());
        _loadFailed = false;
    }

    private void ReplaceRules(SwitchingRules rules)
    {
        _policyVersion++;
        Rules = rules;
        _revision = null;
        Suspended = false;
        Start();
    }

    internal void ToggleSuspended()
    {
        Suspended = !Suspended;
        // Canceling after the decoder has begun replacing the surface can clear it.
        // Let that selection finish, but discard pending retries and its old schedule.
        _policyVersion++;
        _handled = null;
        _next = _clock.GetUtcNow().AddMinutes(Rules.IntervalMinutes);
    }

    private void TimerTick(object? sender, EventArgs args) => _ = TickAsync();

    internal Task TickAsync() => RunAsync(automatic: true);
    internal Task NextAsync() => RunAsync(automatic: false);
    internal Task SelectAsync(Guid profileId) => RunAsync(automatic: false, profileId);

    private async Task RunAsync(bool automatic, Guid? selected = null)
    {
        if (!CanSwitch || (automatic && (Suspended || Rules.Mode == SwitchingMode.Off)) ||
            (selected is null && NeedsReset))
        {
            return;
        }

        var revision = _player.Workspace.LatestRevision;
        var policy = _policyVersion;
        if (_revision != revision)
        {
            _revision = revision;
            _selector = new SwitchingSelector(Random.Shared);
            _next = null;
            _handled = null;
            _handledUnavailable = false;
        }

        var current = Current;
        var now = _clock.GetLocalNow();
        var playlist = Rules.Mode == SwitchingMode.Playlist;
        var dark = Rules.Mode == SwitchingMode.Theme ? _player.CodexUsesDarkTheme ?? _systemTheme() : null;
        var slot = GetSlot(now, dark);
        if (automatic)
        {
            if (playlist)
            {
                if (_next is null && current is { } id && Rules.Playlist.Contains(id))
                {
                    _next = now.AddMinutes(Rules.IntervalMinutes);
                }

                // A pinned page can delay decoding Global until navigation. Skip
                // that failed item immediately, but never poll a broken album in a loop.
                var unavailable = IsUnavailableGlobal(_player.Workspace.RuntimeSurface);
                _handledUnavailable &= unavailable;
                if (_next > now && (!unavailable || _handledUnavailable))
                {
                    return;
                }
            }
            else
            {
                if (slot is null || _handled == slot)
                {
                    return;
                }

                selected = SwitchingSelector.Resolve(Rules, TimeOnly.FromDateTime(now.DateTime), dark);
            }
        }

        if (selected is null && !playlist)
        {
            return;
        }

        var effective = playlist && selected is null ? CurrentPlaylist() : Rules;
        if (effective.GalleryAlbumId is not null && playlist && selected is null &&
            effective.Playlist.All(id => id == current))
        {
            _next = _clock.GetUtcNow().AddMinutes(Rules.IntervalMinutes);
            return;
        }

        var eligible = LiveProfiles.Select(p => p.ProfileId).ToHashSet();
        using var operation = new CancellationTokenSource();
        _operation = operation;
        var succeeded = false;
        try
        {
            while (policy == _policyVersion && CanContinue(revision, operation))
            {
                var target = selected ?? _selector.Next(effective, eligible, current);
                if (target is not { } id || !eligible.Remove(id))
                {
                    break;
                }

                if (id == current && !IsUnavailableGlobal(_player.Workspace.RuntimeSurface))
                {
                    succeeded = true;
                    break;
                }

                var result = await _player.SwitchSavedProfileAsync(id, operation.Token);
                // A concurrent save may block new attempts. Still acknowledge a
                // completed switch so its first frame gets a full interval.
                if (!IsCurrentSession(revision, operation) ||
                    result.Outcome is RuntimeActivationOutcome.Superseded or RuntimeActivationOutcome.Canceled)
                {
                    return;
                }

                // An independent page may intentionally use the official background.
                // A failed global decoder also keeps the observer alive but has no wallpaper.
                succeeded = result.Outcome == RuntimeActivationOutcome.MediaActive ||
                    result.Outcome == RuntimeActivationOutcome.Official && !IsUnavailableGlobal(result.Surface);
                if (succeeded || selected.HasValue)
                {
                    break;
                }
            }

            if (!succeeded && policy == _policyVersion && CanContinue(revision, operation) &&
                current is { } prior && Current != prior && eligible.Contains(prior) &&
                IsUnavailableGlobal(_player.Workspace.RuntimeSurface))
            {
                // No replacement worked. Restore the original selection once, without
                // treating recovery as a successful Next or changing the saved profile.
                await _player.SwitchSavedProfileAsync(prior, operation.Token);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            // A tray command or timer error must not bring down the editor.
            succeeded = false;
        }
        finally
        {
            _operation = null;
        }

        if (operation.IsCancellationRequested || _disposed || revision != _player.Workspace.LatestRevision)
        {
            return;
        }

        if (policy != _policyVersion)
        {
            if (succeeded)
            {
                SelectionCompleted?.Invoke(revision, true);
            }

            return;
        }

        if (playlist)
        {
            _handledUnavailable = !succeeded && IsUnavailableGlobal(_player.Workspace.RuntimeSurface);
            _next = _clock.GetUtcNow().AddMinutes(Rules.IntervalMinutes);
        }
        else if (automatic || succeeded)
        {
            // A manual selection holds until the next time slot or theme change.
            _handled = slot;
        }

        SelectionCompleted?.Invoke(revision, succeeded);
    }

    private static bool IsUnavailableGlobal(WallpaperRuntimeSurface surface) => surface is
    {
        Kind: WallpaperRuntimeSurfaceKind.Official,
        Region: { MediaUnavailable: true, Applied: SemanticRegion.Global },
    };

    private bool CanContinue(long revision, CancellationTokenSource operation) =>
        !_busy() && IsCurrentSession(revision, operation);

    private bool IsCurrentSession(long revision, CancellationTokenSource operation) =>
        !operation.IsCancellationRequested && !_disposed &&
        revision == _player.Workspace.LatestRevision && _player.IsActive && !_player.IsPaused;

    private (DateOnly Day, int Slot)? GetSlot(DateTimeOffset now, bool? dark)
    {
        if (Rules.Mode == SwitchingMode.Theme && dark.HasValue)
        {
            return (default, dark.Value ? 1 : 0);
        }

        if (Rules.Mode != SwitchingMode.Schedule)
        {
            return null;
        }

        var minute = now.Hour * 60 + now.Minute;
        var start = SwitchingSelector.CurrentEntry(Rules, TimeOnly.FromDateTime(now.DateTime))!.MinuteOfDay;
        var day = DateOnly.FromDateTime(now.DateTime);
        return (start > minute ? day.AddDays(-1) : day, start);
    }

    private static bool? ReadWindowsTheme()
    {
        try
        {
            return Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", null) switch
            {
                0 => true,
                1 => false,
                _ => null,
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= TimerTick;
        _operation?.Cancel();
    }
}
