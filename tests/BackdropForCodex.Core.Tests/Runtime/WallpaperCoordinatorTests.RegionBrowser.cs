using System.Diagnostics;
using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;
using BackdropForCodex.Core.Tests.Infrastructure;
using BackdropForCodex.Core.Tests.Injection;
using PuppeteerSharp;
using Xunit;
using Xunit.Abstractions;

namespace BackdropForCodex.Core.Tests.Runtime;

public sealed partial class WallpaperCoordinatorTests
{
    [Collection("Reviewed selector browser contracts")]
    public sealed partial class RegionBrowserContracts(ITestOutputHelper output)
    {
        private const string Home = "<div data-home-ambient-suggestions></div>";

        private static string Shell(string contents) => $"""
            <!doctype html><body><div id="root"><main data-app-shell-main-surface="default">
              <div data-app-shell-main-pane="true" id="pane">{contents}</div>
            </main></div></body>
            """;

        // Sample only the disposable fixture document. A detached input can survive
        // for the lifetime of the debug connection even when all files are unlocked.
        private static Task ObserveInputsAsync(IPage page) =>
            page.EvaluateExpressionAsync("""
                (() => {
                  const refs = globalThis.uploadInputs = [];
                  const create = document.createElement.bind(document);
                  document.createElement = (tag, ...args) => {
                    const node = create(tag, ...args);
                    if (tag === "input" && refs.length < 16) refs.push(new WeakRef(node));
                    return node;
                  };
                })()
                """);

        private static async Task AssertInputsReleasedAsync(IPage page)
        {
            await page.Client.SendAsync("HeapProfiler.collectGarbage");
            var counts = await page.EvaluateExpressionAsync<int[]>("""
                [uploadInputs.length, uploadInputs.filter(ref => ref.deref()).length]
                """);
            Assert.True(counts[0] > 0);
            Assert.Equal(0, counts[1]);
        }

        private static async Task<CoordinatorFixture> CreateFixtureAsync(IPage page, Uri uri)
        {
            var target = await EdgeBrowserContractHarness.DescribeTargetAsync(page);
            var endpoint = EdgeBrowserContractHarness.Endpoint(
                page.Browser, uri, (target, CdpTargetClassification.CodexPage));
            var fixture = new CoordinatorFixture();
            fixture.Discovery.Results.Clear();
            fixture.Discovery.Results.Enqueue(new CdpDiscoveryResult([new VerifiedCdpEndpoint(
                fixture.Endpoint.Candidate with { BaseUri = endpoint.Candidate.BaseUri },
                endpoint.Browser, uri, endpoint.Targets, endpoint.Identity)], []));
            return fixture;
        }

