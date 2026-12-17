using System.Threading.Channels;
using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Settings;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

[Collection("Reviewed selector browser contracts")]
public sealed class RegionSessionBrowserContractTests
{
    internal const string PixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task OfficialRegionKeepsObservationAndReloadReinstallsOnlyTheCurrentSurface()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-region-");
        var media = Path.Combine(directory.FullName, "pixel.png");
        await File.WriteAllBytesAsync(media, Convert.FromBase64String(PixelPng));
        try
        {
            await EdgeBrowserContractHarness.WithPageAndWebSocketEndpointAsync(async (page, uri) =>
            {
                const string home = """
                    <!doctype html><body><div id="root">
                      <main data-app-shell-main-surface="default"><div data-app-shell-main-pane="true">
                        <div data-home-ambient-suggestions></div>
                      </div></main>
                    </div></body>
                    """;
                const string conversation = """
                    document.querySelector('[data-app-shell-main-pane]').innerHTML =
                        '<div class="thread-scroll-container"><div data-thread-scroll-footer="true"></div></div>'
                    """;
                const string owned = "document.querySelectorAll('#codex-wallpaper-owned-root').length";
                await page.SetContentAsync(home);
                var target = await EdgeBrowserContractHarness.DescribeTargetAsync(page);
                var endpoint = EdgeBrowserContractHarness.Endpoint(
                    page.Browser, uri, (target, CdpTargetClassification.CodexPage));
                var observations = Channel.CreateUnbounded<SemanticRegion>();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var token = timeout.Token;
                var options = new WallpaperInjectionOptions(
                    17, media, new FileInfo(media).Length, WallpaperMediaKind.Image);
                await using var session = new PuppeteerWallpaperSession();
                IRegionWallpaperSession regions = session;
                var initial = await regions.StartObservingAsync(
                    endpoint, 17, region => observations.Writer.TryWrite(region), token);
                Assert.Equal(SemanticRegion.Home, initial);
                Assert.True(session.IsActive);
                Assert.True(session.Capabilities.Regions.IsAvailable);
                Assert.Equal(0, await page.EvaluateExpressionAsync<int>(owned));
                Assert.Equal(initial, await regions.ApplySurfaceAsync(initial, options, token));
                Assert.Equal(1, await page.EvaluateExpressionAsync<int>(owned));

                // Replace the document while preserving the reviewed target. Re-establish
                // ownership even if the observed region stayed unchanged.
                await page.ReloadAsync();
                await page.SetContentAsync(home);
                Assert.Equal(initial, await observations.Reader.ReadAsync(token));
                Assert.True(regions.RequiresSurfaceRefresh);
                Assert.Equal(initial, await regions.ApplySurfaceAsync(initial, options, token));
                Assert.False(regions.RequiresSurfaceRefresh);
                Assert.Equal(1, await page.EvaluateExpressionAsync<int>(owned));
                Assert.False(observations.Reader.TryRead(out _));

                await page.EvaluateExpressionAsync(conversation);
                Assert.Equal(SemanticRegion.Conversation, await observations.Reader.ReadAsync(token));
                Assert.Equal(SemanticRegion.Conversation,
                    await regions.ClearSurfaceAsync(17, SemanticRegion.Conversation, token));
                Assert.Equal(0, await page.EvaluateExpressionAsync<int>(owned));
                Assert.True(session.IsActive);

                // A transient loader is not a new Global page. Sticky capabilities
                // from the last healthy sample must not authorize an upload here.
                await page.SetContentAsync("<!doctype html><body><div id='root'></div></body>");
                using (var waiting = new CancellationTokenSource(TimeSpan.FromMilliseconds(350)))
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(
                        () => regions.ApplySurfaceAsync(SemanticRegion.Global, options, waiting.Token));
                }
                Assert.Equal(0, await page.EvaluateExpressionAsync<int>(owned));
                Assert.False(observations.Reader.TryRead(out _));
                Assert.True(session.Capabilities.Regions.IsAvailable);

                // An upload prepared for the previous route must not reach the new one.
                await page.SetContentAsync(home);
                Assert.Equal(SemanticRegion.Home,
                    await regions.ApplySurfaceAsync(SemanticRegion.Conversation, options, token));
                Assert.Equal(0, await page.EvaluateExpressionAsync<int>(owned));
                Assert.Equal(SemanticRegion.Home, await observations.Reader.ReadAsync(token));
                Assert.Equal(initial, await regions.ApplySurfaceAsync(initial, options, token));
                Assert.Equal(1, await page.EvaluateExpressionAsync<int>(owned));
                await Assert.ThrowsAsync<WallpaperInjectionException>(
                    () => regions.ClearSurfaceAsync(16, initial, token));
                Assert.Equal(1, await page.EvaluateExpressionAsync<int>(owned));

                await session.StopAsync(token);
                Assert.False(session.IsActive);
                Assert.Equal(0, await page.EvaluateExpressionAsync<int>(owned));
                Assert.Equal(0, session.Generation);
            });
        }
        finally
        {
            File.Delete(media);
            directory.Delete();
        }
    }
}
