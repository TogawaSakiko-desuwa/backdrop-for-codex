using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Tests.Infrastructure;
using PuppeteerSharp;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

public sealed partial class ReviewedSelectorBrowserContractTests
{
    // Reduced 26.1218 shell. The title bar and the backing now sit beside the
    // main branch. The footer is absolutely positioned without an .absolute class.
    private const string SharedWorkspace = """
        <html class="electron-dark"><head><style>
          body { margin: 0; }
          html, body, #root, #root > div, #frame, #workspace, main, main > div, #viewport,
          [data-app-shell-focus-area="main"], #route, #scroller { height: 100%; }
          #frame { background: linear-gradient(black, #333); }
          #workspace { display: flex; position: relative; }
          #sidebar { width: 22%; }
          #shared, #page { display: contents; }
          #branch { flex: 1; }
          #plate { position: absolute; inset: 0 0 0 22%; pointer-events: none; isolation: isolate; }
          #plate::before, #plate::after { content: ""; position: absolute; inset: 0; border-radius: 12px; }
          #plate::before { z-index: -1; background: rgb(41 42 43); }
          #plate::after { z-index: 45; border: 1px solid gray; }
          #titlebar { position: fixed; height: 40px; }
          #scroller { position: relative; }
          #dock { position: absolute; inset: auto 0 0; height: 90px; pointer-events: none; }
          #dock::before, #dock::after { content: ""; position: absolute; inset: auto 16px 0; height: 16px; }
          #dock::before { bottom: 16px; height: 59px; background: linear-gradient(transparent, #333); }
          #dock::after, #input, #card, #editor, #tool, #cover { background: rgb(41 42 43); }
          #input { pointer-events: auto; position: relative; z-index: 1; margin: 0 auto; width: 65%; height: 70px; }
        </style></head><body><div id="root"><div>
          <div id="frame" data-app-shell-page-surface="true" data-app-shell-frame="true">
            <div id="workspace" data-app-shell-workspace-row="true" data-app-shell-workspace="true">
              <aside id="sidebar"><nav></nav></aside>
              <div id="shared" data-app-shell-shared-local-frame="true">
                <div id="page" data-app-shell-page-surface="true">
                  <div id="plate" aria-hidden="true" data-app-shell-surface-backing="true"></div>
                  <header id="titlebar" data-app-shell-titlebar="true" data-app-shell-application-menu-bar="true"></header>
                  <div id="branch">
                    <main data-app-shell-main-surface="default"><div>
                      <div id="viewport" data-app-shell-main-pane="true" data-app-shell-workspace-layout="split"
                           data-app-shell-right-panel-full-width="false">
                        <div data-app-shell-focus-area="main">
                          <div id="route" data-app-shell-active-page="true">
                            <div id="scroller" role="region" class="thread-scroll-container">
                              <div data-thread-find-target><div id="card"></div></div>
                              <div id="dock" class="pointer-events-none inset-x-0 bottom-0 z-20">
                                <div data-thread-scroll-footer="true">
                                  <div data-thread-composer-backdrop><div data-thread-find-composer>
                                    <div data-codex-composer-root><div id="input" contenteditable="true"></div></div>
                                  </div></div>
                                </div>
                              </div>
                            </div>
                          </div>
                        </div>
                      </div>
                      <aside data-app-shell-focus-area="right-panel">
                        <div id="tool" role="tabpanel"><div id="editor"></div></div>
                      </aside>
                    </div></main>
                  </div>
                  <div id="cover" role="dialog" hidden></div>
                </div>
              </div>
            </div>
          </div>
        </div></div></body></html>
        """;

    private const string SharedPaint = """
        (() => {
          const style = (id, pseudo) => getComputedStyle(document.getElementById(id), pseudo);
          return [style("frame").backgroundImage, style("plate").backgroundColor,
            style("plate", "::before").backgroundColor, style("plate", "::after").backgroundColor,
            style("dock", "::before").backgroundImage, style("dock", "::after").backgroundColor];
        })()
        """;

