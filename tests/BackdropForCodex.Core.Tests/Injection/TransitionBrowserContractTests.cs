using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Settings;
using BackdropForCodex.Core.Tests.Infrastructure;
using PuppeteerSharp;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

[Collection("Reviewed selector browser contracts")]
public sealed class TransitionBrowserContractTests
{
    private const string Home = """
        <!doctype html><body><div id="root">
          <main data-app-shell-main-surface="default"><div data-app-shell-main-pane="true">
            <div data-home-ambient-suggestions></div>
          </div></main>
        </div></body>
        """;
    private const string CanvasCount = "document.querySelectorAll('#codex-wallpaper-owned-root > canvas').length";

    private static async Task SetMotionPreferenceAsync(IPage page, ICDPSession motion, bool reduce)
    {
        // Exercise the browser's real media query independently of the Windows runner's settings.
        await motion.SendAsync("Emulation.setEmulatedMedia", new
        {
            features = new[] { new { name = "prefers-reduced-motion", value = reduce ? "reduce" : "no-preference" } },
        });
        Assert.Equal(reduce, await page.EvaluateExpressionAsync<bool>(
            "matchMedia('(prefers-reduced-motion: reduce)').matches"));
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task RevalidatedPlaylistSwitchReleasesOldVideoAndHonorsMotionPolicy()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-transition-");
        var image = Path.Combine(directory.FullName, "pixel.png");
        var video = Path.Combine(directory.FullName, "video.webm");
        try
        {
            await File.WriteAllBytesAsync(image, Convert.FromBase64String(RegionSessionBrowserContractTests.PixelPng));
            await EdgeBrowserContractHarness.WithPageAndWebSocketEndpointAsync(async (page, uri) =>
            {
                await page.SetContentAsync(Home);
                var motion = await page.CreateCDPSessionAsync();
                await SetMotionPreferenceAsync(page, motion, reduce: false);
                await File.WriteAllBytesAsync(video, await BrowserMediaFixture.RecordVideoAsync(page));
                var target = await EdgeBrowserContractHarness.DescribeTargetAsync(page);
                var verified = EdgeBrowserContractHarness.Endpoint(
                    page.Browser, uri, (target, CdpTargetClassification.CodexPage));
                var refreshed = new VerifiedCdpEndpoint(verified.Candidate, verified.Browser,
                    uri, verified.Targets, verified.Identity);

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var token = timeout.Token;
                await using var session = new PuppeteerWallpaperSession
                {
                    Transition = new(WallpaperTransitionMode.Crossfade, 1500),
                };
                WallpaperInjectionOptions Image(long generation) =>
                    new(generation, image, new FileInfo(image).Length, WallpaperMediaKind.Image);
                await session.ApplyAsync(verified, Image(1), token);
                Assert.Equal(0, await page.EvaluateExpressionAsync<int>(CanvasCount));
                await session.ApplyAsync(refreshed,
                    new(2, video, new FileInfo(video).Length, WallpaperMediaKind.Video), token);
                Assert.Equal(1, await page.EvaluateExpressionAsync<int>(CanvasCount));
                Assert.True(await page.EvaluateExpressionAsync<bool>("""
                    (() => {
                      const root = document.querySelector('#codex-wallpaper-owned-root');
                      window.oldVideo = root.querySelector('video');
                      return oldVideo.muted && !root.querySelector('img') &&
                        root.querySelector('canvas').getAnimations()[0].effect.getTiming().duration === 1500;
                    })()
                    """));
                await session.SetPausedAsync(true, token);
                Assert.Equal(0, await page.EvaluateExpressionAsync<int>(CanvasCount));
                await session.SetPausedAsync(false, token);
                session.Transition = new(WallpaperTransitionMode.Fade, 1300);
                await session.ApplyAsync(verified, Image(3), token);
                Assert.True(await page.EvaluateExpressionAsync<bool>("""
                    (() => {
                      const root = document.querySelector('#codex-wallpaper-owned-root');
                      const frame = root.querySelector('canvas');
                      return oldVideo.paused && !oldVideo.isConnected && !oldVideo.hasAttribute('src') &&
                        frame?.width === 32 && frame.height === 32 &&
                        root.querySelector('img').getAnimations()[0].effect.getKeyframes()[1].opacity === '0';
                    })()
                    """));
                await BrowserMediaFixture.WaitUntilAsync(page, CanvasCount + " === 0");
                Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildHeartbeat(3)));
                await SetMotionPreferenceAsync(page, motion, reduce: true);
                await session.ApplyAsync(verified, Image(4), token);
                Assert.Equal(0, await page.EvaluateExpressionAsync<int>(CanvasCount));
                await session.StopAsync(token);
                Assert.False(await page.EvaluateExpressionAsync<bool>(
                    "!!document.getElementById('codex-wallpaper-owned-root')"));
            });
        }
        finally
        {
            File.Delete(image);
            File.Delete(video);
            directory.Delete();
        }
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task PageSwitchRetainsOnlyTheStillUntilNextInstallAndClearsToOfficial()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-transition-");
        var image = Path.Combine(directory.FullName, "pixel.png");
        try
        {
            await File.WriteAllBytesAsync(image, Convert.FromBase64String(RegionSessionBrowserContractTests.PixelPng));
            await EdgeBrowserContractHarness.WithPageAndWebSocketEndpointAsync(async (page, uri) =>
            {
                await page.SetContentAsync(Home);
                var motion = await page.CreateCDPSessionAsync();
                await SetMotionPreferenceAsync(page, motion, reduce: false);
                var target = await EdgeBrowserContractHarness.DescribeTargetAsync(page);
                var verified = EdgeBrowserContractHarness.Endpoint(
                    page.Browser, uri, (target, CdpTargetClassification.CodexPage));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var token = timeout.Token;
                var options = new WallpaperInjectionOptions(15, image, new FileInfo(image).Length, WallpaperMediaKind.Image);
                await using var session = new PuppeteerWallpaperSession
                {
                    Transition = new(WallpaperTransitionMode.Crossfade, 1200),
                };
                IRegionWallpaperSession regions = session;
                var initial = await regions.StartObservingAsync(verified, 15, _ => { }, token);
                Assert.Equal(SemanticRegion.Home, initial);
                await regions.ApplySurfaceAsync(initial, options, token);
                await page.EvaluateExpressionAsync("""
                    document.querySelector('[data-app-shell-main-pane]').innerHTML =
                        '<div class="thread-scroll-container"><div data-thread-scroll-footer="true"></div></div>'
                    """);
                const SemanticRegion next = SemanticRegion.Conversation;
                Assert.Equal(next, await regions.FreezeSurfaceAsync(15, next, token));
                Assert.Equal(1, await page.EvaluateExpressionAsync<int>(CanvasCount));
                Assert.True(await page.EvaluateExpressionAsync<bool>("""
                    !document.querySelector('#codex-wallpaper-owned-root > :is(video,img)') &&
                    !globalThis.__codexWallpaperOwnedState_v1.blobUrl
                    """));
                Assert.Equal(next, await regions.ApplySurfaceAsync(next, options, token));
                Assert.Equal(1, await page.EvaluateExpressionAsync<int>(CanvasCount));
                Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildHeartbeat(15)));
                await regions.ClearSurfaceAsync(15, next, token);
                Assert.False(await page.EvaluateExpressionAsync<bool>(
                    "!!document.getElementById('codex-wallpaper-owned-root')"));
            });
        }
        finally
        {
            File.Delete(image);
            directory.Delete();
        }
    }
}