        [BrowserContractFact]
        [Trait("Category", "BrowserContract")]
        public async Task SharedVideoRetainsThePlayerAcrossNavigationAndPauseAcrossReload()
        {
            var directory = Directory.CreateTempSubdirectory("Backdrop-page-video-");
            var path = Path.Combine(directory.FullName, "loop.webm");
            try
            {
                await EdgeBrowserContractHarness.WithPageAndWebSocketEndpointAsync(async (page, uri) =>
                {
                    await page.SetContentAsync(Shell(Home));
                    var motion = await page.CreateCDPSessionAsync();
                    await motion.SendAsync("Emulation.setEmulatedMedia", new
                    {
                        features = new[] { new { name = "prefers-reduced-motion", value = "no-preference" } },
                    });
                    await File.WriteAllBytesAsync(path, await BrowserMediaFixture.RecordVideoAsync(page));
                    var fixture = await CreateFixtureAsync(page, uri);
                    var settings = RegionSettings(fixture);
                    var media = settings.MediaCatalog[0] with
                    {
                        SourceIdentifier = path,
                        LastKnownKind = MediaKind.Video,
                        LastKnownContentKind = WallpaperContentKind.Video,
                    };
                    settings = settings with
                    {
                        MediaCatalog = [media],
                        Profiles = [settings.Profiles[0], settings.Profiles[1] with { MediaId = media.MediaId }, settings.Profiles[2]],
                    };
                    await using var coordinator = fixture.CreateCoordinator(
                        sourceRegistry: new WallpaperSourceProviderRegistry([new LocalFileWallpaperSourceProvider()]),
                        injection: new PuppeteerWallpaperSession(), pool: new SingleSlotActiveWallpaperPool());
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                    var token = timeout.Token;
                    var started = await fixture.ActivateAsync(coordinator, settings).WaitAsync(token);
                    Assert.Equal(RuntimeActivationOutcome.MediaActive, started.Outcome);
                    Assert.Equal(SemanticRegion.Home, started.Surface.Region?.Applied);
                    const string state = "globalThis.__codexWallpaperOwnedState_v1";
                    await BrowserMediaFixture.WaitUntilAsync(page, $"{state}?.media.currentTime > 0");
                    await coordinator.SetPausedAsync(true, token);
                    await page.EvaluateExpressionAsync($"""
                        globalThis.videoBefore = {state}.media;
                        globalThis.timeBefore = videoBefore.currentTime;
                        document.getElementById('pane').replaceChildren();
                        """);
                    while (coordinator.Surface.Region?.Observed == SemanticRegion.Home)
                    {
                        await Task.Delay(25, token);
                    }

                    Assert.Equal(SemanticRegion.Global, coordinator.Surface.Region?.Applied);
                    Assert.Equal(started.Surface.PlaybackOwnership, coordinator.Surface.PlaybackOwnership);
                    Assert.True(await page.EvaluateExpressionAsync<bool>($"""
                        {state}.media === videoBefore && videoBefore.paused && videoBefore.currentTime === timeBefore
                        """));
                    await page.ReloadAsync();
                    await page.SetContentAsync(Shell(""));
                    await BrowserMediaFixture.WaitUntilAsync(page, $"{state}?.hostPaused && {state}.media.paused");
                    Assert.True(coordinator.IsPaused);
                    Assert.Equal(started.Surface.PlaybackOwnership, coordinator.Surface.PlaybackOwnership);
                    AssertLocked(path);
                    await coordinator.SetPausedAsync(false, token);
                    await BrowserMediaFixture.WaitUntilAsync(page, $"!{state}.media.paused && {state}.media.currentTime > 0");
                    await coordinator.RestoreOfficialAsync(fixture.NextRevision(), token);
                    AssertReleased(path);
                    await motion.DetachAsync();
                });
            }
            finally
            {
                File.Delete(path);
                directory.Delete();
            }
        }