    private const string ProtectedWorkspace = """
        (() => {
          const byId = id => document.getElementById(id);
          const rect = byId("input").getBoundingClientRect();
          const plate = getComputedStyle(byId("plate"), "::after");
          return JSON.stringify([
            ["plate", "scroller", "dock", "input"].map(id => byId(id).getBoundingClientRect()),
            ["input", "card", "editor", "tool"].map(id => getComputedStyle(byId(id)).backgroundColor),
            plate.borderTop, plate.borderRadius, plate.zIndex, plate.pointerEvents,
            document.elementFromPoint(rect.x + 10, rect.y + 10) === byId("input")
          ]);
        })()
        """;

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_BaseReachesTheBackingAndBothPseudosWhileComposerStaysOptional()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            foreach (var (theme, width) in new[] { ("electron-dark", 1280), ("electron-light", 720) })
            {
                await page.SetViewportAsync(new ViewPortOptions { Width = width, Height = 740, DeviceScaleFactor = 1.25 });
                await LoadFixtureAsync(page, SharedWorkspace.Replace("electron-dark", theme, StringComparison.Ordinal));
                var native = await page.EvaluateExpressionAsync<string[]>(SharedPaint);
                Assert.Equal(NativeBackground, native[2]);
                Assert.NotEqual("none", native[4]);
                Assert.Equal(NativeBackground, native[5]);
                var protectedLayout = await page.EvaluateExpressionAsync<string>(ProtectedWorkspace);
                Assert.EndsWith(",true]", protectedLayout, StringComparison.Ordinal);

                await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
                string[] clear = ["none", TransparentBackground, TransparentBackground, TransparentBackground, "none", TransparentBackground];
                Assert.Equal(clear, await page.EvaluateExpressionAsync<string[]>(SharedPaint));
                Assert.Equal(protectedLayout, await page.EvaluateExpressionAsync<string>(ProtectedWorkspace));
                Assert.Empty((await ReadCssomProbeAsync(page)).InvalidSelectors);

                // Move the same paint to the element and the opposite pseudo, and drop all utility classes.
                await page.EvaluateExpressionAsync("""
                    document.querySelectorAll("#root [class]").forEach(x => x.removeAttribute("class"));
                    document.head.appendChild(document.createElement("style")).textContent =
                      "#plate, #plate::after { background-color: rgb(41 42 43); }";
                    """);
                Assert.Equal(clear, await page.EvaluateExpressionAsync<string[]>(SharedPaint));
                Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCapabilityDowngrade(
                    Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: false))));
                Assert.Equal(clear[..4].Concat(native[4..]), await page.EvaluateExpressionAsync<string[]>(SharedPaint));
                Assert.Equal(protectedLayout, await page.EvaluateExpressionAsync<string>(ProtectedWorkspace));

                string[] invalidations =
                [
                    "document.querySelector('main').dataset.appShellMainSurface = 'browser'",
                    "document.getElementById('route').dataset.appShellActivePage = 'false'",
                    "document.getElementById('plate').removeAttribute('aria-hidden')",
                ];
                foreach (var change in invalidations)
                {
                    await page.EvaluateExpressionAsync($"""
                        document.querySelector("main").dataset.appShellMainSurface = "default";
                        document.getElementById("route").dataset.appShellActivePage = "true";
                        {change};
                        """);
                    Assert.Equal(NativeBackground, (await page.EvaluateExpressionAsync<string[]>(SharedPaint))[2]);
                }
            }
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_RecognizesConversationAcrossIndependentMarkerAndWrapperChanges()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            var probe = PresentationEvidenceScriptBuilder.Build(observeRegions: true);
            string[] changes =
            [
                "",
                "document.querySelectorAll('#root [class]').forEach(n => n.removeAttribute('class'))",
                "document.querySelector('[data-thread-scroll-footer]').removeAttribute('data-thread-scroll-footer')",
                "document.querySelector('[data-codex-composer-root]').removeAttribute('data-codex-composer-root')",
                "document.querySelector('main').removeAttribute('data-app-shell-main-surface')",
                "document.getElementById('viewport').replaceWith(document.getElementById('viewport').firstElementChild)",
                "document.getElementById('dock').appendChild(document.createElement('div')).appendChild(document.querySelector('[data-thread-scroll-footer]'))",
            ];
            foreach (var change in changes)
            {
                await LoadFixtureAsync(page, SharedWorkspace);
                if (change.Length > 0)
                {
                    await page.EvaluateExpressionAsync(change);
                }

                var evidence = PresentationEvidenceScriptBuilder.Parse(await page.EvaluateExpressionAsync<string>(probe));
                Assert.True(evidence.ShellStructure && evidence.ConversationSurface && !evidence.HomeSurface, $"Change '{change}' returned {evidence}");
            }
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_UntypedMainAcceptsOnlyAnUnambiguousDecorativeWrapper()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, SharedWorkspace);
            await page.EvaluateExpressionAsync("""
                const main = document.querySelector("main");
                main.removeAttribute("data-app-shell-main-surface");
                for (const child of [document.getElementById("plate"), main, main]) {
                  const parent = document.createElement("section");
                  parent.style.display = "contents";
                  child.replaceWith(parent);
                  parent.append(child);
                }
                document.querySelectorAll("#root [class]").forEach(node => node.className = "renamed");
                """);
            var probe = PresentationEvidenceScriptBuilder.Build(observeRegions: true);
            var evidence = PresentationEvidenceScriptBuilder.Parse(await page.EvaluateExpressionAsync<string>(probe));
            Assert.True(evidence.ShellStructure && evidence.ConversationSurface);
            await ActivateWorkspaceImageAsync(page);
            var pixels = await SampleWorkspacePixelsAsync(page);
            Assert.Equal([18, 150, 232, 18, 150, 232, 41, 42, 43], pixels);
            await page.EvaluateExpressionAsync("""document.getElementById("plate").parentElement.setAttribute("role", "dialog")""");
            Assert.False(PresentationEvidenceScriptBuilder.Parse(await page.EvaluateExpressionAsync<string>(probe)).ShellStructure);
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildHeartbeat(Generation)));
            Assert.Equal(NativeBackground, (await page.EvaluateExpressionAsync<string[]>(SharedPaint))[2]);
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCleanup(Generation)));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_DiscoversReplacedBackingsWithoutChangingAppNodesOrReinstallingMedia()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, SharedWorkspace);
            await page.EvaluateExpressionAsync("""
                document.getElementById("plate").removeAttribute("data-app-shell-surface-backing");
                document.querySelectorAll("#root [class]").forEach(n => n.removeAttribute("class"));
                window.countWrites = 0;
                new MutationObserver(list => { window.countWrites += list.length; }).observe(
                  document.getElementById("root"), { attributes: true, subtree: true, childList: true });
                """);
            var nativeLayout = await page.EvaluateExpressionAsync<string>(ProtectedWorkspace);
            await ActivateWorkspaceImageAsync(page);
            var heartbeat = InjectionScriptBuilder.BuildHeartbeat(Generation);
            const string Plate = "getComputedStyle(document.getElementById('plate'), '::before').backgroundColor";
            Assert.Equal(TransparentBackground, await page.EvaluateExpressionAsync<string>(Plate));
            Assert.Equal(nativeLayout, await page.EvaluateExpressionAsync<string>(ProtectedWorkspace));
            Assert.Equal(0, await page.EvaluateExpressionAsync<int>("window.countWrites"));

            // Preserve the same player across an actual route remount and a new level
            // of nesting on both the backing and main branches.
            await page.EvaluateExpressionAsync("""
                window.originalPlayer = globalThis.__codexWallpaperOwnedState_v1.media;
                const shared = document.getElementById("shared");
                shared.replaceWith(shared.cloneNode(true));
                for (const id of ["plate", "branch"]) {
                  const child = document.getElementById(id);
                  const wrap = document.createElement("div");
                  wrap.style.display = "contents";
                  child.replaceWith(wrap);
                  wrap.append(child);
                }
                """);
            Assert.True(await page.EvaluateExpressionAsync<bool>(heartbeat));
            Assert.Equal(TransparentBackground, await page.EvaluateExpressionAsync<string>(Plate));
            Assert.Equal(nativeLayout, await page.EvaluateExpressionAsync<string>(ProtectedWorkspace));
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCapabilityDowngrade(
                Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: false))));
            Assert.Equal(TransparentBackground, await page.EvaluateExpressionAsync<string>(Plate));
            Assert.Empty((await ReadCssomProbeAsync(page)).InvalidSelectors);
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                "window.originalPlayer === globalThis.__codexWallpaperOwnedState_v1.media"));

            // A previously unmarked wrapper starts painting a canvas during navigation.
            await page.EvaluateExpressionAsync("""
                document.head.appendChild(document.createElement('style')).textContent =
                  '#branch { position: relative; background-color: rgb(41 42 43); }' +
                  '#branch::before { content: ""; position: absolute; pointer-events: none; inset: 0; ' +
                  'z-index: -1; background-color: rgb(41 42 43); }';
                """);
            Assert.True(await page.EvaluateExpressionAsync<bool>(heartbeat));
            const string Wrapper = """
                [getComputedStyle(document.getElementById("branch")).backgroundColor,
                 getComputedStyle(document.getElementById("branch"), "::before").backgroundColor]
                """;
            Assert.Equal([TransparentBackground, TransparentBackground], await page.EvaluateExpressionAsync<string[]>(Wrapper));
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCleanup(Generation)));
            Assert.Equal([NativeBackground, NativeBackground], await page.EvaluateExpressionAsync<string[]>(Wrapper));
            Assert.Equal(NativeBackground, await page.EvaluateExpressionAsync<string>(Plate));
            Assert.Equal(nativeLayout, await page.EvaluateExpressionAsync<string>(ProtectedWorkspace));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_OnlyAdaptsFullSizePaintOnThePathToTheMainViewport()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, SharedWorkspace);
            await page.EvaluateExpressionAsync("""
                const container = document.getElementById("viewport").parentElement;
                container.id = "container";
                const layer = document.createElement("div");
                layer.id = "underlay";
                layer.setAttribute("aria-hidden", "true");
                container.prepend(layer);
                const content = document.createElement("div");
                content.id = "content";
                content.setAttribute("aria-hidden", "true");
                document.getElementById("scroller").prepend(content);
                document.head.appendChild(document.createElement("style")).textContent =
                  "main, #container { position: relative; } #container { background-color: rgb(41 42 43) }" +
                  "main::after, #container::before, #underlay, #content, #container::after {" +
                  "content:''; position: absolute; inset: 0; z-index: -1; pointer-events:none; background:rgb(41 42 43); }" +
                  "#container::after { top: auto; height: 30px; }";
                """);
            const string Paint = """
                (() => {
                  const color = (selector, pseudo) => getComputedStyle(document.querySelector(selector), pseudo).backgroundColor;
                  return [color("main", "::after"), color("#container"), color("#container", "::before"),
                    color("#underlay"), color("#container", "::after"), color("#content")];
                })()
                """;
            var native = await page.EvaluateExpressionAsync<string[]>(Paint);
            Assert.All(native, color => Assert.Equal(NativeBackground, color));
            await ActivateWorkspaceImageAsync(page);
            var observed = await page.EvaluateExpressionAsync<string[]>(Paint);
            Assert.All(observed[..4], color => Assert.Equal(TransparentBackground, color));
            Assert.Equal(native[4..], observed[4..]);

            await page.EvaluateExpressionAsync("""
                document.getElementById("underlay").style.backgroundImage =
                  "url(data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==)";
                """);
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildHeartbeat(Generation)));
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                "getComputedStyle(document.getElementById('underlay')).backgroundImage.startsWith('url(')"));
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCleanup(Generation)));
            Assert.Equal(native, await page.EvaluateExpressionAsync<string[]>(Paint));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_KeepsInactiveRoutesAndReplacementArtworkIntact()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, SharedWorkspace);
            await page.EvaluateExpressionAsync("""
                const plate = document.getElementById("plate");
                plate.removeAttribute("data-app-shell-surface-backing");
                plate.style.backgroundImage = "linear-gradient(black, white)";
                """);
            await ActivateWorkspaceImageAsync(page);
            var heartbeat = InjectionScriptBuilder.BuildHeartbeat(Generation);
            const string Image = "getComputedStyle(document.getElementById('plate')).backgroundImage";
            Assert.Equal("none", await page.EvaluateExpressionAsync<string>(Image));
            await page.EvaluateExpressionAsync("""
                window.art = "url(data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==)";
                document.getElementById("plate").style.backgroundImage = window.art;
                """);
            Assert.True(await page.EvaluateExpressionAsync<bool>(heartbeat));
            Assert.StartsWith("url(", await page.EvaluateExpressionAsync<string>(Image), StringComparison.Ordinal);
            await page.EvaluateExpressionAsync("""
                document.getElementById("plate").style.backgroundImage = "linear-gradient(black, white)";
                """);
            Assert.True(await page.EvaluateExpressionAsync<bool>(heartbeat));
            Assert.Equal("none", await page.EvaluateExpressionAsync<string>(Image));
            await page.EvaluateExpressionAsync("""
                const original = document.getElementById("plate");
                const replacement = original.cloneNode();
                replacement.style.backgroundImage = window.art;
                original.replaceWith(replacement);
                """);
            Assert.StartsWith("url(", await page.EvaluateExpressionAsync<string>(Image), StringComparison.Ordinal);

            // A hidden replica under an inactive route is neither an ambiguity
            // for the active main nor a target for the inferred rule.
            await page.EvaluateExpressionAsync("""
                document.getElementById("plate").style.backgroundImage = "";
                const workspace = document.getElementById("workspace");
                const retained = workspace.cloneNode(true);
                retained.dataset.appShellActivePage = "false";
                retained.style.display = "none";
                workspace.after(retained);
                """);
            Assert.True(await page.EvaluateExpressionAsync<bool>(heartbeat));
            const string Colors = """
                Array.from(document.querySelectorAll("#plate"), plate => getComputedStyle(plate, "::before").backgroundColor)
                """;
            Assert.Equal([TransparentBackground, NativeBackground], await page.EvaluateExpressionAsync<string[]>(Colors));
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCleanup(Generation)));
            Assert.Equal([NativeBackground, NativeBackground], await page.EvaluateExpressionAsync<string[]>(Colors));
        });
    }

    private static readonly string[] WorkspaceMarkers =
    [
        "data-app-shell-surface-backing", "data-app-shell-workspace",
        "data-app-shell-page-surface", "data-app-shell-main-surface", "data-app-shell-frame",
        "data-app-shell-active-page", "data-app-shell-main-pane", "data-app-shell-workspace-layout",
        "data-app-shell-right-panel-full-width", "data-thread-scroll-footer",
        "data-thread-composer-backdrop", "data-codex-composer-root",
        "data-app-shell-application-menu-bar", "data-app-shell-titlebar", "data-app-shell-shared-local-frame",
    ];

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_RemountsAcrossMarkerThemeZoomAndWrapperChangesWithoutReplacingMedia()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, SharedWorkspace);
            await page.EvaluateExpressionAsync("""
                document.getElementById("card").innerHTML = `
                  <div data-content-search-unit-key><div data-response-annotation-target id="answer">
                    <div data-markdown-text-style="assistant-message" data-selected-text-overlay-target>
                      <div data-wide-block data-markdown-table="true"><div><div><table></table></div></div></div>
                    </div>
                  </div></div>`;
                window.originalFrame = document.getElementById("frame").cloneNode(true);
                """);
            await ActivateWorkspaceImageAsync(page);
            await page.EvaluateExpressionAsync("""
                window.firstPlayer = document.querySelector("#codex-wallpaper-owned-root img");
                """);
            // One batch per marker keeps the protocol timeout independent of the
            // matrix size. Reuse the document to expose stale rules on remount.
            var exercise = $$"""
                async name => {
                  const byId = id => document.getElementById(id);
                  const style = (id, pseudo) => getComputedStyle(byId(id), pseudo);
                  const clear = (id, pseudo) => style(id, pseudo).backgroundColor === "{{TransparentBackground}}" &&
                    style(id, pseudo).backgroundImage === "none";
                  const wrap = child => {
                    const parent = document.createElement("section");
                    parent.style.display = "contents";
                    child.replaceWith(parent);
                    parent.append(child);
                  };
                  const heartbeat = () => {{InjectionScriptBuilder.BuildHeartbeat(Generation)}};
                  const probe = () => JSON.parse({{PresentationEvidenceScriptBuilder.Build(observeRegions: true)}});
                  for (const theme of ["light", "dark"]) {
                    document.documentElement.className = "electron-" + theme;
                    for (const zoom of [0.8, 1, 1.25, 1.5]) {
                      byId("root").style.zoom = zoom;
                      for (const depth of [0, 1, 2]) {
                        const frame = window.originalFrame.cloneNode(true);
                        const elements = [frame, ...frame.querySelectorAll("*")];
                        if (!elements.some(el => el.hasAttribute(name))) throw Error("Missing fixture marker " + name);
                        for (const el of elements) {
                          el.removeAttribute(name);
                          el.className = "renamed";
                        }
                        if (depth) wrap(frame.querySelector("#plate"));
                        for (let i = 0; i < depth; i++) wrap(frame.querySelector("main"));
                        byId("frame").replaceWith(frame);
                        const alive = heartbeat();
                        await Promise.resolve();
                        const evidence = probe();
                        const checks = {
                          conversation: evidence.shellStructure && evidence.conversationSurface && !evidence.homeSurface,
                          backing: clear("frame") && clear("plate") && clear("plate","::before") && clear("plate","::after"),
                          composer: clear("dock","::before") && clear("dock","::after"),
                          controls: ["input","editor"].every(id => style(id).backgroundColor === "{{NativeBackground}}"),
                          table: style("answer","::before").backdropFilter !== "none",
                          player: alive && window.firstPlayer?.isConnected &&
                            document.querySelectorAll("#codex-wallpaper-owned-root img").length === 1
                        };
                        const failed = Object.keys(checks).filter(key => !checks[key]);
                        if (failed.length) return JSON.stringify({name, theme, zoom, depth, failed});
                      }
                    }
                  }
                  return "";
                }
                """;
            foreach (var marker in WorkspaceMarkers)
            {
                var failure = await page.EvaluateFunctionAsync<string>(exercise, marker);
                Assert.True(failure.Length == 0, failure);
            }

            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCleanup(Generation)));
            Assert.False(await page.EvaluateExpressionAsync<bool>("window.firstPlayer.isConnected"));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_RasterShowsWallpaperAfterIndividualComponentRenames()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, SharedWorkspace);
            await page.EvaluateExpressionAsync("""
                window.originalFrame = document.getElementById("frame").cloneNode(true);
                """);
            await ActivateWorkspaceImageAsync(page);
            var heartbeat = InjectionScriptBuilder.BuildHeartbeat(Generation);
            var probe = PresentationEvidenceScriptBuilder.Build(observeRegions: true);
            foreach (var attribute in WorkspaceMarkers)
            {
                await page.EvaluateFunctionAsync("""
                    name => {
                      const frame = window.originalFrame.cloneNode(true);
                      document.getElementById("frame").replaceWith(frame);
                      for (const node of [frame, ...frame.querySelectorAll("*")]) {
                        node.removeAttribute(name);
                        if (node.hasAttribute("class")) node.className = "changed";
                      }
                    }
                    """, attribute);
                var evidence = PresentationEvidenceScriptBuilder.Parse(await page.EvaluateExpressionAsync<string>(probe));
                Assert.True(evidence.ShellStructure && evidence.ConversationSurface, attribute);
                Assert.True(await page.EvaluateExpressionAsync<bool>(heartbeat));
                var pixels = await SampleWorkspacePixelsAsync(page);
                Assert.True(pixels.SequenceEqual([18, 150, 232, 18, 150, 232, 41, 42, 43]),
                    $"Without {attribute}, canvas, dock and input pixels were {string.Join(", ", pixels)}");
            }

            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCleanup(Generation)));
            var restored = await SampleWorkspacePixelsAsync(page);
            Assert.Equal([41, 42, 43, 41, 42, 43, 41, 42, 43], restored);
        });
    }

    // Only used with synthetic content in the isolated Edge harness. Sample
    // the canvas, the strip alongside the composer and the protected input.
    private static async Task<int[]> SampleWorkspacePixelsAsync(IPage page)
    {
        var png = await page.ScreenshotBase64Async(new ScreenshotOptions
        {
            Type = ScreenshotType.Png,
            CaptureBeyondViewport = false,
        });
        return await page.EvaluateFunctionAsync<int[]>("""
            async png => {
              const image = new Image();
              image.src = "data:image/png;base64," + png;
              await image.decode();
              const canvas = document.createElement("canvas");
              canvas.width = image.width;
              canvas.height = image.height;
              const ctx = canvas.getContext("2d", {willReadFrequently: true});
              ctx.drawImage(image, 0, 0);
              const sample = (id, x, y) => {
                const b = document.getElementById(id).getBoundingClientRect();
                return Array.from(ctx.getImageData(b.x + b.width * x, b.y + b.height * y, 1, 1).data).slice(0, 3);
              };
              return [...sample("scroller", .5, .5), ...sample("dock", .09, .94), ...sample("input", .5, .5)];
            }
            """, png);
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_WithdrawsInferredRulesWhenEvidenceIsLost()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, SharedWorkspace);
            await page.EvaluateExpressionAsync("""
                document.getElementById("plate").removeAttribute("data-app-shell-surface-backing");
                window.unmodified = document.getElementById("workspace").cloneNode(true);
                """);
            await ActivateWorkspaceImageAsync(page);
            var heartbeat = InjectionScriptBuilder.BuildHeartbeat(Generation);
            const string Paint = "getComputedStyle(document.getElementById('plate'), '::before').backgroundColor";
            string[] invalidations =
            [
                "plate.style.pointerEvents = 'auto'",
                "plate.style.width = '80px'",
                "plate.style.zIndex = '1'",
                "plate.setAttribute('role', 'alert')",
                "plate.removeAttribute('aria-hidden')",
                "plate.setAttribute('tabindex', '0')",
                "plate.appendChild(document.createElement('button'))",
                "plate.parentElement.append(plate)",
                "plate.before(plate.cloneNode(true))",
                "document.getElementById('route').dataset.appShellActivePage = 'false'",
                "document.querySelector('main').dataset.appShellMainSurface = 'browser'",
                "document.querySelector('main').after(document.querySelector('main').cloneNode(true))",
            ];
            foreach (var change in invalidations)
            {
                await page.EvaluateExpressionAsync("document.getElementById('workspace').replaceWith(window.unmodified.cloneNode(true))");
                Assert.True(await page.EvaluateExpressionAsync<bool>(heartbeat));
                Assert.Equal(TransparentBackground, await page.EvaluateExpressionAsync<string>(Paint));
                await page.EvaluateExpressionAsync($"(() => {{ const plate = document.getElementById('plate'); {change}; }})()");
                Assert.True(await page.EvaluateExpressionAsync<bool>(heartbeat));
                Assert.True(await page.EvaluateExpressionAsync<string>(Paint) == NativeBackground, change);
            }

            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCleanup(Generation)));
        });
    }

    private static async Task ActivateWorkspaceImageAsync(IPage page)
    {
        var path = Path.Combine(Path.GetTempPath(), $"backdrop-workspace-{Guid.NewGuid():N}.png");
        try
        {
            // Opaque 1x1 test swatch, RGB(18, 150, 232).
            var image = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGMQmvYCAAJOAZGX33OXAAAAAElFTkSuQmCC");
            await File.WriteAllBytesAsync(path, image);
            var options = new WallpaperInjectionOptions(Generation, path, image.Length, WallpaperMediaKind.Image,
                WallpaperObjectFit.Cover, 1, null, new WallpaperCompositionOptions(darkOverlay: 0, lightOverlay: 0));
            await using var input = await page.EvaluateExpressionHandleAsync(InjectionScriptBuilder.BuildInstall(options));
            await Assert.IsAssignableFrom<IElementHandle>(input).UploadFileAsync(false, path);
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                $"(async () => (await ({InjectionScriptBuilder.BuildActivateMedia(Generation)})).applied)()"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
