using System.Windows;
using System.Windows.Controls;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Switching;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class SwitchingControllerTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("backdrop-switching-");
    private readonly Clock _clock = new();
    private readonly Player _player;
    private bool _busy;

    public SwitchingControllerTests() => _player = new(_directory.FullName);

    private string PathToRules => Path.Combine(_directory.FullName, "switching.json");
    private Guid A => _player.All[0];
    private Guid B => _player.All[1];
    private Guid C => _player.All[2];
    private SwitchingRules Queue => new() { Mode = SwitchingMode.Playlist, IntervalMinutes = 5, Playlist = [A, B, C] };

    private SwitchingController Create() =>
        new(_player, new SwitchingStore(PathToRules), () => _busy, _clock, () => false);

    [Fact]
    public async Task FirstTickUsesCurrentEntryAndMissedIntervalsNeverReplayInABurst()
    {
        using var controller = Create();
        controller.Save(Queue);
        await controller.TickAsync();
        _clock.Now += TimeSpan.FromSeconds(299);
        await controller.TickAsync();
        Assert.Empty(_player.Calls);
        _clock.Now += TimeSpan.FromSeconds(1);
        await controller.TickAsync();
        Assert.Equal([B], _player.Calls);
        _clock.Now += TimeSpan.FromHours(5);
        await controller.TickAsync();
        await controller.TickAsync();
        Assert.Equal([B, C], _player.Calls);
        await controller.NextAsync();
        Assert.Equal(A, controller.Current);
        await controller.SelectAsync(C);
        _clock.Now += TimeSpan.FromMinutes(4);
        await controller.TickAsync();
        Assert.Equal(C, controller.Current);
    }

    [Fact]
    public async Task SavingWhileFirstFrameArrivesStillStartsTheNextFullInterval()
    {
        using var controller = Create();
        controller.Save(Queue);
        await controller.TickAsync();
        _clock.Now += TimeSpan.FromMinutes(5);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _player.Pending = ready.Task;
        bool? completed = null;
        controller.SelectionCompleted += (_, success) => completed = success;
        var switching = controller.TickAsync();
        Assert.Equal([B], _player.Calls);
        _busy = true;
        ready.SetResult();
        await switching;
        _busy = false;
        _clock.Now += TimeSpan.FromSeconds(2);
        await controller.TickAsync();
        Assert.Equal([B], _player.Calls);
        Assert.True(completed);
        _clock.Now += TimeSpan.FromSeconds(298);
        await controller.TickAsync();
        Assert.Equal([B, C], _player.Calls);
    }

    [Fact]
    public async Task SkipsMissingMediaAndStopsWhenUserPausesOrRestoresOfficial()
    {
        using var controller = Create();
        controller.Save(Queue);
        _player.Missing = B;
        await controller.NextAsync();
        Assert.Equal([B, C], _player.Calls);
        Assert.Equal(C, controller.Current);
        controller.ToggleSuspended();
        _clock.Now += TimeSpan.FromHours(2);
        await controller.TickAsync();
        Assert.Equal(C, controller.Current);
        controller.ToggleSuspended();
        _clock.Now += TimeSpan.FromMinutes(10);
        _player.IsPaused = true;
        await controller.TickAsync();
        _player.IsPaused = false;
        _busy = true;
        await controller.TickAsync();
        _busy = false;
        _player.IsActive = false;
        await controller.SelectAsync(A);
        await controller.TickAsync();
        Assert.Equal([B, C], _player.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnavailableRegionalGlobalSkipsToNextWallpaperOrRestoresLastPlayable(bool hasThird)
    {
        using var controller = Create();
        controller.Save(hasThird ? Queue : Queue with { Playlist = [A, B] });
        _player.DecoderFailed = B;
        bool? succeeded = null;
        controller.SelectionCompleted += (_, success) => succeeded = success;
        await controller.NextAsync();
        Assert.Equal([B, hasThird ? C : A], _player.Calls);
        Assert.Equal(hasThird ? C : A, controller.Current);
        Assert.Equal(hasThird, succeeded);
        Assert.True(controller.CanSwitch);
    }

    [Fact]
    public async Task LateDecoderFailureSkipsTheWaitOnceAndDoesNotPollAnUnavailableAlbum()
    {
        using var controller = Create();
        controller.Save(Queue);
        await controller.TickAsync();
        _clock.Now += TimeSpan.FromMinutes(5);
        await controller.TickAsync();
        Assert.Equal(B, controller.Current);
        _player.RevealUnavailableGlobal();
        _clock.Now += TimeSpan.FromSeconds(2);
        await controller.TickAsync();
        Assert.Equal([B, C], _player.Calls);

        controller.Save(Queue with { Playlist = [C, A] });
        _player.RevealUnavailableGlobal();
        _player.Missing = A;
        await controller.TickAsync();
        Assert.Equal([B, C, A], _player.Calls);
        _clock.Now += TimeSpan.FromSeconds(2);
        await controller.TickAsync();
        Assert.Equal([B, C, A], _player.Calls);
        _clock.Now += TimeSpan.FromMinutes(5);
        await controller.TickAsync();
        Assert.Equal([B, C, A, A], _player.Calls);
    }

    [Fact]
    public void StartsWithFirstWallpaperOrTheCurrentTimeAndThemeWithoutChangingPlayback()
    {
        using var controller = Create();
        Assert.Equal(B, controller.StartingProfile(Queue with { Playlist = [B, A] }));
        var schedule = new SwitchingRules { Mode = SwitchingMode.Schedule, Schedule = [new(480, B), new(1320, C)] };
        Assert.Equal(C, controller.StartingProfile(schedule));
        _clock.Now += TimeSpan.FromHours(9);
        Assert.Equal(B, controller.StartingProfile(schedule));
        var theme = new SwitchingRules { Mode = SwitchingMode.Theme, LightProfileId = C, DarkProfileId = B };
        Assert.Equal(C, controller.StartingProfile(theme));
        _player.CodexUsesDarkTheme = true;
        Assert.Equal(B, controller.StartingProfile(theme));
        Assert.Empty(_player.Calls);
        Assert.Equal(SwitchingMode.Off, controller.Rules.Mode);
    }

    [Fact]
    public async Task ScheduleHonorsManualSelectionUntilNextSlotEvenWhenSlotsShareAProfile()
    {
        using var controller = Create();
        controller.Save(new SwitchingRules
        {
            Mode = SwitchingMode.Schedule,
            Schedule = [new(8 * 60, B), new(9 * 60, B), new(22 * 60, C)],
        });
        await controller.TickAsync();
        Assert.Equal(C, controller.Current);
        _clock.Now += TimeSpan.FromHours(8);
        await controller.TickAsync();
        await controller.SelectAsync(A);
        _clock.Now += TimeSpan.FromMinutes(59);
        await controller.TickAsync();
        Assert.Equal(A, controller.Current);
        _clock.Now += TimeSpan.FromMinutes(1);
        await controller.TickAsync();
        Assert.Equal([C, B, A, B], _player.Calls);
    }

    [Fact]
    public async Task FollowsCodexBeforeWindowsAndKeepsTraySelectionUntilThemeChanges()
    {
        using var controller = Create();
        controller.Save(new SwitchingRules { Mode = SwitchingMode.Theme, LightProfileId = B, DarkProfileId = C });
        await controller.TickAsync();
        _player.CodexUsesDarkTheme = true;
        await controller.TickAsync();
        await controller.SelectAsync(A);
        await controller.TickAsync();
        Assert.Equal(A, controller.Current);
        _player.CodexUsesDarkTheme = false;
        await controller.TickAsync();
        Assert.Equal([B, C, A, B], _player.Calls);
        controller.Reset();
        _player.CodexUsesDarkTheme = true;
        await controller.TickAsync();
        Assert.False(File.Exists(PathToRules));
        Assert.Equal(B, controller.Current);
    }

    [Fact]
    public async Task DeletingSavedProfileInvalidatesTrayEntryAndPlaylistBeforeReapply()
    {
        using var controller = Create();
        controller.Save(Queue);
        _player.Saved = _player.Saved with
        {
            Profiles = _player.Saved.Profiles.Where(p => p.ProfileId != B).ToArray(),
        };
        Assert.DoesNotContain(controller.LiveProfiles, p => p.ProfileId == B);
        await controller.SelectAsync(B);
        await controller.NextAsync();
        Assert.Equal([C], _player.Calls);
        Assert.Throws<InvalidDataException>(() => controller.Save(Queue));
    }

    [Fact]
    public async Task AlbumRotationIgnoresNewFilesUntilUpdatedAndSkipsRemovedFiles()
    {
        string PathFor(Guid id) => _player.Saved.FindMedia(_player.Saved.Profiles.Single(p => p.ProfileId == id).MediaId!.Value)!
            .SourceIdentifier;
        File.WriteAllText(PathFor(A), "image A");
        File.WriteAllText(PathFor(B), "image B");
        var library = new GalleryCollections(Path.Combine(_directory.FullName, "gallery.json"));
        library.Save(library.Document.Watch(_directory.FullName, out var album));
        Assert.True(await library.RefreshAsync(default));

        using var controller = Create();
        controller.Gallery = library;
        controller.Save(Queue with { GalleryAlbumId = album, Playlist = [A, B] });
        Assert.True(controller.HasNext(controller.LiveProfiles));
        await controller.NextAsync();
        Assert.Equal(B, controller.Current);

        // C already has an applied profile, but it has just appeared in this folder.
        File.WriteAllText(PathFor(C), "image C");
        Assert.True(await library.RefreshAsync(default));
        await controller.NextAsync();
        Assert.Equal(A, controller.Current);

        File.Delete(PathFor(B));
        Assert.True(await library.RefreshAsync(default));
        Assert.False(controller.HasNext(controller.LiveProfiles));
        await controller.NextAsync();
        Assert.Equal([B, A], _player.Calls);

        controller.Save(Queue with { GalleryAlbumId = album, Playlist = [A, C] });
        Assert.True(controller.HasNext(controller.LiveProfiles));
        await controller.NextAsync();
        Assert.Equal(C, controller.Current);
    }

    [Fact]
    public async Task SavingRulesRequiresApplyOnlyWhenTargetProfilesArePending()
    {
        using var controller = Create();
        controller.Save(Queue);
        Assert.False(controller.NeedsApply);
        await controller.NextAsync();
        Assert.Equal(B, controller.Current);
        Assert.False(controller.NeedsApply);

        var added = _player.Saved.ResolveProfile(SemanticRegion.Global) with
        {
            ProfileId = Guid.CreateVersion7(),
            Name = "New wallpaper",
        };
        _player.Saved = (_player.Saved with { Profiles = [.. _player.Saved.Profiles, added] }).CreateSnapshot();
        controller.Save(Queue with { Playlist = [A, added.ProfileId] });
        Assert.True(controller.NeedsApply);
        Assert.DoesNotContain(controller.LiveProfiles, p => p.ProfileId == added.ProfileId);
    }

    [Fact]
    public async Task PausingAutomaticSwitchesLetsCurrentSurfaceFinishWithoutRetryingMissingEntries()
    {
        using var controller = Create();
        controller.Save(Queue);
        await controller.TickAsync();
        _clock.Now += TimeSpan.FromMinutes(5);
        _player.Missing = B;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _player.Pending = release.Task;
        var pending = controller.TickAsync();
        Assert.False(controller.CanSwitch);
        controller.ToggleSuspended();
        release.SetResult();
        await pending;
        Assert.True(_player.FinishedPending);
        _clock.Now += TimeSpan.FromHours(1);
        await controller.TickAsync();
        Assert.Equal([B], _player.Calls);
        Assert.Equal(A, controller.Current);
        controller.ToggleSuspended();
        _clock.Now += TimeSpan.FromMinutes(5);
        await controller.TickAsync();
        Assert.Equal(C, controller.Current);
    }

    [Fact]
    public async Task ResetInterruptsInFlightSelectionAndPreventsItsContinuation()
    {
        using var controller = Create();
        controller.Save(Queue);
        _player.Block = true;
        var pending = controller.NextAsync();
        Assert.False(controller.CanSwitch);
        await controller.TickAsync();
        controller.Reset();
        await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal([B], _player.Calls);
        Assert.Equal(A, controller.Current);
        Assert.Equal(SwitchingMode.Off, controller.Rules.Mode);
    }

    [Fact]
    public async Task FailedResetPreservesThePreviouslySavedRules()
    {
        using var controller = Create();
        controller.Save(Queue);
        using (File.Open(PathToRules, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(controller.Reset);
            Assert.Equal(SwitchingMode.Playlist, controller.Rules.Mode);
        }

        await controller.NextAsync();
        Assert.Equal(B, controller.Current);
        Assert.True(File.Exists(PathToRules));
    }

    [Fact]
    public void TrayBuildsFromLiveProfilesAndRoutesClicksWithoutOpeningWorkbench()
    {
        StaTest.Run(() =>
        {
            using var controller = Create();
            controller.Save(Queue);
            var menu = new MenuItem();
            var text = new AppTextProvider();
            var opened = false;
            Task? command = null;
            void Refresh() => TrayController.PopulateSwitches(
                menu, controller, text, action => command = action(), () => opened = true);
            void Click(int index) => Assert.IsType<MenuItem>(menu.Items[index])
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            Refresh();
            Assert.True(Assert.IsType<MenuItem>(menu.Items[0]).IsChecked);
            Click(1);
            Assert.True(command?.IsCompletedSuccessfully);
            Assert.Equal(B, controller.Current);
            Refresh();
            Assert.True(Assert.IsType<MenuItem>(menu.Items[1]).IsChecked);
            Click(3);
            Assert.Equal(C, controller.Current);
            Click(5);
            Assert.True(controller.Suspended);
            Assert.False(opened);
            Click(6);
            Assert.True(opened);
            _player.IsActive = false;
            Refresh();
            Assert.False(Assert.IsType<MenuItem>(menu.Items[0]).IsEnabled);
        });
    }

    [Fact]
    public async Task CorruptRulesRequireResetAndNeverStartPlayback()
    {
        File.WriteAllText(PathToRules, "unreadable");
        using var controller = Create();
        Assert.True(controller.NeedsReset);
        await controller.TickAsync();
        Assert.Empty(_player.Calls);
        Assert.Throws<InvalidDataException>(() => controller.Save(Queue));
        Assert.Equal("unreadable", File.ReadAllText(PathToRules));
        controller.Reset();
        Assert.False(controller.NeedsReset);
        controller.Save(Queue);
        using var reopened = Create();
        Assert.Equal(Queue.Playlist, reopened.Rules.Playlist);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Player : ISwitchingPlayback
    {
        public List<Guid> Calls { get; } = [];
        public Guid[] All { get; } = [Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7()];
        public Guid? Missing { get; set; }
        public Guid? DecoderFailed { get; set; }
        public bool Block { get; set; }
        public Task? Pending { get; set; }
        public bool FinishedPending { get; private set; }
        public bool IsActive { get; set; } = true;
        public bool IsPaused { get; set; }
        public bool? CodexUsesDarkTheme { get; set; }
        public SettingsV3 Saved { get; set; }
        private SettingsV3 _active;
        private WallpaperRuntimeSurface _surface;
        public WallpaperWorkspaceState Workspace =>
            new(Saved, Saved, _active, _surface, 1, WallpaperWorkspacePhase.Idle, null);

        public Player(string mediaFolder)
        {
            var media = All.Select(id => new MediaReference
            {
                MediaId = Guid.CreateVersion7(),
                LastKnownKind = MediaKind.Image,
                SourceIdentifier = Path.Combine(mediaFolder, id + ".png"),
            }).ToArray();
            Saved = new SettingsV3
            {
                Profiles = All.Select((id, i) => new WallpaperProfile
                {
                    ProfileId = id,
                    MediaId = media[i].MediaId,
                    Name = $"Wallpaper {i}",
                }).ToArray(),
                MediaCatalog = media,
                AcceptedCdpRisk = true,
                RegionBindings = new Dictionary<SemanticRegion, Guid> { [SemanticRegion.Global] = All[0] },
            }.CreateSnapshot();
            _active = Saved;
            _surface = WallpaperRuntimeSurface.MediaActive(1, media[0].MediaId, PlaybackOwnershipToken.Create());
        }

        public void RevealUnavailableGlobal() =>
            _surface = WallpaperRuntimeSurface.Observing(1,
                new RegionPlaybackState(SemanticRegion.Global, SemanticRegion.Global, MediaUnavailable: true),
                null, null);

        public async Task<RuntimeActivationResult> SwitchSavedProfileAsync(Guid profileId, CancellationToken cancellationToken)
        {
            Calls.Add(profileId);
            if (Pending is { } pending)
            {
                await pending.WaitAsync(cancellationToken);
                FinishedPending = true;
            }

            if (Block)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            if (profileId == DecoderFailed)
            {
                _active = _active with
                {
                    RegionSwitchingEnabled = true,
                    RegionBindings = new Dictionary<SemanticRegion, Guid>
                    {
                        [SemanticRegion.Global] = profileId,
                        [SemanticRegion.Home] = All[0],
                    },
                };
                RevealUnavailableGlobal();
                return RuntimeActivationResult.Official(1, _active, _surface);
            }

            if (profileId == Missing)
            {
                return RuntimeActivationResult.Failed(1, _surface, _active, new WallpaperRuntimeError("missing", "Missing"));
            }

            _active = _active with
            {
                RegionBindings = new Dictionary<SemanticRegion, Guid> { [SemanticRegion.Global] = profileId },
            };
            var mediaId = _active.ResolveProfile(SemanticRegion.Global).MediaId!.Value;
            _surface = WallpaperRuntimeSurface.MediaActive(Calls.Count + 1, mediaId, PlaybackOwnershipToken.Create());
            return RuntimeActivationResult.MediaActive(1, _active, _surface);
        }
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
