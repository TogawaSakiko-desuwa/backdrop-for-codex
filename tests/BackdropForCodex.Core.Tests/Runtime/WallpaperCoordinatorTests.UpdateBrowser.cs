using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Dynamic;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Tests.Dynamic;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace BackdropForCodex.Core.Tests.Runtime;

public sealed partial class WallpaperCoordinatorTests
{
    [Collection("Reviewed selector browser contracts")]
    public sealed class UpdateBrowserContracts(ITestOutputHelper output)
    {
        [BrowserContractFact]
        [Trait("Category", "BrowserContract")]
        public Task BrowserExitReleasesThePipelineAndTheWorkspaceReattachesWithoutAnApply() =>
            RunRecoveryAsync(replaceBrowser: true);

        [BrowserContractFact]
        [Trait("Category", "BrowserContract")]
        public Task StalledCleanupReattachesAtALowerTierOnlyAfterAConfirmedRelease() =>
            RunRecoveryAsync(replaceBrowser: false);

        private async Task RunRecoveryAsync(bool replaceBrowser)
        {
            // Only the package inventory, native capture and encoded bytes are fixtures.
            // Use actual browser processes, CDP, heartbeat, playback pool and workspace actor.
            var fixture = new CoordinatorFixture();
            fixture.ProcessSource.UseSystemExitCheck = true;
            fixture.Discovery.Results.Clear();
            var events = new List<string>();
            var project = new FakeProjectSourceProvider(WallpaperContentKind.Scene, allowAcquire: true);
            var registry = new WallpaperSourceProviderRegistry([project]);
            var blocked = new StalledCleanupConnector();
            var pages = new PuppeteerDynamicWallpaperPageSessionFactory(
                replaceBrowser ? new PuppeteerDynamicWallpaperBrowserConnector() : blocked,
                new PeriodicDynamicWallpaperHeartbeatScheduler(TimeSpan.FromMilliseconds(150)));
            await using var factory = DynamicWallpaperActivationFactoryTests.CreateWithSyntheticCapture(events, pages);
            var pool = new SingleSlotActiveWallpaperPool();
            var runtime = fixture.CreateCoordinator(
                WallpaperCoordinatorOptions.Default, registry, factory, new PuppeteerWallpaperSession(), pool);
            var repository = new WallpaperWorkspaceCoordinatorTests.ControllableSettingsRepository(SceneSettings());
            await using var workspace = new WallpaperWorkspaceCoordinator(repository, runtime, registry);
            await workspace.InitializeAsync();
            runtime.StatusChanged += (_, status) => output.WriteLine(
                $"Runtime {status.Phase} {status.Revision} eligible={status.InterruptedSession is not null} " +
                $"surface={runtime.Surface.Kind} error={runtime.Surface.Error?.Code} " +
                $"type={runtime.Surface.Error?.ExceptionType} package={runtime.Compatibility.Security.Identity?.PackageVersion}");
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            workspace.StateChanged += (_, change) =>
            {
                output.WriteLine($"Workspace {change.State.Phase} {change.State.LatestRevision} " +
                    $"active={change.State.IsSavedDesiredActive}, generation={change.State.RuntimeSurface.Generation}");
                if (change.State.IsSavedDesiredActive && change.State.RuntimeSurface.Generation == 2)
                {
                    recovered.TrySetResult();
                }
            };

            foreach (var updated in replaceBrowser ? new[] { false, true } : new[] { false })
            {
                await EdgeBrowserContractHarness.WithOwnedBrowserAsync(async (page, uri, process) =>
                {
                    await PuppeteerDynamicWallpaperPageSessionBrowserContractTests.InstallFixtureAsync(page);
                    var target = await EdgeBrowserContractHarness.DescribeTargetAsync(page);
                    var browser = EdgeBrowserContractHarness.Endpoint(
                        page.Browser, uri, (target, CdpTargetClassification.CodexPage));
                    var package = updated ? new CoordinatorFixture(new Version(26, 1218, 6710, 0)) : fixture;
                    var owner = package.Endpoint.Candidate with
                    {
                        ProcessId = process.Id,
                        StartTimeUtc = process.StartTime.ToUniversalTime(),
                        BaseUri = browser.Candidate.BaseUri,
                    };
                    var endpoint = new VerifiedCdpEndpoint(
                        owner, browser.Browser, uri, browser.Targets, package.Endpoint.Identity);
                    fixture.Package = package.Package;
                    fixture.ProcessSource.Processes = [package.ReviewedProcess with
                    {
                        ProcessId = owner.ProcessId,
                        StartTimeUtc = owner.StartTimeUtc,
                    }];
                    fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([endpoint], []));
                    fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([endpoint], []));

                    const string players = "document.querySelectorAll('#codex-wallpaper-owned-root video').length";
                    Assert.Equal(0, await page.EvaluateExpressionAsync<int>(players));
                    if (!updated)
                    {
                        var result = await workspace.ApplyAsync().WaitAsync(TimeSpan.FromSeconds(15));
                        Assert.Equal(RuntimeActivationOutcome.MediaActive, result.Outcome);
                        Assert.Equal(1, await page.EvaluateExpressionAsync<int>(players));
                        if (replaceBrowser)
                        {
                            fixture.ProcessSource.BeforeGetProcessesAsync = (_, token) => ready.Task.WaitAsync(token);
                            return; // Tear down this browser without giving Backdrop a receipt.
                        }

                        fixture.Discovery.Results.Clear();
                        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([endpoint], []));
                        fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([endpoint], []));
                        await page.EvaluateExpressionAsync(
                            $"globalThis.{InjectionOwnershipContract.StateProperty}.mediaReady = false");
                        await blocked.SecondTimeout.Task.WaitAsync(TimeSpan.FromSeconds(12));
                        Assert.Equal(1, project.AcquireCount);
                        Assert.Equal(0, project.LeaseDisposeAttempts);
                        Assert.NotNull(pool.ActiveOwnership);
                    }

