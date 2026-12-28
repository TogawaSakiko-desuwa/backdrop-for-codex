using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Settings;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

public sealed partial class ReviewedSelectorBrowserContractTests
{
    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task ComposerInheritsManualGlassWithoutStylingControlsOrOtherSurfaces()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, $$"""
                <html class="electron-dark"><head>{{NativeStyles}}</head><body>
                  <aside data-fixture-id="shared"></aside>
                  <main>
                    <div data-codex-composer-root data-fixture-id="composer">
                      <textarea data-fixture-id="input"></textarea>
                      <button data-fixture-id="send">Send</button>
                    </div>
                    <textarea data-codex-composer-root data-fixture-id="textarea"></textarea>
                    <div contenteditable="true" data-codex-composer-root data-fixture-id="editor"></div>
                    <pre><code><div data-codex-composer-root data-fixture-id="code"></div></code></pre>
                    <div role="dialog"><div data-codex-composer-root data-fixture-id="dialog"></div></div>
                    <div popover><div data-codex-composer-root data-fixture-id="popup"></div></div>
                    <aside><div data-codex-composer-root data-fixture-id="side"></div></aside>
                    <div data-app-shell-active-page="false">
                      <div data-codex-composer-root data-fixture-id="inactive"></div>
                    </div>
                  </main>
                </body></html>
                """);
            var options = new WallpaperInjectionOptions(Generation, @"C:\Wallpapers\wallpaper.png", 1234,
                WallpaperMediaKind.Image, glass: new(opacity: .73, blurPixels: 11));
            await AddOwnedStyleAsync(page, InjectionInstallScriptModule.BuildStyleSheet(options,
                PresentationContractCatalog.CreateFullySupportedCapabilities()), initializeOwnership: true);
            string[] themes = ["electron-dark", "electron-light"];
            foreach (var theme in themes)
            {
                await page.EvaluateFunctionAsync("theme => document.documentElement.className = theme", theme);
                var snapshots = await ReadSnapshotsAsync(page);
                AssertGlass(snapshots, "composer");
                Assert.Equal(snapshots["shared"].BackgroundColor, snapshots["composer"].BackgroundColor);
                Assert.Contains("blur(11px)", snapshots["composer"].BackdropFilter, StringComparison.Ordinal);
                AssertNative(snapshots, "input", "send", "textarea", "editor", "code", "dialog", "popup", "side", "inactive");
            }

            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCapabilityDowngrade(
                Generation, CreateCapabilities(glassAvailable: true, advancedAvailable: false))));
            AssertNative(await ReadSnapshotsAsync(page), "composer");
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task WideTablesUseTheSameConversationGlassAsRegularReplies()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, AdvancedFixture);
            var appearance = new WallpaperAppearance { Conversation = new(.52, 18) };
            var options = new WallpaperInjectionOptions(Generation, @"C:\Wallpapers\wallpaper.png", 1234,
                WallpaperMediaKind.Image, glass: new(opacity: .66, blurPixels: 16, appearance: appearance));
            await AddOwnedStyleAsync(page, InjectionInstallScriptModule.BuildStyleSheet(options,
                PresentationContractCatalog.CreateFullySupportedCapabilities()));
            var snapshots = await ReadSnapshotsAsync(page);
            var regular = snapshots["codex-current-regular-assistant"];
            Assert.Contains("0.52", regular.BackgroundColor, StringComparison.Ordinal);
            Assert.Contains("blur(18px)", regular.BackdropFilter, StringComparison.Ordinal);
            string[] messages = ["wide-fallback-assistant", "codex-current-wide-table-message", "wide-annotated-assistant-rtl"];
            foreach (var id in messages)
            {
                AssertClear(snapshots, id);
                Assert.Equal(regular.BackgroundColor, snapshots[id].BeforeBackgroundColor);
                Assert.Equal(regular.BackdropFilter, snapshots[id].BeforeBackdropFilter);
            }
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task AppearanceReadsOnlyOwnedFramesAndKeepsIndependentGlassAcrossThemes()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, """
                <html class="electron-dark"><body>
                  <aside class="app-shell-left-panel"></aside>
                  <main><div data-user-message-bubble="true"></div>
                  <div data-codex-composer-root><textarea></textarea></div></main>
                  <div role="dialog"></div>
                </body></html>
                """);
            var appearance = new WallpaperAppearance
            {
                Sidebar = new(.22, 7),
                Composer = new(.86, 23),
                Conversation = new(.47, 12),
                LightTint = 0xabcdef,
                DarkTint = 0x123456,
            };
            var script = InjectionScriptBuilder.BuildInstall(
                new WallpaperInjectionOptions(Generation, @"C:\Wallpapers\wallpaper.png", 1234,
                    WallpaperMediaKind.Image, glass: new(appearance: appearance, automaticReadability: true)),
                PresentationContractCatalog.CreateFullySupportedCapabilities());
            await AddOwnedStyleAsync(page, InjectionScriptPayloadTestHelper.ExtractStyleSheet(script));
            var actual = await page.EvaluateExpressionAsync<string[]>($$"""
                (async () => {
                    const style = document.querySelector("style[data-codex-wallpaper-owner]");
                    const root = document.createElement("div");
                    const media = new Image();
                    const frame = document.createElement("canvas");
                    frame.width = frame.height = 4;
                    const ctx = frame.getContext("2d");
                    ctx.fillStyle = "#fff";
                    ctx.fillRect(0, 0, 4, 4);
                    const blobUrl = URL.createObjectURL(await new Promise(done => frame.toBlob(done)));
                    media.src = blobUrl;
                    await media.decode();
                    const sample = {{InjectionTemplateResources.ReadabilityScript}};
                    const prop = name => getComputedStyle(document.documentElement)
                        .getPropertyValue("--codex-wallpaper-" + name).trim();
                    sample({style, root, media, blobUrl});
                    const untouched = prop("blur");
                    root.append(media);
                    document.body.append(root);
                    sample({style, root, media, blobUrl});
                    URL.revokeObjectURL(blobUrl);
                    const css = selector => getComputedStyle(document.querySelector(selector));
                    const result = [untouched, prop("blur"), prop("auto-dark"), prop("auto-light"),
                        css("aside").backdropFilter, css("[data-user-message-bubble]").backdropFilter,
                        css("[data-codex-composer-root]").backdropFilter, css("textarea").backdropFilter,
                        css("[role=dialog]").backdropFilter, prop("overlay"), css("aside").backgroundColor];
                    document.documentElement.className = "electron-light";
                    return [...result, prop("overlay"), css("aside").backgroundColor];
                })()
                """);
            Assert.Equal("20px", actual[0]);
            Assert.Equal("4px", actual[1]);
            Assert.Equal("0.56", actual[2]);
            Assert.Equal("0.08", actual[3]);
            Assert.Contains("blur(7px)", actual[4], StringComparison.Ordinal);
            Assert.Contains("blur(12px)", actual[5], StringComparison.Ordinal);
            Assert.Contains("blur(23px)", actual[6], StringComparison.Ordinal);
            Assert.Equal("none", actual[7]);
            Assert.Contains("blur(4px)", actual[8], StringComparison.Ordinal);
            Assert.Contains("18 52 86", actual[9], StringComparison.Ordinal);
            Assert.Contains("171 205 239", actual[11], StringComparison.Ordinal);
            Assert.NotEqual(actual[10], actual[12]);
            Assert.Contains("0.22", actual[10], StringComparison.Ordinal);
        });
    }
}
