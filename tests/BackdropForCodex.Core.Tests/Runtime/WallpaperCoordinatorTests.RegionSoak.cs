using System.Diagnostics;
using System.Globalization;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;
using BackdropForCodex.Core.Tests.Infrastructure;
using BackdropForCodex.Core.Tests.Injection;
using Xunit;

namespace BackdropForCodex.Core.Tests.Runtime;

public sealed partial class WallpaperCoordinatorTests
{
    public sealed partial class RegionBrowserContracts
    {
        // Measure on a disposable browser only. A single source file can be opened by the
        // player and Chromium at once, so check the actual lock as well as pool ownership.
        [IntegrationFact("BACKDROP_FOR_CODEX_RUN_PAGE_SOAK")]
        [Trait("Category", "Integration")]
        public async Task PageSwitchingKeepsOnePlayerAndReleasesEverySurfaceDuringSoak()
        {
            var minutes = int.Parse(
                Environment.GetEnvironmentVariable("BACKDROP_FOR_CODEX_PAGE_SOAK_MINUTES") ?? "30",
                CultureInfo.InvariantCulture);
            Assert.InRange(minutes, 1, 360);
            var duration = TimeSpan.FromMinutes(minutes);
            using var deadline = new CancellationTokenSource(duration + TimeSpan.FromMinutes(2));
            var token = deadline.Token;
            var directory = Directory.CreateTempSubdirectory("Backdrop-page-soak-");
            var png = Path.Combine(directory.FullName, "global.png");
            var video = Path.Combine(directory.FullName, "home.webm");
            try
            {
                await File.WriteAllBytesAsync(png, Convert.FromBase64String(RegionSessionBrowserContractTests.PixelPng), token);
                await EdgeBrowserContractHarness.WithPageAndWebSocketEndpointAsync(async (page, uri) =>
                {
                    const string conversation = """
                        <div class="thread-scroll-container"><div data-thread-scroll-footer="true"></div></div>
                        """;
                    const string sharedConversation = """
                        <div role="region"><div><div data-thread-composer-backdrop><div data-codex-composer-root></div></div></div></div>
                        """;
                    const string state = "globalThis.__codexWallpaperOwnedState_v1";
                    const string checkGraph = """
                        expected => document.querySelectorAll("#codex-wallpaper-owned-root").length === expected &&
                          document.querySelectorAll("#codex-wallpaper-owned-root :is(img,video)").length === expected &&
                          globalThis.activeUrls.size === expected &&
                          getComputedStyle(document.getElementById("canvas"), "::before").backgroundColor ===
                            (expected ? "rgba(0, 0, 0, 0)" : "rgb(41, 42, 43)")
                        """;
                    var devTools = await page.CreateCDPSessionAsync();
                    await devTools.SendAsync("Emulation.setEmulatedMedia", new
                    {
                        features = new[] { new { name = "prefers-reduced-motion", value = "no-preference" } },
                    });
                    await File.WriteAllBytesAsync(video, await BrowserMediaFixture.RecordVideoAsync(page), token);
                    var reloads = 0;
                    await LoadHomeAsync();
                    var fixture = await CreateFixtureAsync(page, uri);
                    var settings = RegionSettings(fixture);
                    settings = settings with
                    {
                        MediaCatalog =
                        [
                            settings.MediaCatalog[0] with { SourceIdentifier = png },
                            settings.MediaCatalog[1] with
                            {
                                SourceIdentifier = video, LastKnownKind = MediaKind.Video,
                                LastKnownContentKind = WallpaperContentKind.Video,
                            },
                        ],
                    };

                    var pool = new SingleSlotActiveWallpaperPool();
                    await using var coordinator = fixture.CreateCoordinator(
                        sourceRegistry: new WallpaperSourceProviderRegistry([new LocalFileWallpaperSourceProvider()]),
                        injection: new PuppeteerWallpaperSession(), pool: pool);
                    var started = await fixture.ActivateAsync(coordinator, settings).WaitAsync(token);
                    Assert.Equal(RuntimeActivationOutcome.MediaActive, started.Outcome);
                    var durations = new List<long>();
                    using var process = Process.GetCurrentProcess();
                    var clock = Stopwatch.StartNew();
                    var cycles = 0;
                    var checkedLongDocument = false;
                    await ReportResourcesAsync(afterCollection: true);
                    do
                    {
                        await BrowserMediaFixture.WaitUntilAsync(page, $"{state}?.media.currentTime > 0");
                        // Keep one document alive throughout the middle half. A reload
                        // otherwise masks detached players, listeners or object URLs.
                        var sameDocument = clock.Elapsed >= duration / 4 && clock.Elapsed < duration * .75;
                        if (!checkedLongDocument && clock.Elapsed >= duration * .75)
                        {
                            await AssertInputsReleasedAsync(page);
                            Assert.True(await page.EvaluateExpressionAsync<bool>(
                                "oldChecks.length > 0 && oldChecks.every(ref => !ref.deref())"));
                            await ReportResourcesAsync(afterCollection: true);
                            checkedLongDocument = true;
                        }

                        if (cycles == 0 || (cycles % 10 == 0 && !sameDocument))
                        {
                            await coordinator.SetPausedAsync(true, token);
                            await page.ReloadAsync();
                            await LoadHomeAsync();
                            await BrowserMediaFixture.WaitUntilAsync(page, $"{state}?.hostPaused && {state}.media.paused");
                            Assert.True(coordinator.IsPaused);
                            await coordinator.SetPausedAsync(false, token);
                            reloads++;
                        }

                        if (cycles % 50 == 0)
                        {
                            // Hold the same player beyond its abandonment timeout, through
                            // many short video loops. Re-installing a player would lose progress.
                            await page.EvaluateExpressionAsync($"globalThis.originalPlayer = {state}.media");
                            await Task.Delay(InjectionScriptBuilder.LeaseTimeout + TimeSpan.FromSeconds(2), token);
                            Assert.True(await page.EvaluateExpressionAsync<bool>(
                                $"{state}?.media === originalPlayer && !originalPlayer.paused"));
                            await page.EvaluateExpressionAsync("delete globalThis.originalPlayer");
                        }

                        await NavigateAsync(cycles % 2 == 0 ? sharedConversation : conversation, SemanticRegion.Conversation, null);
                        await NavigateAsync("", SemanticRegion.Global, png);
                        if (cycles % 10 == 0)
                        {
                            // A response can mount before its composer. Exercise the
                            // lazy class index and scope boundaries on the live image.
                            Assert.True(await page.EvaluateExpressionAsync<bool>("""
                                (async () => {
                                  const pane = document.getElementById("pane");
                                  pane.innerHTML = '<div data-response-annotation-conversation data-response-annotation-target>' +
                                    '<div data-markdown-table="true" data-wide-block><div class="_TableScroller_lazy">' +
                                    '<div class="_TableWrapper_lazy"><table class="_Table_lazy"></table></div></div></div></div>';
                                  await Promise.resolve();
                                  const card = pane.firstElementChild;
                                  const wide = () => getComputedStyle(card, "::before").backdropFilter !== "none";
                                  if (!wide()) return false;
                                  pane.setAttribute("role", "tabpanel");
                                  const protectedPane = !wide();
                                  pane.removeAttribute("role");
                                  return protectedPane && wide();
                                })()
                                """));
                        }

                        await NavigateAsync(Home, SemanticRegion.Home, video);
                        cycles++;
                        if (cycles % 100 == 0)
                        {
                            await ReportResourcesAsync();
                        }
                    }
                    while (clock.Elapsed < duration);

                    await coordinator.RestoreOfficialAsync(fixture.NextRevision(), token);
                    Assert.False(coordinator.IsActive);
                    Assert.True(await page.EvaluateFunctionAsync<bool>(checkGraph, 0));
                    AssertReleased(png);
                    AssertReleased(video);
                    Assert.Null(pool.ActiveLease);
                    Assert.Equal(1, fixture.Activation.CallCount);
                    Assert.Equal(1, fixture.Discovery.CallCount);
                    await ReportResourcesAsync();
                    await ReportResourcesAsync(afterCollection: true);
                    durations.Sort();
                    output.WriteLine("switches={0} reloads={1} elapsed={2} p50Ms={3} p95Ms={4} maxMs={5}",
                        durations.Count, reloads, clock.Elapsed, durations[durations.Count / 2],
                        durations[(durations.Count - 1) * 95 / 100], durations[^1]);
                    await devTools.DetachAsync();

                    async Task LoadHomeAsync()
                    {
                        // Alternate an unmarked backing and an untyped main with
                        // a wrapped backing. Both need a new measured rule on
                        // every generation, including after document replacement.
                        var workspace = reloads % 2 == 0
                            ? $$"""
                                <div id="canvas" aria-hidden="true"></div>
                                <main data-app-shell-main-surface="default" style="height:90vh">
                                  <div data-app-shell-main-pane="true" id="pane">{{Home}}</div>
                                </main>
                                """
                            : $$"""
                                <div data-app-shell-workspace="true">
                                  <div data-app-shell-page-surface="true">
                                    <section style="display:contents">
                                      <div id="canvas" aria-hidden="true" data-app-shell-surface-backing="true"></div>
                                    </section>
                                    <header data-app-shell-titlebar="true" data-app-shell-application-menu-bar></header>
                                    <main style="height:90vh">
                                      <div data-app-shell-main-pane="true" data-app-shell-focus-area="main">
                                        <div data-app-shell-active-page="true" id="pane">{{Home}}</div>
                                      </div>
                                    </main>
                                  </div>
                                </div>
                                """;
                        await page.SetContentAsync($$"""
                            <!doctype html><style>
                              #canvas { position: absolute; inset: 0; pointer-events: none; }
                              #canvas::before { content: ""; position: absolute; inset: 0; background: rgb(41 42 43); }
                            </style><body><div id="root"><div style="position:relative">
                              {{workspace}}
                            </div></div></body>
                            """);
                        await ObserveInputsAsync(page);
                        await page.EvaluateExpressionAsync("""
                            (() => {
                              const live = globalThis.activeUrls = new Set();
                              globalThis.oldChecks = [];
                              const create = URL.createObjectURL.bind(URL);
                              const revoke = URL.revokeObjectURL.bind(URL);
                              URL.createObjectURL = value => {
                                const url = create(value);
                                live.add(url);
                                return url;
                              };
                              URL.revokeObjectURL = url => { live.delete(url); revoke(url); };
                            })()
                            """);
                    }

                    async Task NavigateAsync(string markup, SemanticRegion expected, string? locked)
                    {
                        var start = Stopwatch.GetTimestamp();
                        await page.EvaluateFunctionAsync("""
                            html => {
                              const state = globalThis.__codexWallpaperOwnedState_v1;
                              for (const check of [state?.refreshWorkspace, state?.stopModuleIndex]) {
                                if (check && oldChecks.length < 16) oldChecks.push(new WeakRef(check));
                              }
                              document.getElementById("pane").innerHTML = html;
                            }
                            """, markup);
                        using var change = CancellationTokenSource.CreateLinkedTokenSource(token);
                        change.CancelAfter(TimeSpan.FromSeconds(30));
                        while (coordinator.Surface.Region is { } region && region.Observed != expected)
                        {
                            await Task.Delay(50, change.Token);
                        }

                        durations.Add((long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        Assert.True(coordinator.IsActive);
                        Assert.Equal(started.Surface.Generation, coordinator.Surface.Generation);
                        Assert.Equal(expected, coordinator.Surface.Region?.Applied);
                        Assert.False(coordinator.Surface.Region?.MediaUnavailable);
                        Assert.Equal(coordinator.Surface.PlaybackOwnership, pool.ActiveOwnership);
                        Assert.Equal(locked is not null, pool.ActiveLease is not null);
                        if (locked is not null)
                        {
                            await BrowserMediaFixture.WaitUntilAsync(page, $"{state}?.mediaReady");
                        }

                        Assert.True(await page.EvaluateFunctionAsync<bool>(checkGraph, locked is null ? 0 : 1));
                        if (locked == png) AssertLocked(png); else AssertReleased(png);
                        if (locked == video) AssertLocked(video); else AssertReleased(video);
                    }

                    async Task ReportResourcesAsync(bool afterCollection = false)
                    {
                        if (afterCollection)
                        {
                            // Only at the boundaries of this disposable page test. Distinguish
                            // collectible objects from listeners and documents still retained.
                            await devTools.SendAsync("HeapProfiler.collectGarbage");
                        }

                        var metrics = await page.MetricsAsync();
                        metrics.TryGetValue("JSHeapUsedSize", out var heap);
                        metrics.TryGetValue("Nodes", out var nodes);
                        metrics.TryGetValue("JSEventListeners", out var listeners);
                        metrics.TryGetValue("Documents", out var documents);
                        process.Refresh();
                        output.WriteLine("cycles={0} seconds={1:F1} managed={2} private={3} handles={4} cpuSeconds={5:F1} " +
                            "pageHeap={6} nodes={7} listeners={8} documents={9} reloads={10} collected={11}",
                            cycles, clock.Elapsed.TotalSeconds, GC.GetTotalMemory(false),
                            process.PrivateMemorySize64, process.HandleCount, process.TotalProcessorTime.TotalSeconds,
                            heap, nodes, listeners, documents, reloads, afterCollection);
                    }
                });
            }
            finally
            {
                File.Delete(video);
                File.Delete(png);
                directory.Delete();
            }
        }
    }
}
