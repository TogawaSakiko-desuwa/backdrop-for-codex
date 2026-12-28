using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;
using BackdropForCodex.Core.Tests.Injection;
using Xunit;
using TestRepository = BackdropForCodex.Core.Tests.Runtime.WallpaperWorkspaceCoordinatorTests.ControllableSettingsRepository;

namespace BackdropForCodex.Core.Tests.Runtime;

public sealed partial class WallpaperCoordinatorTests
{
    [Fact]
    public async Task TransitionsPreserveVerifiedObserverAcrossPlaylistAndPageChanges()
    {
        var fixture = new CoordinatorFixture();
        fixture.Injection.CurrentRegion = SemanticRegion.Global;
        fixture.Injection.CanTransition = true;
        var settings = RegionSettings(fixture);
        var runtime = fixture.CreateCoordinator();
        await using var workspace = new WallpaperWorkspaceCoordinator(
            new TestRepository(settings), runtime, fixture.SourceRegistry);
        await workspace.InitializeAsync();
        var initial = await workspace.ApplyAsync();
        var observer = fixture.Injection.OnRegionChanged;
        KeepSameTarget(fixture);
        var result = await workspace.SwitchSavedProfileAsync(settings.Profiles[1].ProfileId);
        Assert.Equal(RuntimeActivationOutcome.MediaActive, result.Outcome);
        Assert.Equal(initial.Surface.Generation, result.Surface.Generation);
        Assert.Equal(settings.Profiles[1].MediaId, result.Surface.MediaId);
        Assert.Equal(1, fixture.Injection.FrozenSurfaces);
        Assert.Equal(0, fixture.Injection.StopCount);
        Assert.Same(observer, fixture.Injection.OnRegionChanged);

        KeepSameTarget(fixture);
        await workspace.SwitchSavedProfileAsync(settings.Profiles[0].ProfileId);
        Assert.Equal(2, fixture.Injection.FrozenSurfaces);
        await SwitchAndWaitAsync(fixture, runtime, SemanticRegion.Home);
        Assert.Equal(3, fixture.Injection.FrozenSurfaces);
        Assert.Equal(settings.Profiles[1].MediaId, runtime.Surface.MediaId);
        await SwitchAndWaitAsync(fixture, runtime, SemanticRegion.Conversation);
        Assert.Equal(3, fixture.Injection.FrozenSurfaces);
        Assert.Null(runtime.Surface.MediaId);
    }

