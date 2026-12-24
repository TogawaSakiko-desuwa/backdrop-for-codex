using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Tests.Infrastructure;
using PuppeteerSharp;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

public sealed partial class ReviewedSelectorBrowserContractTests
{
    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task ModuleClasses_LocalWallpaperFollowsTableAndPreviewChangesAcrossDowngrades()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, """
                <html><head><style>.rounded-lg { background: rgb(41, 42, 43); }</style></head>
                <body><div id="root">
                  <main>
                    <div data-response-annotation-conversation data-response-annotation-target id="card">
                      <div class="_tableContainer_a _tableWideBlock_a">
                        <div class="_tableScroller_a"><div class="_tableWrapper_a">
                          <table class="other _table_a"></table>
                        </div></div>
                      </div>
                    </div>
                  </main>
                  <aside role="tabpanel" data-app-shell-tab-panel-controller="right">
                    <div>
                      <section class="relative rounded-lg bg-token-main-surface-primary">
                        <article class="prefix_markdownContent_a"></article>
                      </section>
                    </div>
                  </aside>
                </div></body></html>
                """);
            var path = Path.Combine(Path.GetTempPath(), $"backdrop-modules-{Guid.NewGuid():N}.png");
            try
            {
                var image = Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
                await File.WriteAllBytesAsync(path, image);
                var options = new WallpaperInjectionOptions(Generation, path, image.Length, WallpaperMediaKind.Image);
                await using var input = await page.EvaluateExpressionHandleAsync(
                    InjectionScriptBuilder.BuildInstall(options));
                await Assert.IsAssignableFrom<IElementHandle>(input).UploadFileAsync(false, path);
                await page.EvaluateExpressionAsync(InjectionScriptBuilder.BuildActivateMedia(Generation));

                const string Wide = "getComputedStyle(document.querySelector('#card'), '::before').backdropFilter !== 'none'";
                const string Preview = "getComputedStyle(document.querySelector('section')).backgroundColor";
                const string Indexed = """
                    (() => {
                      const style = document.getElementById('codex-wallpaper-owned-style');
                      const css = Array.from(style.sheet.cssRules, r => r.cssText).join(" ");
                      return css.includes("._tableContainer_a") && !css.includes('[class^="_tableContainer_"]') &&
                        !css.includes('[class^="_markdownContent_"]');
                    })()
                    """;
                Assert.True(await page.EvaluateExpressionAsync<bool>(Wide));
                Assert.Equal(NativeBackground, await page.EvaluateExpressionAsync<string>(Preview));
                Assert.True(await page.EvaluateExpressionAsync<bool>(Indexed));

                await page.EvaluateExpressionAsync("""
                    document.querySelector('table').className = 'prefix_table_a';
                    document.querySelector('article').className = 'first _markdownContent_b';
                    """);
                Assert.False(await page.EvaluateExpressionAsync<bool>(Wide));
                Assert.Equal(TransparentBackground, await page.EvaluateExpressionAsync<string>(Preview));

                Assert.True(await page.EvaluateExpressionAsync<bool>(
                    InjectionScriptBuilder.BuildCapabilityDowngrade(
                        Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: true))));
                await page.EvaluateExpressionAsync("""
                    document.querySelector('table').outerHTML = '<table class="_table_b"></table>';
                    document.querySelector('article').className = '';
                    """);
                Assert.True(await page.EvaluateExpressionAsync<bool>(Wide));
                Assert.Equal(NativeBackground, await page.EvaluateExpressionAsync<string>(Preview));
                Assert.True(await page.EvaluateExpressionAsync<bool>(Indexed));

                Assert.True(await page.EvaluateExpressionAsync<bool>(
                    InjectionScriptBuilder.BuildCapabilityDowngrade(
                        Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: false))));
                await page.EvaluateExpressionAsync("document.querySelector('table').className = '_table_c'");
                Assert.False(await page.EvaluateExpressionAsync<bool>(Wide));
                Assert.True(await page.EvaluateExpressionAsync<bool>(
                    "!globalThis.__codexWallpaperOwnedState_v1.stopModuleIndex"));
                Assert.True(await page.EvaluateExpressionAsync<bool>(
                    InjectionScriptBuilder.BuildCleanup(Generation)));
            }
            finally
            {
                File.Delete(path);
            }
        });
    }
}