                    ready.TrySetResult();
                    try
                    {
                        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    }
                    finally
                    {
                        output.WriteLine($"Process scans={fixture.ProcessSource.CallCount} " +
                            $"discoveries={fixture.Discovery.CallCount} projects={project.AcquireCount} " +
                            $"events={string.Join(',', events)}");
                    }
                    Assert.Equal(1, await page.EvaluateExpressionAsync<int>(players));
                    Assert.Equal(1, events.Count(value => value == "window-dispose"));
                    Assert.Equal(1, project.LeaseDisposeAttempts);
                    Assert.Equal(1, repository.SaveCount);
                    Assert.Equal(0, fixture.Activation.CallCount);
                    Assert.NotNull(pool.ActiveOwnership);
                    if (!replaceBrowser)
                    {
                        Assert.Equal(3, blocked.CleanupChecks);
                        Assert.True(Assert.IsAssignableFrom<IDynamicWallpaperQualityStatus>(
                            pool.ActiveLease).IsBelowRequestedQuality);
                    }

                    await workspace.RestoreOfficialAsync();
                    Assert.Null(pool.ActiveOwnership);
                    Assert.Equal(0, await page.EvaluateExpressionAsync<int>(players));
                    Assert.True(page.Browser.IsConnected);
                });
            }

            Assert.Equal(2, events.Count(value => value == "window-dispose"));
            Assert.Equal(2, events.Count(value => value == "encoder-dispose"));
            Assert.Equal(2, events.Count(value => value == "capture-dispose"));
            Assert.Equal(2, project.LeaseDisposeAttempts);
        }

        // The real page still owns its player during the two unavailable cleanup
        // checks. Only the third check may call the real page and prove its release.
        private sealed class StalledCleanupConnector : IDynamicWallpaperBrowserConnector
        {
            private readonly PuppeteerDynamicWallpaperBrowserConnector _inner = new();
            private int _checks;

            internal int CleanupChecks => Volatile.Read(ref _checks);

            internal TaskCompletionSource SecondTimeout { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public async ValueTask<IDynamicWallpaperBrowserConnection> ConnectAsync(
                VerifiedCdpEndpoint endpoint, CancellationToken cancellationToken = default) =>
                new Connection(this, await _inner.ConnectAsync(endpoint, cancellationToken));

            private sealed class Connection(
                StalledCleanupConnector owner,
                IDynamicWallpaperBrowserConnection inner) : IDynamicWallpaperBrowserConnection
            {
                public bool HasVerifiedProcessExited => inner.HasVerifiedProcessExited;

                public bool HasClosedTarget(IDynamicWallpaperVerifiedPage page) => inner.HasClosedTarget(page);

                public ValueTask<DynamicWallpaperPageVerification> VerifySolePageAsync(
                    CancellationToken cancellationToken = default) => inner.VerifySolePageAsync(cancellationToken);

                public async ValueTask<bool> IsPageStillVerifiedAsync(
                    IDynamicWallpaperVerifiedPage page, CancellationToken cancellationToken = default)
                {
                    var attempt = Interlocked.Increment(ref owner._checks);
                    if (attempt == 2)
                    {
                        owner.SecondTimeout.TrySetResult();
                    }

                    if (attempt <= 2)
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    }

                    return await inner.IsPageStillVerifiedAsync(page, cancellationToken);
                }

                public ValueTask DisconnectAsync() => inner.DisconnectAsync();
            }
        }
    }
}