        [BrowserContractFact]
        [Trait("Category", "BrowserContract")]
        public async Task VerifiedSessionMovesTheOnlyFileLockAndRecoversFromBadMedia()
        {
            const string thread = """
                <div class="thread-scroll-container"><div data-thread-scroll-footer="true"></div></div>
                """;
            const string roots = "document.querySelectorAll('#codex-wallpaper-owned-root').length";
            var directory = Directory.CreateTempSubdirectory("Backdrop-page-");
            var globalPath = Path.Combine(directory.FullName, "global.png");
            var homePath = Path.Combine(directory.FullName, "home.png");
            var png = Convert.FromBase64String(RegionSessionBrowserContractTests.PixelPng);
            try
            {
                await File.WriteAllBytesAsync(globalPath, png);
                await File.WriteAllBytesAsync(homePath, png);
                await EdgeBrowserContractHarness.WithPageAndWebSocketEndpointAsync(async (page, uri) =>
                {
                    await page.SetContentAsync(Shell(Home));
                    var fixture = await CreateFixtureAsync(page, uri);
                    var settings = RegionSettings(fixture);
                    settings = settings with
                    {
                        MediaCatalog =
                        [
                            settings.MediaCatalog[0] with { SourceIdentifier = globalPath },
                            settings.MediaCatalog[1] with { SourceIdentifier = homePath },
                        ],
                    };

                    var pool = new SingleSlotActiveWallpaperPool();
                    await using var coordinator = fixture.CreateCoordinator(
                        sourceRegistry: new WallpaperSourceProviderRegistry([new LocalFileWallpaperSourceProvider()]),
                        injection: new PuppeteerWallpaperSession(), pool: pool);
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
                    var token = timeout.Token;
                    var started = await fixture.ActivateAsync(coordinator, settings).WaitAsync(token);
                    Assert.Equal(RuntimeActivationOutcome.MediaActive, started.Outcome);
                    Assert.Equal(SemanticRegion.Home, started.Surface.Region?.Applied);
                    Assert.True(coordinator.Capabilities.Regions.IsAvailable);
                    Assert.Equal(1, await page.EvaluateExpressionAsync<int>(roots));
                    AssertLocked(homePath);
                    AssertReleased(globalPath);

                    await page.ReloadAsync();
                    await page.SetContentAsync(Shell(Home));
                    await ObserveInputsAsync(page);
                    while (await page.EvaluateExpressionAsync<int>(roots) == 0)
                    {
                        await Task.Delay(50, token);
                    }

                    Assert.Equal(started.Surface.PlaybackOwnership, coordinator.Surface.PlaybackOwnership);
                    Assert.Equal(1, await page.EvaluateExpressionAsync<int>(roots));
                    AssertLocked(homePath);
                    await NavigateAsync(thread, SemanticRegion.Conversation, null);
                    Assert.Null(pool.ActiveLease);
                    AssertReleased(homePath);
                    // Pass the local header check but force Chromium to reject an incomplete PNG.
                    await File.WriteAllBytesAsync(homePath, png[..24], token);
                    await NavigateAsync(Home, SemanticRegion.Home, settings.MediaCatalog[0].MediaId, unavailable: true);
                    Assert.Equal(SemanticRegion.Global, coordinator.Surface.Region?.Applied);
                    AssertLocked(globalPath);
                    AssertReleased(homePath);

                    await NavigateAsync(thread, SemanticRegion.Conversation, null);
                    AssertReleased(globalPath);
                    File.Delete(globalPath);
                    await NavigateAsync("", SemanticRegion.Global, null, unavailable: true);
                    Assert.True(coordinator.IsActive);
                    Assert.Null(pool.ActiveLease);
                    await File.WriteAllBytesAsync(homePath, png, token);
                    await NavigateAsync(Home, SemanticRegion.Home, settings.MediaCatalog[1].MediaId);
                    AssertLocked(homePath);
                    await AssertInputsReleasedAsync(page);
                    Assert.Equal(1, fixture.Activation.CallCount);
                    Assert.Equal(1, fixture.Discovery.CallCount);
                    await coordinator.RestoreOfficialAsync(fixture.NextRevision(), token);
                    Assert.Equal(0, await page.EvaluateExpressionAsync<int>(roots));
                    AssertReleased(homePath);
                    Assert.False(coordinator.IsActive);

                    async Task NavigateAsync(string html, SemanticRegion observed, Guid? mediaId, bool unavailable = false)
                    {
                        var timer = Stopwatch.StartNew();
                        await page.EvaluateFunctionAsync("html => document.getElementById('pane').innerHTML = html", html);
                        while (coordinator.Surface.Region?.Observed != observed && coordinator.Surface.Region is not null)
                        {
                            await Task.Delay(25, token);
                        }

                        output.WriteLine("{0}, media={1}, fallback={2}, elapsed={3} ms",
                            observed, mediaId.HasValue, unavailable, timer.ElapsedMilliseconds);
                        Assert.Equal(started.Surface.Generation, coordinator.Surface.Generation);
                        Assert.Equal(observed, coordinator.Surface.Region?.Observed);
                        Assert.Equal(unavailable, coordinator.Surface.Region?.MediaUnavailable);
                        Assert.Equal(mediaId, coordinator.Surface.MediaId);
                        Assert.Equal(coordinator.Surface.PlaybackOwnership, pool.ActiveOwnership);
                        Assert.Equal(mediaId.HasValue ? 1 : 0, await page.EvaluateExpressionAsync<int>(roots));
                    }
                });
            }
            finally
            {
                File.Delete(homePath);
                File.Delete(globalPath);
                directory.Delete();
            }
        }

