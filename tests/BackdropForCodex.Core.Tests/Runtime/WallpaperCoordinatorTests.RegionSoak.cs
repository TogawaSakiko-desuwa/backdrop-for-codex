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
                    const string state = "globalThis.__codexWallpaperOwnedState_v1";
                    const string checkGraph = """
                        expected => document.querySelectorAll("#codex-wallpaper-owned-root").length === expected &&
                          document.querySelectorAll("#codex-wallpaper-owned-root :is(img,video)").length === expected &&
                          globalThis.activeUrls.size === expected
                        """;
                    var devTools = await page.CreateCDPSessionAsync();
                    await devTools.SendAsync("Emulation.setEmulatedMedia", new
                    {
                        features = new[] { new { name = "prefers-reduced-motion", value = "no-preference" } },
                    });
                    await File.WriteAllBytesAsync(video, await BrowserMediaFixture.RecordVideoAsync(page), token);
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
                    var reloads = 0;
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

                        await NavigateAsync(conversation, SemanticRegion.Conversation, null);
                        await NavigateAsync("", SemanticRegion.Global, png);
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
                        await page.SetContentAsync(Shell(Home));
                        await ObserveInputsAsync(page);
                        await page.EvaluateExpressionAsync("""
                            (() => {
                              const live = globalThis.activeUrls = new Set();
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
                        await page.EvaluateFunctionAsync("html => document.getElementById('pane').innerHTML = html", markup);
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
