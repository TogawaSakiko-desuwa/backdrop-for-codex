using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;
using BackdropForCodex.Core.Tests.Injection;
using Xunit;

namespace BackdropForCodex.Core.Tests.Runtime;

public sealed partial class WallpaperCoordinatorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalPlaybackInspectsOnlyTheHandleItKeepsUntilRestore(bool switching)
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-pinned-");
        var path = Path.Combine(directory.FullName, "sample.png");
        try
        {
            await File.WriteAllBytesAsync(path, Convert.FromBase64String(RegionSessionBrowserContractTests.PixelPng));
            var fixture = new CoordinatorFixture();
            var inspector = new CountingInspector();
            await using var coordinator = fixture.CreateCoordinator(
                sourceRegistry: new WallpaperSourceProviderRegistry([new LocalFileWallpaperSourceProvider(inspector)]));
            var settings = RegionSettings(fixture);
            var media = settings.MediaCatalog[switching ? 1 : 0] with { SourceIdentifier = path };
            var result = await fixture.ActivateAsync(coordinator, settings with
            {
                RegionSwitchingEnabled = switching,
                MediaCatalog = settings.MediaCatalog.Select(item => item.MediaId == media.MediaId ? media : item).ToArray(),
            });
            Assert.Equal(RuntimeActivationOutcome.MediaActive, result.Outcome);
            Assert.Equal(media.MediaId, result.Surface.MediaId);
            var retained = Assert.Single(inspector.Streams);
            Assert.True(retained.CanRead);
            Assert.Equal(path, fixture.Injection.LastOptions?.LocalMediaPath, ignoreCase: true);
            await coordinator.RestoreOfficialAsync(fixture.NextRevision());
            Assert.False(retained.CanRead);
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    private sealed class CountingInspector : IMediaStreamInspector
    {
        private readonly MediaFileInspector _inspector = new();
        public List<Stream> Streams { get; } = [];

        public Task<MediaFileMetadata> InspectAsync(
            Stream mediaStream, string mediaName, CancellationToken cancellationToken = default)
        {
            Streams.Add(mediaStream);
            return _inspector.InspectAsync(mediaStream, mediaName, cancellationToken);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DynamicActivationRetiresThePreviousDirectHeartbeatOnlyAfterPublication(bool acrossRegions)
    {
        var fixture = new CoordinatorFixture();
        var registry = new WallpaperSourceProviderRegistry(
            [fixture.SourceProvider, new FakeProjectSourceProvider(WallpaperContentKind.Scene, allowAcquire: true)]);
        await using var coordinator = fixture.CreateCoordinator(
            sourceRegistry: registry, dynamicActivationFactory: new FakeDynamicWallpaperActivationFactory());
        var previous = await fixture.ActivateAsync(coordinator, acrossRegions ? RegionSettings(fixture) : fixture.ValidSettings);
        Assert.Equal(RuntimeActivationOutcome.MediaActive, previous.Outcome);
        fixture.ProcessSource.Processes = [fixture.ReviewedProcess];
        var dynamicMedia = new MediaReference
        {
            MediaId = Guid.CreateVersion7(),
            SourceKind = MediaSourceKind.WallpaperEngineLocalProject,
            SourceIdentifier = @"C:\WallpaperEngine\projects\wallpaper\project.json",
            LastKnownKind = MediaKind.None,
            LastKnownContentKind = WallpaperContentKind.Scene,
        };

        var result = await fixture.ActivateAsync(coordinator, CoordinatorFixture.CreateSettings(dynamicMedia));

        Assert.Equal(RuntimeActivationOutcome.MediaActive, result.Outcome);
        Assert.Equal(dynamicMedia.MediaId, coordinator.Surface.MediaId);
        Assert.Null(fixture.Injection.OnRegionChanged);
        Assert.Equal(1, fixture.Injection.StopCount);
        Assert.False(fixture.Injection.IsActive);
        Assert.True(coordinator.IsActive);
    }

    [Fact]
    public async Task ApplyingWithoutRegionalConsentNeverWritesTheDraftOrLaunchesCodex()
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture);
        var directory = Directory.CreateTempSubdirectory("Backdrop-region-risk-");
        var path = Path.Combine(directory.FullName, "settings.json");
        try
        {
            using var repository = new SettingsRepository(path);
            await using var runtime = fixture.CreateCoordinator();
            await using var workspace = new WallpaperWorkspaceCoordinator(repository, runtime,
                fixture.SourceRegistry, ownsSettingsRepository: false, ownsRuntime: false);
            await workspace.InitializeAsync();
            workspace.ReplaceDraft(settings with
            {
                Profiles = [settings.Profiles[0] with { MediaId = null }, .. settings.Profiles.Skip(1)],
                AcceptedCdpRisk = false,
            });

            var result = await workspace.ApplyAsync();

            Assert.Equal(RuntimeActivationOutcome.Failed, result.Outcome);
            Assert.False(File.Exists(path));
            Assert.Equal(0, fixture.Activation.CallCount);
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    [Fact]
    public async Task EnhancedShortcutUsesTheSavedRevisionWithoutPublishingAHiddenDraft()
    {
        var fixture = new CoordinatorFixture();
        var directory = Directory.CreateTempSubdirectory("Backdrop-shortcut-");
        var path = Path.Combine(directory.FullName, "settings.json");
        try
        {
            using var repository = new SettingsRepository(path);
            await using var runtime = fixture.CreateCoordinator();
            await using var workspace = new WallpaperWorkspaceCoordinator(repository, runtime,
                fixture.SourceRegistry, ownsSettingsRepository: false, ownsRuntime: false);
            await workspace.InitializeAsync();
            workspace.ReplaceDraft(RegionSettings(fixture));
            var applied = await workspace.ApplyAsync();
            Assert.Equal(RuntimeActivationOutcome.MediaActive, applied.Outcome);
            await workspace.RestoreOfficialAsync();
            fixture.ProcessSource.Processes = [fixture.ReviewedProcess];
            fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([fixture.Endpoint], []));
            var saved = await File.ReadAllBytesAsync(path);
            var draft = workspace.State.Draft with { RegionSwitchingEnabled = false };
            workspace.ReplaceDraft(draft);

            var launch = await workspace.ApplyAsync(RuntimeLaunchMode.EnhancedShortcut);

            Assert.Equal(RuntimeActivationOutcome.MediaActive, launch.Outcome);
            Assert.Equal(SemanticRegion.Home, launch.Surface.Region?.Applied);
            Assert.True(SettingsV3Comparer.DurableEquals(applied.ActiveSnapshot, launch.ActiveSnapshot));
            Assert.True(SettingsV3Comparer.DurableEquals(draft, workspace.State.Draft));
            Assert.True(workspace.State.IsDraftDirty);
            Assert.Equal(saved, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            File.Delete(path);
            File.Delete(Path.Combine(directory.FullName, SettingsRepository.WriteLockFileName));
            directory.Delete();
        }
    }

    [Fact]
    public async Task RegionObservationUsesOnlyTheAppliedSnapshotAndLeavesTheDraftAndSavedFileAlone()
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture);
        var directory = Directory.CreateTempSubdirectory("Backdrop-region-actor-");
        var path = Path.Combine(directory.FullName, "settings.json");
        try
        {
            using var repository = new SettingsRepository(path);
            await using var runtime = fixture.CreateCoordinator();
            await using var workspace = new WallpaperWorkspaceCoordinator(repository, runtime,
                fixture.SourceRegistry, ownsSettingsRepository: false, ownsRuntime: false);
            await workspace.InitializeAsync();
            workspace.ReplaceDraft(settings);
            var result = await workspace.ApplyAsync();
            Assert.Equal(RuntimeActivationOutcome.MediaActive, result.Outcome);
            var saved = await File.ReadAllBytesAsync(path);
            var draft = workspace.State.Draft with { RegionSwitchingEnabled = false };
            workspace.ReplaceDraft(draft);
            var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            workspace.StateChanged += (_, args) =>
            {
                if (args.State.RuntimeSurface.Region?.Observed == SemanticRegion.Conversation)
                {
                    observed.TrySetResult();
                }
            };
            fixture.Injection.SwitchTo(SemanticRegion.Conversation);
            await observed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(WallpaperRuntimeSurfaceKind.Official, workspace.State.RuntimeSurface.Kind);
            Assert.True(SettingsV3Comparer.DurableEquals(draft, workspace.State.Draft));
            Assert.True(workspace.State.IsDraftDirty);
            Assert.True(workspace.State.IsSavedDesiredActive);
            Assert.Equal(saved, await File.ReadAllBytesAsync(path));
            Assert.Equal(result.Revision, workspace.State.LatestRevision);
        }
        finally
        {
            File.Delete(path);
            File.Delete(Path.Combine(directory.FullName, SettingsRepository.WriteLockFileName));
            directory.Delete();
        }
    }

    [Fact]
    public async Task RegionSwitchingStartsOnTheObservedPageAndCanReturnFromOfficial()
    {
        var fixture = new CoordinatorFixture();
        await using var coordinator = fixture.CreateCoordinator();
        var settings = RegionSettings(fixture);
        var result = await fixture.ActivateAsync(coordinator, settings);
        Assert.Equal(RuntimeActivationOutcome.MediaActive, result.Outcome);
        var homeId = settings.Profiles[1].MediaId;
        Assert.Equal(homeId, result.Surface.MediaId);
        Assert.Equal(SemanticRegion.Home, result.Surface.Region?.Applied);
        Assert.Equal(1, fixture.SourceProvider.AcquireCount);
        Assert.Equal(0, fixture.SourceProvider.DisposeCount);
        _ = new WallpaperWorkspace(settings, result.Surface, result.ActiveSnapshot);

        await SwitchAndWaitAsync(fixture, coordinator, SemanticRegion.Conversation);
        Assert.Equal(WallpaperRuntimeSurfaceKind.Official, coordinator.Surface.Kind);
        Assert.True(coordinator.Surface.OwnsInjection);
        Assert.True(coordinator.IsActive);
        Assert.Null(fixture.PlaybackPool.ActiveLease);
        Assert.Equal(1, fixture.SourceProvider.DisposeCount);
        Assert.Equal(SemanticRegion.Conversation, coordinator.Surface.Region?.Applied);
        _ = new WallpaperWorkspace(settings, coordinator.Surface, coordinator.ActiveSnapshot);

        await SwitchAndWaitAsync(fixture, coordinator, SemanticRegion.Global);
        Assert.Equal(fixture.ValidMedia.MediaId, coordinator.Surface.MediaId);
        Assert.Equal(result.Surface.Generation, coordinator.Surface.Generation);
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(1, fixture.Discovery.CallCount);
        var stale = fixture.Injection.OnRegionChanged!;
        _ = await coordinator.RestoreOfficialAsync(fixture.NextRevision());
        stale(SemanticRegion.Home);
        Assert.Equal(2, fixture.SourceProvider.AcquireCount);
        Assert.Equal(2, fixture.SourceProvider.DisposeCount);
        Assert.False(coordinator.IsActive);
        Assert.Null(coordinator.Surface.Region);
        Assert.Null(coordinator.ActiveSnapshot);
        Assert.Null(fixture.Injection.OnRegionChanged);
    }

    [Fact]
    public async Task RegionSwitchingWithEmptyGlobalRequiresCdpConsentEvenForEnhancedLaunch()
    {
        var fixture = new CoordinatorFixture();
        await using var coordinator = fixture.CreateCoordinator();
        var snapshot = RegionSettings(fixture);
        var settings = snapshot with
        {
            Profiles = [snapshot.Profiles[0] with { MediaId = null }, .. snapshot.Profiles.Skip(1)],
            AcceptedCdpRisk = false,
        };
        var rejected = await fixture.ActivateAsync(coordinator, settings, RuntimeLaunchMode.EnhancedShortcut);
        Assert.Equal(RuntimeActivationOutcome.SavedButNotActivated, rejected.Outcome);
        Assert.Equal(0, fixture.Activation.CallCount);
        Assert.Equal(0, fixture.SourceProvider.AcquireCount);
        Assert.Null(fixture.Injection.OnRegionChanged);

        fixture.Injection.CurrentRegion = SemanticRegion.Global;
        var active = await fixture.ActivateAsync(coordinator, settings with { AcceptedCdpRisk = true },
            RuntimeLaunchMode.EnhancedShortcut);
        Assert.Equal(RuntimeActivationOutcome.Official, active.Outcome);
        Assert.True(coordinator.IsActive);
        Assert.Equal(WallpaperCoordinator.RemoteDebuggingArguments, fixture.Activation.Arguments);
        await SwitchAndWaitAsync(fixture, coordinator, SemanticRegion.Home);
        Assert.Equal(settings.Profiles[1].MediaId, coordinator.Surface.MediaId);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MissingOrUndecodableRegionMediaAttemptsGlobalOnlyOnce(
        bool failGlobal, bool decoderFailure)
    {
        var fixture = new CoordinatorFixture();
        await using var coordinator = fixture.CreateCoordinator();
        if (decoderFailure)
        {
            fixture.Injection.BeforeApplyAsync = (index, _) =>
                index == 1 || failGlobal
                    ? Task.FromException(new WallpaperMediaLoadException("decode failed"))
                    : Task.CompletedTask;
        }
        else
        {
            fixture.SourceProvider.BeforeAcquireAsync = (index, _) =>
                index == 1 || failGlobal
                    ? Task.FromException(new IOException("missing media"))
                    : Task.CompletedTask;
        }

        var settings = RegionSettings(fixture);
        var result = await fixture.ActivateAsync(coordinator, settings);
        Assert.Equal(failGlobal ? RuntimeActivationOutcome.Official : RuntimeActivationOutcome.MediaActive, result.Outcome);
        Assert.Equal(SemanticRegion.Home, result.Surface.Region?.Observed);
        Assert.Equal(SemanticRegion.Global, result.Surface.Region?.Applied);
        Assert.True(result.Surface.Region?.MediaUnavailable);
        Assert.Equal(failGlobal ? null : fixture.ValidMedia.MediaId, result.Surface.MediaId);
        Assert.Equal(2, fixture.SourceProvider.AcquireCount);
        Assert.Equal(decoderFailure ? (failGlobal ? 2 : 1) : 0, fixture.SourceProvider.DisposeCount);
        Assert.Equal(!failGlobal, result.Surface.OwnsPlayback);
        Assert.True(coordinator.IsActive);
        _ = new WallpaperWorkspace(settings, result.Surface, result.ActiveSnapshot);
    }

    [Fact]
    public async Task AProjectThatChangedFromVideoToWebCannotStartAWindowOnNavigation()
    {
        var fixture = new CoordinatorFixture();
        var project = new FakeProjectSourceProvider(WallpaperContentKind.Web, allowAcquire: true);
        var dynamic = new FakeDynamicWallpaperActivationFactory();
        var registry = new WallpaperSourceProviderRegistry([fixture.SourceProvider, project]);
        await using var coordinator = fixture.CreateCoordinator(
            sourceRegistry: registry, dynamicActivationFactory: dynamic);
        var settings = RegionSettings(fixture);
        var stale = settings.MediaCatalog[1] with
        {
            SourceKind = MediaSourceKind.WallpaperEngineLocalProject,
            SourceIdentifier = @"C:\WallpaperEngine\projects\wallpaper\project.json",
            LastKnownKind = MediaKind.Video,
            LastKnownContentKind = WallpaperContentKind.Video,
        };
        fixture.Injection.CurrentRegion = SemanticRegion.Conversation;
        var ready = await fixture.ActivateAsync(
            coordinator, settings with { MediaCatalog = [settings.MediaCatalog[0], stale] });
        Assert.Equal(RuntimeActivationOutcome.Official, ready.Outcome);

        await SwitchAndWaitAsync(fixture, coordinator, SemanticRegion.Home);

        Assert.Equal(1, project.ResolveCount);
        Assert.Equal(0, project.AcquireCount);
        Assert.Equal(0, dynamic.ActivateCount);
        Assert.Equal(fixture.ValidMedia.MediaId, coordinator.Surface.MediaId);
        Assert.True(coordinator.Surface.Region?.MediaUnavailable);
        Assert.Equal(SemanticRegion.Global, coordinator.Surface.Region?.Applied);
    }

    [Fact]
    public async Task UnverifiedRegionTargetStopsWithoutMediaFallback()
    {
        var fixture = new CoordinatorFixture();
        await using var coordinator = fixture.CreateCoordinator();
        fixture.Injection.ApplyException = new WallpaperTargetAmbiguityException("target changed");
        var result = await fixture.ActivateAsync(coordinator, RegionSettings(fixture));
        Assert.Equal(RuntimeActivationOutcome.Failed, result.Outcome);
        Assert.Equal(1, fixture.SourceProvider.AcquireCount);
        Assert.Equal(1, fixture.SourceProvider.DisposeCount);
        Assert.Equal(CodexSecurityStatus.Rejected, coordinator.Compatibility.Security.Status);
        Assert.False(coordinator.IsActive);
        Assert.Null(fixture.Injection.OnRegionChanged);
        Assert.Null(fixture.PlaybackPool.ActiveLease);
    }

    [Fact]
    public async Task MatchingVideoAcrossDifferentPageProfilesKeepsProgressAndPause()
    {
        var fixture = new CoordinatorFixture();
        var settings = RegionSettings(fixture);
        var global = settings.Profiles[0];
        var video = settings.MediaCatalog[0] with
        {
            LastKnownKind = MediaKind.Video,
            LastKnownContentKind = WallpaperContentKind.Video,
            SourceIdentifier = Path.GetFullPath("loop.mp4"),
        };
        fixture.SourceProvider.Format = MediaFormat.Mp4;
        settings = settings with
        {
            Profiles = [global, settings.Profiles[1] with { MediaId = video.MediaId }, settings.Profiles[2]],
            MediaCatalog = [video],
        };
        await using var coordinator = fixture.CreateCoordinator();
        var ready = await fixture.ActivateAsync(coordinator, settings);
        Assert.Equal(RuntimeActivationOutcome.MediaActive, ready.Outcome);
        await coordinator.SetPausedAsync(true);
        await SwitchAndWaitAsync(fixture, coordinator, SemanticRegion.Global);
        Assert.True(coordinator.IsPaused);
        Assert.Equal(ready.Surface.PlaybackOwnership, coordinator.Surface.PlaybackOwnership);
        Assert.Equal(1, fixture.SourceProvider.AcquireCount);
        Assert.Equal(1, fixture.Injection.ApplyCount);
        Assert.Equal(0, fixture.Injection.SurfaceClears);
        await SwitchAndWaitAsync(fixture, coordinator, SemanticRegion.Conversation);
        Assert.False(coordinator.IsPaused);
        Assert.Null(fixture.PlaybackPool.ActiveLease);
    }

    [Theory]
    [InlineData(SemanticRegion.Home)]
    [InlineData(SemanticRegion.Global)]
    public async Task ReloadDecoderFailureFollowsTheSameFallbackPolicyWithoutRetryingTheFailedFile(
        SemanticRegion observed)
    {
        var fixture = new CoordinatorFixture();
        fixture.Injection.CurrentRegion = observed;
        await using var coordinator = fixture.CreateCoordinator();
        var ready = await fixture.ActivateAsync(coordinator, RegionSettings(fixture));
        Assert.Equal(RuntimeActivationOutcome.MediaActive, ready.Outcome);
        fixture.Injection.BeforeApplyAsync = (index, _) => index == 2
            ? Task.FromException(new WallpaperMediaLoadException("reload decode failed"))
            : Task.CompletedTask;
        fixture.Injection.RequiresSurfaceRefresh = true;
        await SwitchAndWaitAsync(fixture, coordinator, observed);
        Assert.True(coordinator.IsActive);
        Assert.True(coordinator.Surface.Region?.MediaUnavailable);
        Assert.Equal(SemanticRegion.Global, coordinator.Surface.Region?.Applied);
        var fallback = observed == SemanticRegion.Home;
        Assert.Equal(fallback ? fixture.ValidMedia.MediaId : null, coordinator.Surface.MediaId);
        Assert.Equal(fallback ? 2 : 1, fixture.SourceProvider.AcquireCount);
        Assert.Equal(1, fixture.SourceProvider.DisposeCount);
        Assert.Equal(fallback ? 3 : 2, fixture.Injection.ApplyCount);
        Assert.Equal(ready.Surface.Generation, coordinator.Surface.Generation);
    }

    [Fact]
    public async Task FailedReplacementPreservesAnOfficialRegionAndItsActiveObserver()
    {
        var fixture = new CoordinatorFixture();
        fixture.Injection.CurrentRegion = SemanticRegion.Conversation;
        await using var coordinator = fixture.CreateCoordinator();
        var ready = await fixture.ActivateAsync(coordinator, RegionSettings(fixture));
        Assert.Equal(RuntimeActivationOutcome.Official, ready.Outcome);

        var verified = coordinator.Compatibility;
        fixture.SourceProvider.AcquireException = new FileNotFoundException();
        var failed = await fixture.ActivateAsync(coordinator);
        Assert.Equal(RuntimeActivationOutcome.SavedButNotActivated, failed.Outcome);
        Assert.Equal(ready.Surface, failed.Surface);
        Assert.Equal(ready.Surface, coordinator.Surface);
        Assert.Equal(verified, coordinator.Compatibility);
        Assert.True(coordinator.IsActive);
        Assert.True(SettingsV3Comparer.DurableEquals(ready.ActiveSnapshot, coordinator.ActiveSnapshot));

        fixture.SourceProvider.AcquireException = null;
        await SwitchAndWaitAsync(fixture, coordinator, SemanticRegion.Home);
        Assert.Equal(ready.Surface.Generation, coordinator.Surface.Generation);
        Assert.Equal(SemanticRegion.Home, coordinator.Surface.Region?.Applied);
        Assert.Equal(WallpaperRuntimeSurfaceKind.MediaActive, coordinator.Surface.Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoppingCancelsASlowRegionChangeWithoutWaitingForTheMediaDeadline(bool dispose)
    {
        var fixture = new CoordinatorFixture();
        await using var coordinator = fixture.CreateCoordinator();
        var ready = await fixture.ActivateAsync(coordinator, RegionSettings(fixture));
        Assert.Equal(RuntimeActivationOutcome.MediaActive, ready.Outcome);
        var checkpoint = new AsyncCheckpoint();
        fixture.SourceProvider.BeforeAcquireAsync = (_, token) => checkpoint.WaitAsync(token);
        fixture.Injection.SwitchTo(SemanticRegion.Global);
        await checkpoint.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var faulted = false;
        coordinator.StatusChanged += (_, args) => faulted |= args.Phase == WallpaperRuntimePhase.Faulted;
        try
        {
            Task stopped = dispose
                ? coordinator.DisposeAsync().AsTask()
                : coordinator.RestoreOfficialAsync(fixture.NextRevision());
            await stopped.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(faulted);
            Assert.False(coordinator.IsActive);
            Assert.Null(coordinator.ActiveSnapshot);
            Assert.Null(coordinator.Surface.Region);
            Assert.Null(fixture.Injection.OnRegionChanged);
            Assert.Null(fixture.PlaybackPool.ActiveLease);
            Assert.Equal(1, fixture.SourceProvider.DisposeCount);
            Assert.Equal(1, fixture.Injection.ApplyCount);
        }
        finally
        {
            checkpoint.Release.TrySetResult();
        }
    }

    [Fact]
    public async Task OfficialShortcutStillStartsCodexWhenTheLastApplicationWasOfficial()
    {
        var fixture = new CoordinatorFixture();
        await using var coordinator = fixture.CreateCoordinator();
        var empty = SettingsV3.CreateDefault();
        var ready = await fixture.ActivateAsync(coordinator, empty);
        Assert.Equal(RuntimeActivationOutcome.Official, ready.Outcome);
        var request = RuntimeActivationRequest.Create(fixture.NextRevision(), empty, RuntimeLaunchMode.EnhancedShortcut);
        var launched = await coordinator.TryPromoteActiveSnapshotAsync(request) ??
            await coordinator.ActivateAsync(request);
        Assert.Equal(RuntimeActivationOutcome.Official, launched.Outcome);
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(0, fixture.Discovery.CallCount);
    }

    [Theory]
    [InlineData(SemanticRegion.Home)]
    [InlineData(SemanticRegion.Conversation)]
    public async Task RenamingAPageProfileAdvancesTheWorkerRevisionWithoutReloading(SemanticRegion initial)
    {
        var fixture = new CoordinatorFixture();
        fixture.Injection.CurrentRegion = initial;
        await using var coordinator = fixture.CreateCoordinator();
        var settings = RegionSettings(fixture);
        var ready = await fixture.ActivateAsync(coordinator, settings);
        var revision = fixture.NextRevision();
        var renamed = settings with
        {
            Profiles = [settings.Profiles[0], settings.Profiles[1] with { Name = "Renamed" }, settings.Profiles[2]],
        };
        var promoted = await coordinator.TryPromoteActiveSnapshotAsync(
            RuntimeActivationRequest.Create(revision, renamed));
        Assert.NotNull(promoted);
        Assert.Equal(ready.Surface, promoted.Surface);
        Assert.Equal(ready.Outcome, promoted.Outcome);
        Assert.Equal(initial == SemanticRegion.Home ? 1 : 0, fixture.Injection.ApplyCount);
        Assert.Equal(0, fixture.Injection.StopCount);
        await SwitchAndWaitAsync(fixture, coordinator, SemanticRegion.Global);
        Assert.Equal(revision, coordinator.Status.Revision);
        Assert.Equal(ready.Surface.Generation, coordinator.Surface.Generation);
        Assert.True(SettingsV3Comparer.DurableEquals(renamed, coordinator.ActiveSnapshot));
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(1, fixture.Discovery.CallCount);
    }

    [Fact]
    public async Task ReapplyingAnUnavailableRegionRetriesTheMissingFile()
    {
        var fixture = new CoordinatorFixture();
        fixture.SourceProvider.AcquireException = new FileNotFoundException();
        await using var coordinator = fixture.CreateCoordinator();
        var settings = RegionSettings(fixture);
        var ready = await fixture.ActivateAsync(coordinator, settings);
        Assert.True(ready.Surface.Region?.MediaUnavailable);
        fixture.SourceProvider.AcquireException = null;
        var request = RuntimeActivationRequest.Create(fixture.NextRevision(), settings);
        Assert.Null(await coordinator.TryPromoteActiveSnapshotAsync(request));
        fixture.ProcessSource.Processes = [fixture.ReviewedProcess];
        var recovered = await coordinator.ActivateAsync(request);
        Assert.Equal(RuntimeActivationOutcome.MediaActive, recovered.Outcome);
        Assert.Equal(settings.Profiles[1].MediaId, recovered.Surface.MediaId);
        Assert.False(recovered.Surface.Region?.MediaUnavailable);
    }

    [Fact]
    public async Task TargetLossInterruptsASlowSwitchAndDiscardsTheUnpublishedFile()
    {
        var fixture = new CoordinatorFixture();
        await using var coordinator = fixture.CreateCoordinator();
        var ready = await fixture.ActivateAsync(coordinator, RegionSettings(fixture));
        Assert.Equal(RuntimeActivationOutcome.MediaActive, ready.Outcome);
        var checkpoint = new AsyncCheckpoint();
        fixture.Injection.BeforeApplyAsync = (_, token) => checkpoint.WaitAsync(token);
        fixture.Injection.SwitchTo(SemanticRegion.Global);
        await checkpoint.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var faulted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.StatusChanged += (_, args) =>
        {
            if (args.Phase == WallpaperRuntimePhase.Faulted)
            {
                faulted.TrySetResult();
            }
        };
        try
        {
            fixture.Injection.RaiseHealthFault();
            await faulted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CodexSecurityStatus.Rejected, coordinator.Compatibility.Security.Status);
            Assert.False(coordinator.IsActive);
            Assert.Null(coordinator.ActiveSnapshot);
            Assert.Null(fixture.Injection.OnRegionChanged);
            Assert.Null(fixture.PlaybackPool.ActiveLease);
            Assert.Equal(2, fixture.SourceProvider.DisposeCount);
            Assert.Equal(1, fixture.PlaybackPool.ActivateCount);
        }
        finally
        {
            checkpoint.Release.TrySetResult();
        }
    }

    [Fact]
    public async Task RapidChangesCoalesceDuringSlowAcquisitionAndCannotInstallStaleMedia()
    {
        var fixture = new CoordinatorFixture();
        fixture.Injection.CurrentRegion = SemanticRegion.Conversation;
        await using var coordinator = fixture.CreateCoordinator();
        var settings = RegionSettings(fixture);
        var ready = await fixture.ActivateAsync(coordinator, settings);
        Assert.Equal(RuntimeActivationOutcome.Official, ready.Outcome);
        var checkpoint = new AsyncCheckpoint();
        fixture.SourceProvider.BeforeAcquireAsync = (index, token) =>
            index == 1 ? checkpoint.WaitAsync(token) : Task.CompletedTask;
        fixture.Injection.SwitchTo(SemanticRegion.Home);
        await checkpoint.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (var index = 0; index < 100; index++)
        {
            fixture.Injection.SwitchTo(index % 2 == 0 ? SemanticRegion.Conversation : SemanticRegion.Home);
        }

        var activated = SwitchAndWaitAsync(fixture, coordinator, SemanticRegion.Global);
        checkpoint.Release.TrySetResult();
        await activated;
        Assert.Equal(fixture.ValidMedia.MediaId, coordinator.Surface.MediaId);
        Assert.Equal(1, fixture.Injection.ApplyCount);
        Assert.Equal(2, fixture.SourceProvider.AcquireCount);
        Assert.Equal(1, fixture.SourceProvider.DisposeCount);
        Assert.Equal(1, fixture.PlaybackPool.ActivateCount);
        Assert.Equal(1, fixture.Activation.CallCount);
    }

    private static async Task SwitchAndWaitAsync(
        CoordinatorFixture fixture, WallpaperCoordinator coordinator, SemanticRegion region)
    {
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(object? sender, WallpaperRuntimeStatusChangedEventArgs args)
        {
            if (coordinator.Surface.Region?.Observed == region || args.Phase == WallpaperRuntimePhase.Faulted)
            {
                changed.TrySetResult();
            }
        }

        coordinator.StatusChanged += Observe;
        try
        {
            fixture.Injection.SwitchTo(region);
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(region, coordinator.Surface.Region?.Observed);
        }
        finally
        {
            coordinator.StatusChanged -= Observe;
        }
    }

    private static SettingsV3 RegionSettings(CoordinatorFixture fixture)
    {
        var homeMedia = fixture.ValidMedia with
        {
            MediaId = Guid.CreateVersion7(),
            SourceIdentifier = Path.GetFullPath("home.png"),
        };
        var home = WallpaperProfile.CreateDefault("Home") with { MediaId = homeMedia.MediaId };
        var conversation = WallpaperProfile.CreateDefault("Conversation");
        var global = fixture.ValidSettings.Profiles[0];
        return (fixture.ValidSettings with
        {
            Profiles = [global, home, conversation],
            MediaCatalog = [fixture.ValidMedia, homeMedia],
            RegionSwitchingEnabled = true,
            RegionBindings = new Dictionary<SemanticRegion, Guid>
            {
                [SemanticRegion.Global] = global.ProfileId,
                [SemanticRegion.Home] = home.ProfileId,
                [SemanticRegion.Conversation] = conversation.ProfileId,
            },
        }).CreateSnapshot();
    }
}