        [BrowserContractFact]
        [Trait("Category", "BrowserContract")]
        public async Task PlaylistDecoderFailureReinstallsPinnedWallpaperBeforeAdvancing()
        {
            const string roots = "document.querySelectorAll('#codex-wallpaper-owned-root').length";
            var directory = Directory.CreateTempSubdirectory("Backdrop-playlist-");
            var first = Path.Combine(directory.FullName, "first.png");
            var broken = Path.Combine(directory.FullName, "incomplete.mp4");
            var last = Path.Combine(directory.FullName, "last.png");
            var png = Convert.FromBase64String(RegionSessionBrowserContractTests.PixelPng);
            try
            {
                await File.WriteAllBytesAsync(first, png);
                await File.WriteAllBytesAsync(last, png);
                // A valid ftyp box, but no playable track. Only the page decoder rejects this.
                await File.WriteAllBytesAsync(broken, Convert.FromHexString("000000146674797069736F6D0000000069736F6D"));
                await EdgeBrowserContractHarness.WithPageAndWebSocketEndpointAsync(async (page, uri) =>
                {
                    await page.SetContentAsync(Shell(Home));
                    var fixture = await CreateFixtureAsync(page, uri);
                    var verified = fixture.Discovery.Results.Peek();
                    var settings = RegionSettings(fixture);
                    var third = settings.MediaCatalog[0] with { MediaId = Guid.CreateVersion7(), SourceIdentifier = last };
                    settings = settings with
                    {
                        RegionSwitchingEnabled = false,
                        Profiles = [settings.Profiles[0], settings.Profiles[1], settings.Profiles[2] with { MediaId = third.MediaId }],
                        MediaCatalog =
                        [
                            settings.MediaCatalog[0] with { SourceIdentifier = first },
                            settings.MediaCatalog[1] with
                            {
                                SourceIdentifier = broken,
                                LastKnownKind = MediaKind.Video,
                                LastKnownContentKind = WallpaperContentKind.Video,
                            },
                            third,
                        ],
                    };
                    var registry = new WallpaperSourceProviderRegistry([new LocalFileWallpaperSourceProvider()]);
                    var runtime = fixture.CreateCoordinator(sourceRegistry: registry,
                        injection: new PuppeteerWallpaperSession(), pool: new SingleSlotActiveWallpaperPool());
                    var repository = new WallpaperWorkspaceCoordinatorTests.ControllableSettingsRepository(settings);
                    await using var workspace = new WallpaperWorkspaceCoordinator(repository, runtime, registry);
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    var token = timeout.Token;
                    await workspace.InitializeAsync(cancellationToken: token);
                    var started = await workspace.ApplyAsync(cancellationToken: token);
                    Assert.Equal(RuntimeActivationOutcome.MediaActive, started.Outcome);
                    fixture.ProcessSource.Processes = [fixture.ReviewedProcess];
                    fixture.Discovery.Results.Enqueue(verified);
                    fixture.Discovery.Results.Enqueue(verified);
                    fixture.Discovery.Results.Enqueue(verified);

                    var failed = await workspace.SwitchSavedProfileAsync(settings.Profiles[1].ProfileId, token);
                    Assert.Equal("profile-media-unavailable", failed.Error?.Code);
                    Assert.True(runtime.IsActive);
                    Assert.Equal(started.Surface, runtime.Surface);
                    Assert.Equal(1, await page.EvaluateExpressionAsync<int>(roots));
                    AssertLocked(first);
                    AssertReleased(broken);

                    var next = await workspace.SwitchSavedProfileAsync(settings.Profiles[2].ProfileId, token);
                    Assert.Equal(third.MediaId, next.Surface.MediaId);
                    Assert.Equal(1, await page.EvaluateExpressionAsync<int>(roots));
                    AssertReleased(first);
                    AssertLocked(last);
                    Assert.Equal(1, fixture.Activation.CallCount);
                    Assert.Equal(1, repository.SaveCount);
                    await workspace.RestoreOfficialAsync(token);
                    AssertReleased(last);
                    Assert.Equal(0, await page.EvaluateExpressionAsync<int>(roots));
                });
            }
            finally
            {
                File.Delete(first);
                File.Delete(broken);
                File.Delete(last);
                directory.Delete();
            }
        }

        private static void AssertLocked(string path) =>
            Assert.Throws<IOException>(() => AssertReleased(path));

        private static void AssertReleased(string path)
        {
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
    }
}