    [Theory]
    [InlineData(RuntimeLaunchMode.ManualApply)]
    [InlineData(RuntimeLaunchMode.EnhancedShortcut)]
    public async Task ProfileSwitch_UsesAppliedProfilesAndPreservesSavedSettingsDraftAndRecents(RuntimeLaunchMode mode)
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture) with { RegionSwitchingEnabled = false };
        var target = settings.Profiles[1];
        var repository = new TestRepository(settings);
        await using var workspace = new WallpaperWorkspaceCoordinator(
            repository, fixture.CreateCoordinator(), fixture.SourceRegistry);
        await workspace.InitializeAsync();
        var initial = await workspace.ApplyAsync(mode);
        workspace.RenameProfile(target.ProfileId, "New saved name");
        await workspace.SaveDraftAsync();
        var saved = workspace.State.SavedDesired;
        workspace.ClearMedia(target.ProfileId);
        var draft = workspace.State.Draft;

        KeepSameTarget(fixture);
        var switched = await workspace.SwitchSavedProfileAsync(target.ProfileId);

        Assert.Equal(RuntimeActivationOutcome.MediaActive, switched.Outcome);
        Assert.Equal(target.MediaId, switched.Surface.MediaId);
        Assert.Equal(target, workspace.State.ActiveSnapshot!.ResolveProfile(SemanticRegion.Global));
        Assert.Equal(initial.ActiveSnapshot!.RecentMediaIds, workspace.State.ActiveSnapshot.RecentMediaIds);
        Assert.Equal(initial.Revision, workspace.State.LatestRevision);
        Assert.Same(saved, workspace.State.SavedDesired);
        Assert.Same(draft, workspace.State.Draft);
        Assert.True(workspace.State.IsDraftDirty);
        Assert.Equal(2, repository.SaveCount);
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(2, fixture.Discovery.CallCount);
    }

    [Theory]
    [InlineData(SemanticRegion.Home)]
    [InlineData(SemanticRegion.Conversation)]
    public async Task ProfileSwitch_IndependentPageKeepsItsSurfaceUntilGlobalIsVisible(SemanticRegion page)
    {
        var fixture = new CoordinatorFixture();
        fixture.Injection.CurrentRegion = page;
        var settings = RegionSettings(fixture);
        var target = settings.Profiles[1];
        var repository = new TestRepository(settings);
        var runtime = fixture.CreateCoordinator();
        await using var workspace = new WallpaperWorkspaceCoordinator(repository, runtime, fixture.SourceRegistry);
        await workspace.InitializeAsync();
        var initial = await workspace.ApplyAsync();
        KeepSameTarget(fixture);
        var switched = await workspace.SwitchSavedProfileAsync(target.ProfileId);
        Assert.Equal(initial.Outcome, switched.Outcome);
        Assert.Equal(initial.Surface, switched.Surface);
        Assert.Equal(0, fixture.Injection.StopCount);
        Assert.Equal(settings.ResolveProfile(page), switched.ActiveSnapshot!.ResolveProfile(page));
        Assert.Equal(target, switched.ActiveSnapshot.ResolveProfile(SemanticRegion.Global));

        await SwitchAndWaitAsync(fixture, runtime, SemanticRegion.Global);
        Assert.Equal(target.MediaId, runtime.Surface.MediaId);
        Assert.Equal(1, repository.SaveCount);
        Assert.Equal(1, fixture.Activation.CallCount);
    }

    [Theory]
    [InlineData(SemanticRegion.Home, SemanticRegion.Conversation)]
    [InlineData(SemanticRegion.Conversation, SemanticRegion.Home)]
    public async Task ProfileSwitch_OnlyExplicitPageKeepsVideoWhenGlobalCyclesThroughItsProfile(
        SemanticRegion pinned, SemanticRegion inherited)
    {
        var fixture = new CoordinatorFixture();
        fixture.Injection.CurrentRegion = pinned;
        fixture.SourceProvider.Format = MediaFormat.WebM;
        var settings = RegionSettings(fixture);
        var global = settings.Profiles[0];
        var video = settings.Profiles[1];
        settings = settings with
        {
            RegionBindings = new Dictionary<SemanticRegion, Guid>
            {
                [SemanticRegion.Global] = global.ProfileId,
                [pinned] = video.ProfileId,
            },
            MediaCatalog = settings.MediaCatalog.Select(media => media with
            {
                LastKnownKind = MediaKind.Video,
                LastKnownContentKind = WallpaperContentKind.Video,
                SourceIdentifier = Path.ChangeExtension(media.SourceIdentifier, ".webm"),
            }).ToArray(),
        };
        var runtime = fixture.CreateCoordinator();
        await using var workspace = new WallpaperWorkspaceCoordinator(
            new TestRepository(settings), runtime, fixture.SourceRegistry);
        await workspace.InitializeAsync();
        var initial = await workspace.ApplyAsync();
        Assert.Equal(pinned, initial.Surface.Region?.Applied);
        var observer = fixture.Injection.OnRegionChanged;
        foreach (var target in new[] { video, global })
        {
            KeepSameTarget(fixture);
            var result = await workspace.SwitchSavedProfileAsync(target.ProfileId);
            Assert.Equal(RuntimeActivationOutcome.MediaActive, result.Outcome);
            Assert.Equal(initial.Surface, result.Surface);
            Assert.Same(observer, fixture.Injection.OnRegionChanged);
            Assert.Equal(target.ProfileId, result.ActiveSnapshot!.ResolveProfile(SemanticRegion.Global).ProfileId);
            Assert.Equal(video.ProfileId, result.ActiveSnapshot.ResolveProfile(pinned).ProfileId);
            Assert.False(result.ActiveSnapshot.RegionBindings.ContainsKey(inherited));
        }

        Assert.Equal(1, fixture.Injection.ApplyCount);
        Assert.Equal(0, fixture.Injection.StopCount);
        Assert.Equal(1, fixture.SourceProvider.AcquireCount);
        await SwitchAndWaitAsync(fixture, runtime, inherited);
        Assert.Equal(SemanticRegion.Global, runtime.Surface.Region?.Applied);
        Assert.Equal(global.MediaId, runtime.Surface.MediaId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProfileSwitch_PreflightFailureOrCancellationKeepsLiveSessionEligible(bool cancel)
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-switch-");
        var first = Path.Combine(directory.FullName, "first.png");
        var second = Path.Combine(directory.FullName, "second.png");
        try
        {
            var png = Convert.FromBase64String(RegionSessionBrowserContractTests.PixelPng);
            await File.WriteAllBytesAsync(first, png);
            await File.WriteAllBytesAsync(second, png);
            var fixture = new CoordinatorFixture();
            var settings = RegionSettings(fixture);
            var repository = new TestRepository(settings with
            {
                RegionSwitchingEnabled = false,
                MediaCatalog = [settings.MediaCatalog[0] with { SourceIdentifier = first },
                    settings.MediaCatalog[1] with { SourceIdentifier = second }],
            });
            var registry = new WallpaperSourceProviderRegistry([new LocalFileWallpaperSourceProvider()]);
            var runtime = fixture.CreateCoordinator(sourceRegistry: registry);
            await using var workspace = new WallpaperWorkspaceCoordinator(repository, runtime, registry);
            await workspace.InitializeAsync();
            var active = await workspace.ApplyAsync();
            Assert.Equal(RuntimeActivationOutcome.MediaActive, active.Outcome);
            workspace.SelectLocalMedia(settings.Profiles[0].ProfileId,
                Path.Combine(directory.FullName, "missing.png"), MediaKind.Image);
            using var cancellation = new CancellationTokenSource();
            workspace.StateChanged += (_, args) =>
            {
                if (cancel && args.State.Phase == WallpaperWorkspacePhase.Preflighting)
                {
                    cancellation.Cancel();
                }
            };
            var abandoned = await workspace.ApplyAsync(cancellationToken: cancellation.Token);
            Assert.Equal(cancel ? RuntimeActivationOutcome.Canceled : RuntimeActivationOutcome.Failed, abandoned.Outcome);
            var before = workspace.State;
            Assert.True(before.LatestRevision > runtime.Status.Revision);

            KeepSameTarget(fixture);
            var switched = await workspace.SwitchSavedProfileAsync(settings.Profiles[1].ProfileId);
            Assert.Equal(RuntimeActivationOutcome.MediaActive, switched.Outcome);
            Assert.Equal(active.Revision, switched.Revision);
            Assert.Equal(settings.Profiles[1].MediaId, switched.Surface.MediaId);
            Assert.Equal(before.LatestRevision, workspace.State.LatestRevision);
            Assert.Same(before.Error, workspace.State.Error);
            Assert.Same(before.Draft, workspace.State.Draft);
            Assert.Same(before.SavedDesired, workspace.State.SavedDesired);
            Assert.Equal(1, repository.SaveCount);
            Assert.Equal(1, fixture.Activation.CallCount);
        }
        finally
        {
            File.Delete(first);
            File.Delete(second);
            directory.Delete();
        }
    }

    [Fact]
    public async Task ProfileSwitch_MatchingSnapshotAndRevisionCannotReplaceAnotherGeneration()
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture) with { RegionSwitchingEnabled = false };
        var runtime = fixture.CreateCoordinator();
        await using var workspace = new WallpaperWorkspaceCoordinator(
            new TestRepository(settings), runtime, fixture.SourceRegistry);
        await workspace.InitializeAsync();
        var initial = await workspace.ApplyAsync();
        KeepSameTarget(fixture);
        var replacement = await runtime.ActivateAsync(
            RuntimeActivationRequest.Create(initial.Revision, initial.ActiveSnapshot!));
        Assert.Equal(RuntimeActivationOutcome.MediaActive, replacement.Outcome);
        Assert.NotEqual(initial.Surface.Generation, replacement.Surface.Generation);

        KeepSameTarget(fixture);
        var result = await workspace.SwitchSavedProfileAsync(settings.Profiles[1].ProfileId);
        Assert.Equal(RuntimeActivationOutcome.Superseded, result.Outcome);
        Assert.Equal(replacement.Surface, runtime.Surface);
        Assert.Equal(2, fixture.SourceProvider.AcquireCount);
    }

    [Fact]
    public async Task ProfileSwitch_ManualApplyOfMatchingBindingReturnsToOrdinaryGlobalPlayback()
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture);
        var target = settings.Profiles[1];
        var repository = new TestRepository(settings with
        {
            RegionBindings = new Dictionary<SemanticRegion, Guid>
            {
                [SemanticRegion.Global] = settings.Profiles[0].ProfileId,
                [SemanticRegion.Home] = target.ProfileId,
            },
        });
        await using var workspace = new WallpaperWorkspaceCoordinator(
            repository, fixture.CreateCoordinator(), fixture.SourceRegistry);
        await workspace.InitializeAsync();
        await workspace.ApplyAsync();
        KeepSameTarget(fixture);
        var switched = await workspace.SwitchSavedProfileAsync(target.ProfileId);
        Assert.Equal(SemanticRegion.Home, switched.Surface.Region?.Applied);

        workspace.SelectProfile(target.ProfileId);
        Assert.False(RegionWallpaperPlan.IsActive(workspace.State.Draft));
        KeepSameTarget(fixture);
        var applied = await workspace.ApplyAsync();
        Assert.Equal(RuntimeActivationOutcome.MediaActive, applied.Outcome);
        Assert.Null(applied.Surface.Region);
        Assert.NotEqual(switched.Surface.Generation, applied.Surface.Generation);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("missing-profile")]
    [InlineData("paused")]
    [InlineData("restored")]
    [InlineData("revoked")]
    [InlineData("deleted")]
    [InlineData("relinked")]
    [InlineData("not-started")]
    [InlineData("changed-type")]
    [InlineData("unreadable")]
    [InlineData("canceled")]
    public async Task ProfileSwitch_RejectsUnavailableTargetWithoutTakingOverCurrentSurface(string reason)
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture) with { RegionSwitchingEnabled = false };
        var repository = new TestRepository(settings);
        await using var workspace = new WallpaperWorkspaceCoordinator(
            repository, fixture.CreateCoordinator(), fixture.SourceRegistry);
        await workspace.InitializeAsync();
        if (reason != "not-started")
        {
            await workspace.ApplyAsync();
        }

        var id = settings.Profiles[1].ProfileId;
        using var cancellation = new CancellationTokenSource();
        switch (reason)
        {
            case "empty": id = settings.Profiles[2].ProfileId; break;
            case "missing-profile": id = Guid.CreateVersion7(); break;
            case "paused": await workspace.SetPausedAsync(true); break;
            case "restored": await workspace.RestoreOfficialAsync(); break;
            case "revoked": await workspace.SetRiskAcceptanceAsync(false); break;
            case "deleted":
                workspace.DeleteProfile(id, settings.Profiles[0].ProfileId);
                await workspace.SaveDraftAsync();
                break;
            case "relinked":
                workspace.ReplaceDraft(settings with
                {
                    MediaCatalog = [fixture.ValidMedia, settings.MediaCatalog[1] with
                    {
                        SourceIdentifier = Path.GetFullPath("relinked.png"),
                    }],
                });
                await workspace.SaveDraftAsync();
                break;
            case "changed-type": fixture.SourceProvider.Format = MediaFormat.WebM; break;
            case "unreadable": fixture.SourceProvider.AcquireException = new FileNotFoundException(); break;
            case "canceled": cancellation.Cancel(); break;
        }

        var before = workspace.State;
        var saves = repository.SaveCount;
        var launches = fixture.Activation.CallCount;
        var result = await workspace.SwitchSavedProfileAsync(id, cancellation.Token);
        Assert.True(result.Outcome is RuntimeActivationOutcome.Failed or RuntimeActivationOutcome.Canceled
            or RuntimeActivationOutcome.SavedButNotActivated);
        Assert.Equal(before.RuntimeSurface, workspace.State.RuntimeSurface);
        Assert.True(SettingsV3Comparer.DurableEquals(before.ActiveSnapshot, workspace.State.ActiveSnapshot));
        Assert.Equal(saves, repository.SaveCount);
        Assert.Equal(launches, fixture.Activation.CallCount);
    }

    [Theory]
    [InlineData(false, WallpaperContentKind.Scene)]
    [InlineData(false, WallpaperContentKind.Web)]
    [InlineData(true, WallpaperContentKind.Scene)]
    [InlineData(true, WallpaperContentKind.Web)]
    public async Task ProfileSwitch_CannotAuthorizeAProjectWindow(bool previouslyDirect, WallpaperContentKind kind)
    {
        var fixture = new CoordinatorFixture();
        var project = new FakeProjectSourceProvider(kind, allowAcquire: true);
        var factory = new FakeDynamicWallpaperActivationFactory();
        var registry = new WallpaperSourceProviderRegistry([fixture.SourceProvider, project]);
        var media = SceneSettings().MediaCatalog[0] with
        {
            LastKnownContentKind = previouslyDirect ? WallpaperContentKind.Image : kind,
        };
        var target = WallpaperProfile.CreateDefault("Changed project") with { MediaId = media.MediaId };
        var settings = fixture.ValidSettings with
        {
            Profiles = [.. fixture.ValidSettings.Profiles, target],
            MediaCatalog = [fixture.ValidMedia, media],
        };
        var runtime = fixture.CreateCoordinator(sourceRegistry: registry, dynamicActivationFactory: factory);
        await using var workspace = new WallpaperWorkspaceCoordinator(new TestRepository(settings), runtime, registry);
        await workspace.InitializeAsync();
        var initial = await workspace.ApplyAsync();
        var result = await workspace.SwitchSavedProfileAsync(target.ProfileId);
        Assert.Equal(RuntimeActivationOutcome.Failed, result.Outcome);
        Assert.Equal(initial.Surface, runtime.Surface);
        Assert.Equal(0, project.AcquireCount);
        Assert.Equal(0, factory.ActivateCount);
    }

    [Theory]
    [InlineData(WallpaperContentKind.Scene)]
    [InlineData(WallpaperContentKind.Web)]
    public async Task ProfileSwitch_CannotReplaceActiveProjectWindow(WallpaperContentKind kind)
    {
        var fixture = new CoordinatorFixture();
        var project = new FakeProjectSourceProvider(kind, allowAcquire: true);
        var factory = new FakeDynamicWallpaperActivationFactory();
        var registry = new WallpaperSourceProviderRegistry([fixture.SourceProvider, project]);
        var scenario = SceneSettings();
        var target = WallpaperProfile.CreateDefault("Local") with { MediaId = fixture.ValidMedia.MediaId };
        var settings = scenario with
        {
            Profiles = [.. scenario.Profiles, target],
            MediaCatalog = [scenario.MediaCatalog[0] with { LastKnownContentKind = kind }, fixture.ValidMedia],
        };
        var runtime = fixture.CreateCoordinator(sourceRegistry: registry, dynamicActivationFactory: factory);
        await using var workspace = new WallpaperWorkspaceCoordinator(new TestRepository(settings), runtime, registry);
        await workspace.InitializeAsync();
        var initial = await workspace.ApplyAsync();
        Assert.Equal(RuntimeActivationOutcome.MediaActive, initial.Outcome);
        var result = await workspace.SwitchSavedProfileAsync(target.ProfileId);
        Assert.Equal(RuntimeActivationOutcome.Failed, result.Outcome);
        Assert.Equal(initial.Surface, runtime.Surface);
        Assert.Equal(1, factory.ActivateCount);
        Assert.Equal(0, fixture.SourceProvider.AcquireCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProfileSwitch_RejectsLostProcessOrChangedTargetWithoutRelaunch(bool exited)
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture) with { RegionSwitchingEnabled = false };
        await using var workspace = new WallpaperWorkspaceCoordinator(
            new TestRepository(settings), fixture.CreateCoordinator(), fixture.SourceRegistry);
        await workspace.InitializeAsync();
        await workspace.ApplyAsync();
        if (!exited)
        {
            var original = fixture.Endpoint;
            var target = Assert.Single(original.Targets);
            var changed = new VerifiedCdpEndpoint(original.Candidate, original.Browser, original.BrowserWebSocketUri,
                [target with { Target = target.Target with { Id = "other" } }], original.Identity);
            fixture.ProcessSource.Processes = [fixture.ReviewedProcess];
            fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([changed], []));
        }

        var result = await workspace.SwitchSavedProfileAsync(settings.Profiles[1].ProfileId);
        Assert.Equal(RuntimeActivationOutcome.Failed, result.Outcome);
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(1, fixture.Injection.ApplyCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProfileSwitch_ForegroundCommandsPreemptPendingAcquisition(bool restore)
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture) with { RegionSwitchingEnabled = false };
        await using var workspace = new WallpaperWorkspaceCoordinator(
            new TestRepository(settings), fixture.CreateCoordinator(), fixture.SourceRegistry);
        await workspace.InitializeAsync();
        await workspace.ApplyAsync();
        var waiting = new AsyncCheckpoint();
        fixture.SourceProvider.BeforeAcquireAsync = (_, token) => waiting.WaitAsync(token);
        var switching = workspace.SwitchSavedProfileAsync(settings.Profiles[1].ProfileId);
        await waiting.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var result = await (restore ? workspace.RestoreOfficialAsync() : workspace.ApplyAsync())
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(RuntimeActivationOutcome.Canceled, (await switching).Outcome);
        Assert.Equal(restore ? WallpaperRuntimeSurfaceKind.Official : WallpaperRuntimeSurfaceKind.MediaActive,
            result.Surface.Kind);
        Assert.Equal(result.Surface, workspace.State.RuntimeSurface);
        Assert.Equal(1, fixture.Injection.ApplyCount);
        Assert.Equal(1, fixture.Activation.CallCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProfileSwitch_PauseDuringUploadWaitsForVideoAndDoesNotFreezeNewImage(bool video)
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture) with { RegionSwitchingEnabled = false };
        static MediaReference Video(MediaReference media) => media with
        {
            SourceIdentifier = Path.ChangeExtension(media.SourceIdentifier, ".mp4"),
            LastKnownKind = MediaKind.Video,
            LastKnownContentKind = WallpaperContentKind.Video,
        };
        settings = settings with
        {
            MediaCatalog = [Video(settings.MediaCatalog[0]), video ? Video(settings.MediaCatalog[1]) : settings.MediaCatalog[1]],
        };
        var runtime = fixture.CreateCoordinator();
        await using var workspace = new WallpaperWorkspaceCoordinator(new TestRepository(settings), runtime, fixture.SourceRegistry);
        fixture.SourceProvider.Format = MediaFormat.Mp4;
        await workspace.InitializeAsync();
        await workspace.ApplyAsync();
        KeepSameTarget(fixture);
        fixture.SourceProvider.Format = video ? MediaFormat.Mp4 : MediaFormat.Png;
        var waiting = new AsyncCheckpoint();
        fixture.Injection.BeforeApplyAsync = (_, token) => waiting.WaitAsync(token);
        var switching = workspace.SwitchSavedProfileAsync(settings.Profiles[1].ProfileId);
        await waiting.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var pause = workspace.SetPausedAsync(true);
        waiting.Release.TrySetResult();
        var switched = await switching.WaitAsync(TimeSpan.FromSeconds(5));
        await pause.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(RuntimeActivationOutcome.MediaActive, switched.Outcome);
        Assert.True(runtime.IsActive);
        Assert.Equal(video, runtime.IsPaused);
        Assert.Equal(video ? 1 : 0, fixture.Injection.SetPausedCount);
        Assert.Equal(settings.Profiles[1].MediaId, workspace.State.RuntimeSurface.MediaId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProfileSwitch_NonPlaybackWritesDoNotCancelAnUpload(bool save)
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture) with { RegionSwitchingEnabled = false };
        var repository = new TestRepository(settings);
        var runtime = fixture.CreateCoordinator();
        await using var workspace = new WallpaperWorkspaceCoordinator(repository, runtime, fixture.SourceRegistry);
        await workspace.InitializeAsync();
        await workspace.ApplyAsync();
        var target = settings.Profiles[1];
        workspace.RenameProfile(target.ProfileId, "Edited");
        KeepSameTarget(fixture);
        var waiting = new AsyncCheckpoint();
        fixture.Injection.BeforeApplyAsync = (_, token) => waiting.WaitAsync(token);
        var switching = workspace.SwitchSavedProfileAsync(target.ProfileId);
        await waiting.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var saving = save ? workspace.SaveDraftAsync() : workspace.ClearRecentMediaAsync();
        waiting.Release.TrySetResult();
        var switched = await switching.WaitAsync(TimeSpan.FromSeconds(5));
        var saved = await saving.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(RuntimeActivationOutcome.MediaActive, switched.Outcome);
        Assert.True(runtime.IsActive);
        Assert.Equal(target.MediaId, workspace.State.RuntimeSurface.MediaId);
        Assert.Equal(target, workspace.State.ActiveSnapshot!.ResolveProfile(SemanticRegion.Global));
        Assert.Equal(save ? "Edited" : target.Name, saved.Profiles[1].Name);
        Assert.Equal(!save, workspace.State.IsDraftDirty);
        Assert.Equal(2, repository.SaveCount);
        Assert.Equal(1, fixture.Activation.CallCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProfileSwitch_DecoderFailureOnlyRestoresPreviousLeaseOnSameVerifiedTarget(bool sameTarget)
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture) with { RegionSwitchingEnabled = false };
        var repository = new TestRepository(settings);
        var runtime = fixture.CreateCoordinator();
        await using var workspace = new WallpaperWorkspaceCoordinator(repository, runtime, fixture.SourceRegistry);
        await workspace.InitializeAsync();
        var original = await workspace.ApplyAsync();
        var options = fixture.Injection.LastOptions;
        var lease = fixture.PlaybackPool.ActiveLease;
        KeepSameTarget(fixture);
        if (sameTarget)
        {
            KeepSameTarget(fixture);
        }

        fixture.Injection.BeforeApplyAsync = (call, _) =>
        {
            fixture.Injection.ApplyException = call == 2 ? new WallpaperMediaLoadException("Bad video") : null;
            return Task.CompletedTask;
        };
        var failed = await workspace.SwitchSavedProfileAsync(settings.Profiles[1].ProfileId);
        Assert.Equal(RuntimeActivationOutcome.Failed, failed.Outcome);
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(1, repository.SaveCount);
        Assert.Equal(sameTarget, runtime.IsActive);
        if (!sameTarget)
        {
            Assert.Equal(2, fixture.Injection.ApplyCount);
            Assert.Null(fixture.PlaybackPool.ActiveLease);
            return;
        }

        Assert.Equal(3, fixture.Injection.ApplyCount);
        Assert.Same(lease, fixture.PlaybackPool.ActiveLease);
        Assert.Equal(options, fixture.Injection.LastOptions);
        Assert.Equal(original.Surface, workspace.State.RuntimeSurface);
        Assert.True(SettingsV3Comparer.DurableEquals(original.ActiveSnapshot, workspace.State.ActiveSnapshot));
        Assert.Equal(WallpaperRuntimePhase.Active, runtime.Status.Phase);
        KeepSameTarget(fixture);
        var next = await workspace.SwitchSavedProfileAsync(settings.Profiles[1].ProfileId);
        Assert.Equal(RuntimeActivationOutcome.MediaActive, next.Outcome);
        Assert.Equal(1, fixture.Activation.CallCount);
    }

    [Fact]
    public async Task ProfileSwitch_RecoversLiveGlobalAfterVerifiedCodexUpdateWithoutSaving()
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture) with { RegionSwitchingEnabled = false };
        var repository = new TestRepository(settings);
        await using var workspace = new WallpaperWorkspaceCoordinator(
            repository, fixture.CreateCoordinator(), fixture.SourceRegistry);
        await workspace.InitializeAsync();
        await workspace.ApplyAsync();
        KeepSameTarget(fixture);
        var switched = await workspace.SwitchSavedProfileAsync(settings.Profiles[1].ProfileId);
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.StateChanged += (_, args) =>
        {
            if (args.State.RuntimeSurface.Generation > switched.Surface.Generation)
            {
                resumed.TrySetResult();
            }
        };

        InstallUpdate(fixture);
        fixture.Injection.RaiseHealthFault();
        await resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(settings.Profiles[1].MediaId, workspace.State.RuntimeSurface.MediaId);
        Assert.Equal(settings.Profiles[0], workspace.State.SavedDesired.ResolveProfile(SemanticRegion.Global));
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(1, repository.SaveCount);
    }

    private static void KeepSameTarget(CoordinatorFixture fixture)
    {
        fixture.ProcessSource.Processes = [fixture.ReviewedProcess];
        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([fixture.Endpoint], []));
    }
}
