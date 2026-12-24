using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Dynamic;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;
using Xunit;
using TestRepository = BackdropForCodex.Core.Tests.Runtime.WallpaperWorkspaceCoordinatorTests.ControllableSettingsRepository;

namespace BackdropForCodex.Core.Tests.Runtime;

public sealed partial class WallpaperCoordinatorTests
{
    [Fact]
    public void UpdateRecovery_ProcessProofRequiresExitOrALaterCreationTimeForTheSamePid()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var current = new CoordinatorFixture().Endpoint.Candidate with
        {
            ProcessId = process.Id,
            StartTimeUtc = process.StartTime.ToUniversalTime(),
        };
        Assert.False(WindowsCodexProcessSnapshotSource.HasExited(current));
        Assert.False(WindowsCodexProcessSnapshotSource.HasExited(current with { ProcessId = 0 }));
        Assert.False(WindowsCodexProcessSnapshotSource.HasExited(current with { StartTimeUtc = default }));
        Assert.False(WindowsCodexProcessSnapshotSource.HasExited(current with { SessionId = -1 }));
        Assert.False(WindowsCodexProcessSnapshotSource.HasExited(
            current with { StartTimeUtc = current.StartTimeUtc.AddSeconds(1) }));
        Assert.True(WindowsCodexProcessSnapshotSource.HasExited(
            current with { StartTimeUtc = current.StartTimeUtc.AddSeconds(-1) }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateRecovery_RebindsOnlyTheActiveSnapshotWithoutSavingOrLaunching(bool dynamic)
    {
        var fixture = new CoordinatorFixture();
        var project = new FakeProjectSourceProvider(WallpaperContentKind.Scene, allowAcquire: true);
        var factory = new FakeDynamicWallpaperActivationFactory();
        var registry = new WallpaperSourceProviderRegistry([fixture.SourceProvider, project]);
        var settings = dynamic ? SceneSettings() : fixture.ValidSettings;
        var repository = new TestRepository(settings);
        var runtime = fixture.CreateCoordinator(sourceRegistry: registry, dynamicActivationFactory: factory);
        await using var workspace = new WallpaperWorkspaceCoordinator(repository, runtime, registry);
        await workspace.InitializeAsync();
        var activated = await workspace.ApplyAsync();
        Assert.Equal(WallpaperRuntimeSurfaceKind.MediaActive, activated.Surface.Kind);
        var saved = workspace.State.SavedDesired;
        workspace.RenameProfile(saved.Profiles[0].ProfileId, "Unsaved changes");
        var draft = workspace.State.Draft;
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.StateChanged += (_, args) =>
        {
            if (args.State.RuntimeSurface.Generation > activated.Surface.Generation &&
                args.State.IsSavedDesiredActive)
            {
                recovered.TrySetResult();
            }
        };

        // The new process can briefly exist before its loopback endpoint is ready.
        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([], []));
        var next = InstallUpdate(fixture);
        var oldLease = factory.ActiveLease;
        if (dynamic)
        {
            Assert.NotNull(oldLease);
            oldLease.LoseConnection();
        }
        else
        {
            fixture.Injection.RaiseHealthFault();
        }

        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(1, repository.SaveCount);
        Assert.Equal(activated.Revision, workspace.State.LatestRevision);
        Assert.True(SettingsV3Comparer.DurableEquals(draft, workspace.State.Draft));
        Assert.True(SettingsV3Comparer.DurableEquals(saved, runtime.ActiveSnapshot));
        Assert.Null(workspace.State.Error);
        Assert.Equal(next.Package.Descriptor.Version, runtime.Compatibility.Security.Identity?.PackageVersion);
        if (dynamic)
        {
            Assert.Equal(2, factory.ActivateCount);
            Assert.NotSame(oldLease, factory.ActiveLease);
            Assert.Null(factory.LastResumeProfile);
            Assert.Equal(1, project.LeaseDisposeAttempts);
        }
        else
        {
            Assert.Equal(2, fixture.Injection.ApplyCount);
            Assert.Same(next.Endpoint, fixture.Injection.LastEndpoint);
        }
    }

    [Fact]
    public async Task UpdateRecovery_CannotStartAWebProjectThatReplacedAScene()
    {
        var fixture = new CoordinatorFixture();
        var project = new FakeProjectSourceProvider(WallpaperContentKind.Scene, allowAcquire: true);
        var factory = new FakeDynamicWallpaperActivationFactory();
        await using var runtime = fixture.CreateCoordinator(
            sourceRegistry: new WallpaperSourceProviderRegistry([project]), dynamicActivationFactory: factory);
        var settings = SceneSettings();
        await fixture.ActivateAsync(runtime, settings);
        var interrupted = new TaskCompletionSource<WallpaperRuntimeStatusChangedEventArgs>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.StatusChanged += (_, status) =>
        {
            if (status.Phase == WallpaperRuntimePhase.Faulted)
            {
                interrupted.TrySetResult(status);
            }
        };
        InstallUpdate(fixture);
        project.CurrentContentKind = WallpaperContentKind.Web;
        Assert.IsType<FakeDynamicActiveLease>(factory.ActiveLease).LoseConnection();

        var interruption = await interrupted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var result = await ((IWallpaperSessionRecovery)runtime).TryResumeAsync(
            interruption, settings, CancellationToken.None);
        Assert.Equal(RuntimeActivationOutcome.Failed, result?.Outcome);
        Assert.Equal(1, project.AcquireCount);
        Assert.Equal(1, factory.ActivateCount);
        Assert.Equal(1, project.LeaseDisposeAttempts);
        Assert.False(runtime.IsActive);
    }

    [Fact]
    public async Task UpdateRecovery_RestoreInterruptsWaitingForAnUpdateAndCannotRelaunchCodex()
    {
        var fixture = new CoordinatorFixture();
        var runtime = fixture.CreateCoordinator(WallpaperCoordinatorOptions.Default);
        await using var workspace = new WallpaperWorkspaceCoordinator(
            new TestRepository(fixture.ValidSettings), runtime, fixture.SourceRegistry);
        await workspace.InitializeAsync();
        await workspace.ApplyAsync();
        fixture.ProcessSource.ExitedOwner = fixture.Endpoint.Candidate;
        var waiting = new AsyncCheckpoint();
        fixture.ProcessSource.BeforeGetProcessesAsync = (_, token) => waiting.WaitAsync(token);
        fixture.Injection.RaiseHealthFault();
        await waiting.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var restored = await workspace.RestoreOfficialAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(WallpaperRuntimeSurfaceKind.Official, restored.Surface.Kind);
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(1, fixture.Injection.ApplyCount);
        Assert.False(runtime.IsActive);
    }

    [Theory]
    [InlineData("socket")]
    [InlineData("target")]
    [InlineData("pid-reuse")]
    [InlineData("listener")]
    [InlineData("additional-endpoint")]
    public async Task UpdateRecovery_DoesNotFollowChangesWhileReacquiringMedia(string change)
    {
        var fixture = new CoordinatorFixture();
        await using var runtime = fixture.CreateCoordinator();
        await fixture.ActivateAsync(runtime);
        var next = InstallUpdate(fixture).Endpoint;
        var target = Assert.Single(next.Targets);
        var replacement = new VerifiedCdpEndpoint(
            change switch
            {
                "pid-reuse" => next.Candidate with { StartTimeUtc = next.Candidate.StartTimeUtc.AddSeconds(1) },
                "listener" => next.Candidate with { BaseUri = new Uri("http://127.0.0.1:49153/") },
                _ => next.Candidate,
            },
            next.Browser,
            change == "socket" ? new Uri("ws://127.0.0.1:49152/devtools/browser/other") : next.BrowserWebSocketUri,
            change == "target" ? [target with { Target = target.Target with { Id = "other" } }] : next.Targets,
            next.Identity);
        fixture.Discovery.Results.Clear();
        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([next], []));
        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult(
            change == "additional-endpoint" ? [next, replacement] : [replacement], []));
        var interruption = await InterruptAsync(fixture, runtime);
        var result = await ((IWallpaperSessionRecovery)runtime).TryResumeAsync(
            interruption, fixture.ValidSettings, CancellationToken.None);
        Assert.Equal(RuntimeActivationOutcome.Failed, result?.Outcome);
        Assert.Equal(1, fixture.Injection.ApplyCount);
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(2, fixture.SourceProvider.DisposeCount);
        Assert.Null(fixture.PlaybackPool.ActiveOwnership);
    }

    [Theory]
    [InlineData("live")]
    [InlineData("paused")]
    [InlineData("ambiguous")]
    [InlineData("downgrade")]
    [InlineData("vanished")]
    [InlineData("no-consent")]
    public async Task UpdateRecovery_FailsClosedWithoutStartingAnotherProcess(string scenario)
    {
        var fixture = new CoordinatorFixture();
        await using var runtime = fixture.CreateCoordinator();
        await fixture.ActivateAsync(runtime);
        if (scenario == "paused")
        {
            await runtime.SetPausedAsync(true);
        }

        var next = InstallUpdate(fixture, scenario == "downgrade" ? new Version(26, 700, 1, 0) : null);
        switch (scenario)
        {
            case "live":
                fixture.ProcessSource.ExitedOwner = null;
                break;
            case "ambiguous":
                fixture.Discovery.Results.Clear();
                fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([next.Endpoint, next.Endpoint], []));
                break;
            case "vanished":
                fixture.ProcessSource.BeforeGetProcessesAsync = (call, _) =>
                {
                    if (call == 3)
                    {
                        fixture.ProcessSource.Processes = [];
                    }

                    return Task.CompletedTask;
                };
                break;
        }

        var interruption = await InterruptAsync(fixture, runtime);
        var result = await ((IWallpaperSessionRecovery)runtime).TryResumeAsync(
            interruption,
            fixture.ValidSettings with { AcceptedCdpRisk = scenario != "no-consent" },
            CancellationToken.None);
        Assert.False(result?.Surface.Kind == WallpaperRuntimeSurfaceKind.MediaActive);
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(1, fixture.Injection.ApplyCount);
        Assert.False(runtime.IsActive);
    }

    [Fact]
    public async Task UpdateRecovery_RetriesTransientStreamFailureOnceOnTheSameVerifiedPage()
    {
        var fixture = new CoordinatorFixture();
        var provider = new FakeProjectSourceProvider(WallpaperContentKind.Scene, allowAcquire: true);
        var factory = new FakeDynamicWallpaperActivationFactory();
        var registry = new WallpaperSourceProviderRegistry([provider]);
        var runtime = fixture.CreateCoordinator(sourceRegistry: registry, dynamicActivationFactory: factory);
        var repository = new TestRepository(SceneSettings());
        await using var workspace = new WallpaperWorkspaceCoordinator(repository, runtime, registry);
        await workspace.InitializeAsync();
        await workspace.ApplyAsync();
        fixture.ProcessSource.Processes = [fixture.ReviewedProcess];
        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([fixture.Endpoint], []));
        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([fixture.Endpoint], []));
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.StateChanged += (_, args) =>
        {
            if (args.State.IsSavedDesiredActive && args.State.RuntimeSurface.Generation == 2)
            {
                recovered.TrySetResult();
            }
        };

        Assert.IsType<FakeDynamicActiveLease>(factory.ActiveLease).LoseConnection();
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, factory.ActivateCount);
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(1, repository.SaveCount);
        Assert.Equal(1, provider.LeaseDisposeAttempts);
        Assert.Equal(new DynamicWallpaperResumeProfile(1, 0, false), factory.LastResumeProfile);
        var repeated = await InterruptAsync(fixture, runtime, factory.ActiveLease);
        Assert.NotNull(repeated.InterruptedSession);
        Assert.Null(repeated.InterruptedSession.RetryPage);
        Assert.Equal(2, provider.LeaseDisposeAttempts);
    }

    [Fact]
    public async Task UpdateRecovery_OnlySustainedPlaybackRearmsTheRetryOnTheVerifiedPage()
    {
        var fixture = new CoordinatorFixture();
        var provider = new FakeProjectSourceProvider(WallpaperContentKind.Scene, allowAcquire: true);
        var factory = new FakeDynamicWallpaperActivationFactory();
        await using var runtime = fixture.CreateCoordinator(
            sourceRegistry: new WallpaperSourceProviderRegistry([provider]), dynamicActivationFactory: factory);
        var settings = SceneSettings();
        await fixture.ActivateAsync(runtime, settings);
        fixture.ProcessSource.Processes = [fixture.ReviewedProcess];
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var lease = Assert.IsType<FakeDynamicActiveLease>(factory.ActiveLease);
            lease.HasSustainedPlayback = attempt == 1;
            var interruption = await InterruptAsync(
                fixture, runtime, lease, DynamicWallpaperPageSessionException.CleanupTimedOut());
            Assert.NotNull(interruption.InterruptedSession?.RetryPage);
            fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([fixture.Endpoint], []));
            fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([fixture.Endpoint], []));
            var result = await ((IWallpaperSessionRecovery)runtime).TryResumeAsync(
                interruption, settings, CancellationToken.None);
            Assert.Equal(RuntimeActivationOutcome.MediaActive, result?.Outcome);
            Assert.Equal(new DynamicWallpaperResumeProfile(1, 0, false), factory.LastResumeProfile);
        }

        var repeated = await InterruptAsync(fixture, runtime, factory.ActiveLease);
        Assert.NotNull(repeated.InterruptedSession);
        Assert.Null(repeated.InterruptedSession.RetryPage);
        Assert.Equal(3, factory.ActivateCount);
        Assert.Equal(3, provider.LeaseDisposeAttempts);
        Assert.Equal(1, fixture.Activation.CallCount);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task UpdateRecovery_InterruptedStreamWaitsForAnAffirmativeCleanupAfterATimeout(
        int blockedReleases, bool shouldResume)
    {
        var fixture = new CoordinatorFixture();
        var provider = new FakeProjectSourceProvider(WallpaperContentKind.Scene, allowAcquire: true);
        var factory = new FakeDynamicWallpaperActivationFactory();
        var pool = new SingleSlotActiveWallpaperPool();
        var active = SceneSettings();
        await using var runtime = fixture.CreateCoordinator(
            sourceRegistry: new WallpaperSourceProviderRegistry([provider]), dynamicActivationFactory: factory, pool: pool);
        await fixture.ActivateAsync(runtime, active);
        var original = Assert.IsType<FakeDynamicActiveLease>(factory.ActiveLease);
        for (var i = 0; i < blockedReleases; i++)
        {
            original.ReleaseFailures.Enqueue(DynamicWallpaperPageSessionException.CleanupTimedOut());
        }

        var interruption = await InterruptAsync(
            fixture, runtime, original, DynamicWallpaperPageSessionException.CleanupTimedOut());
        Assert.Equal(blockedReleases == 0 ? 1 : 0, provider.LeaseDisposeAttempts);
        Assert.Equal(1, factory.ActivateCount);
        fixture.ProcessSource.Processes = [fixture.ReviewedProcess];
        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult(
            [], [new(fixture.Endpoint.Candidate, CdpEndpointRejection.Unreachable, "temporary stall")]));
        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([fixture.Endpoint], []));
        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([fixture.Endpoint], []));
        var result = await ((IWallpaperSessionRecovery)runtime).TryResumeAsync(
            interruption, active, CancellationToken.None);
        Assert.Equal(shouldResume, result?.Outcome == RuntimeActivationOutcome.MediaActive);
        Assert.Equal(shouldResume ? 2 : 1, factory.ActivateCount);
        Assert.Equal(shouldResume ? 2 : 1, provider.AcquireCount);
        Assert.Equal(shouldResume ? 1 : 0, provider.LeaseDisposeAttempts);
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Empty(original.ReleaseFailures);
        if (!shouldResume)
        {
            Assert.NotNull(pool.ActiveOwnership);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateRecovery_CleanupRejectionOrTargetChangeCannotBeRetried(bool targetChanged)
    {
        var fixture = new CoordinatorFixture();
        var provider = new FakeProjectSourceProvider(WallpaperContentKind.Scene, allowAcquire: true);
        var factory = new FakeDynamicWallpaperActivationFactory();
        var pool = new SingleSlotActiveWallpaperPool();
        var active = SceneSettings();
        await using var runtime = fixture.CreateCoordinator(
            sourceRegistry: new WallpaperSourceProviderRegistry([provider]), dynamicActivationFactory: factory, pool: pool);
        await fixture.ActivateAsync(runtime, active);
        var original = Assert.IsType<FakeDynamicActiveLease>(factory.ActiveLease);
        original.ReleaseFailures.Enqueue(targetChanged
            ? DynamicWallpaperPageSessionException.CleanupTimedOut()
            : new DynamicWallpaperPageSessionException("rejected", DynamicWallpaperPageSessionFailureKind.CleanupNotProven));
        var interruption = await InterruptAsync(
            fixture, runtime, original, DynamicWallpaperPageSessionException.CleanupTimedOut());
        fixture.ProcessSource.Processes = [fixture.ReviewedProcess];
        var endpoint = fixture.Endpoint;
        var page = Assert.Single(endpoint.Targets);
        var changed = new VerifiedCdpEndpoint(
            endpoint.Candidate, endpoint.Browser, endpoint.BrowserWebSocketUri,
            [page with { Target = page.Target with { Id = "different" } }], endpoint.Identity);
        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([targetChanged ? changed : endpoint], []));
        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([endpoint], []));
        Assert.Null(await ((IWallpaperSessionRecovery)runtime).TryResumeAsync(
            interruption, active, CancellationToken.None));
        Assert.Equal(0, provider.LeaseDisposeAttempts);
        Assert.Equal(1, factory.ActivateCount);
        Assert.NotNull(pool.ActiveOwnership);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateRecovery_LiveStreamDoesNotFollowAnotherBrowserOrWorkPage(bool differentBrowser)
    {
        var fixture = new CoordinatorFixture();
        var provider = new FakeProjectSourceProvider(WallpaperContentKind.Scene, allowAcquire: true);
        var factory = new FakeDynamicWallpaperActivationFactory();
        await using var runtime = fixture.CreateCoordinator(
            sourceRegistry: new WallpaperSourceProviderRegistry([provider]), dynamicActivationFactory: factory);
        var active = SceneSettings();
        await fixture.ActivateAsync(runtime, active);
        var original = fixture.Endpoint;
        fixture.ProcessSource.Processes = [fixture.ReviewedProcess];
        var target = Assert.Single(original.Targets);
        var changed = new VerifiedCdpEndpoint(
            original.Candidate, original.Browser,
            differentBrowser ? new Uri("ws://127.0.0.1:49152/devtools/browser/other") : original.BrowserWebSocketUri,
            differentBrowser ? original.Targets : [target with { Target = target.Target with { Id = "other" } }],
            original.Identity);
        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([changed], []));
        var failed = await InterruptAsync(fixture, runtime, factory.ActiveLease);
        Assert.NotNull(failed.InterruptedSession?.RetryPage);
        var result = await ((IWallpaperSessionRecovery)runtime).TryResumeAsync(
            failed, active, CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Equal(1, factory.ActivateCount);
        Assert.Equal(1, provider.AcquireCount);
        Assert.False(runtime.IsActive);
    }

    [Theory]
    [InlineData(DynamicWallpaperPageSessionFailureKind.PageOwnershipNotProven)]
    [InlineData(DynamicWallpaperPageSessionFailureKind.CleanupNotProven)]
    public async Task UpdateRecovery_CannotRetryAnUnverifiedLivePage(DynamicWallpaperPageSessionFailureKind kind)
    {
        var fixture = new CoordinatorFixture();
        var provider = new FakeProjectSourceProvider(WallpaperContentKind.Scene, allowAcquire: true);
        var factory = new FakeDynamicWallpaperActivationFactory();
        await using var runtime = fixture.CreateCoordinator(
            sourceRegistry: new WallpaperSourceProviderRegistry([provider]), dynamicActivationFactory: factory);
        await fixture.ActivateAsync(runtime, SceneSettings());
        var failed = await InterruptAsync(fixture, runtime, factory.ActiveLease,
            new DynamicWallpaperPageSessionException("rejected", kind));
        Assert.NotNull(failed.InterruptedSession);
        Assert.Null(failed.InterruptedSession.RetryPage);
    }

    [Fact]
    public async Task UpdateRecovery_ShortcutBeforeHealthFaultDoesNotPromoteAnExitedOwner()
    {
        var fixture = new CoordinatorFixture();
        await using var runtime = fixture.CreateCoordinator();
        await fixture.ActivateAsync(runtime);
        var next = InstallUpdate(fixture);
        var request = RuntimeActivationRequest.Create(
            fixture.NextRevision(), fixture.ValidSettings, RuntimeLaunchMode.EnhancedShortcut);
        Assert.Null(await runtime.TryPromoteActiveSnapshotAsync(request));
        var result = await runtime.ActivateAsync(request);
        Assert.Equal(WallpaperRuntimeSurfaceKind.MediaActive, result.Surface.Kind);
        Assert.Equal(1, fixture.Activation.CallCount);
        Assert.Same(next.Endpoint, fixture.Injection.LastEndpoint);
    }

    private static async Task<WallpaperRuntimeStatusChangedEventArgs> InterruptAsync(
        CoordinatorFixture fixture, WallpaperCoordinator runtime,
        FakeDynamicActiveLease? lease = null, Exception? failure = null)
    {
        var interrupted = new TaskCompletionSource<WallpaperRuntimeStatusChangedEventArgs>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.StatusChanged += (_, status) =>
        {
            if (status.Phase == WallpaperRuntimePhase.Faulted)
            {
                interrupted.TrySetResult(status);
            }
        };
        if (lease is null)
        {
            fixture.Injection.RaiseHealthFault();
        }
        else
        {
            lease.LoseConnection(failure);
        }

        return await interrupted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static CoordinatorFixture InstallUpdate(CoordinatorFixture fixture, Version? version = null)
    {
        var next = new CoordinatorFixture(version ?? new Version(26, 1218, 6710, 0), 84, 1);
        fixture.ProcessSource.ExitedOwner = fixture.Endpoint.Candidate;
        fixture.Package = next.Package;
        fixture.ProcessSource.Processes = [next.ReviewedProcess];
        for (var index = 0; index < 2; index++)
        {
            fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([next.Endpoint], []));
        }

        return next;
    }

    private static SettingsV3 SceneSettings() =>
        CoordinatorFixture.CreateSettings(new MediaReference
        {
            MediaId = Guid.CreateVersion7(),
            SourceKind = MediaSourceKind.WallpaperEngineLocalProject,
            SourceIdentifier = @"C:\WallpaperEngine\projects\wallpaper\project.json",
            LastKnownKind = MediaKind.None,
            LastKnownContentKind = WallpaperContentKind.Scene,
            LastKnownDisplayName = "Scene",
        });
}
