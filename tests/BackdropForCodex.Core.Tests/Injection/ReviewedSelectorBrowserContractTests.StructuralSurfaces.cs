using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

public sealed partial class ReviewedSelectorBrowserContractTests
{
    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_ChromeCanLoseAllClassesWithoutChangingNestedNavigationOrHeaderControls()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, SharedWorkspace);
            await page.EvaluateExpressionAsync("""
                document.getElementById("sidebar").innerHTML = `
                  <div><div role="separator" aria-orientation="vertical"></div></div>
                  <div><div data-fixture-id="rail"><nav role="navigation">
                    <div data-fixture-id="subnav"><nav role="navigation"></nav></div>
                    <button data-fixture-id="button"></button>
                  </nav></div></div>`;
                const header = document.getElementById("titlebar");
                header.dataset.fixtureId = "titlebar";
                header.innerHTML = `<div data-app-shell-main-titlebar data-testid="app-shell-header-context-menu-surface"
                  data-fixture-id="title"><button data-fixture-id="action"></button></div>`;
                document.querySelector("main").insertAdjacentHTML("beforeend", `
                  <header data-app-shell-titlebar="true" data-app-shell-application-menu-bar data-fixture-id="inner"></header>
                  <div data-fixture-id="unrelated"><nav role="navigation"></nav></div>`);
                document.querySelectorAll("#root *").forEach(el => el.className = "renamed");
                document.head.appendChild(document.createElement("style")).textContent =
                  "[data-fixture-id] { background: rgb(41 42 43) }";
                """);
            await ActivateWorkspaceImageAsync(page);
            var styled = await ReadSnapshotsAsync(page);
            AssertClear(styled, "rail");
            AssertClear(styled, "titlebar");
            AssertClear(styled, "title");
            AssertNative(styled, "subnav", "button", "action", "inner", "unrelated");

            await page.EvaluateExpressionAsync("""
                window.splitter = document.querySelector('[role="separator"]');
                window.splitter.remove();
                """);
            AssertNative(await ReadSnapshotsAsync(page), "rail");
            await page.EvaluateExpressionAsync("""
                window.splitter.setAttribute("aria-orientation", "horizontal");
                document.getElementById("sidebar").firstElementChild.append(window.splitter);
                """);
            AssertNative(await ReadSnapshotsAsync(page), "rail");
            await page.EvaluateExpressionAsync("""window.splitter.setAttribute("aria-orientation", "vertical")""");
            AssertClear(await ReadSnapshotsAsync(page), "rail");
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCapabilityDowngrade(
                Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: true))));
            AssertNative(await ReadSnapshotsAsync(page), "rail", "titlebar", "title");
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCleanup(Generation)));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_PrefersMeasuredDepthWithoutRewritingOnEditsOrDroppingLegacyPaths()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, SharedWorkspace);
            await page.EvaluateExpressionAsync("""
                window.pathEdits = 0;
                const property = Object.getOwnPropertyDescriptor(CSSStyleRule.prototype, "selectorText");
                Object.defineProperty(CSSStyleRule.prototype, "selectorText", {
                  ...property,
                  set(value) {
                    if (value.includes("main[data-app-shell-main-surface=") &&
                        (value.includes("data-app-shell-workspace-tab-chrome") ||
                         value.includes("data-app-shell-surface-backing="))) window.pathEdits++;
                    property.set.call(this, value);
                  }
                });
                window.nest = id => {
                  const child = document.getElementById(id);
                  const wrap = document.createElement("section");
                  wrap.style.display = "contents";
                  child.replaceWith(wrap);
                  wrap.append(child);
                };
                """);
            var native = await page.EvaluateExpressionAsync<string[]>(SharedPaint);
            var controls = await page.EvaluateExpressionAsync<string>(ProtectedWorkspace);
            await ActivateWorkspaceImageAsync(page);
            var first = await page.EvaluateExpressionAsync<string[]>(SharedPaint);
            Assert.Equal(TransparentBackground, first[2]);
            await page.EvaluateExpressionAsync("""
                window.originalPlayer = globalThis.__codexWallpaperOwnedState_v1.media;
                window.nest("branch");
                window.nest("route");
                """);
            // The original descendant proof must cover a new depth even before a host heartbeat.
            Assert.Equal(first, await page.EvaluateExpressionAsync<string[]>(SharedPaint));
            var heartbeat = InjectionScriptBuilder.BuildHeartbeat(Generation);
            Assert.True(await page.EvaluateExpressionAsync<bool>(heartbeat));
            Assert.True(await page.EvaluateExpressionAsync<bool>("""
                (() => {
                  const rules = Array.from(globalThis.__codexWallpaperOwnedState_v1.style.sheet.cssRules)
                    .flatMap(group => Array.from(group.cssRules || [], rule => rule.selectorText || ""));
                  return rules.some(s => s.includes("data-app-shell-workspace-tab-chrome") &&
                      s.includes("> * > * > main[data-app-shell-main-surface=")) &&
                    rules.some(s => s.includes("data-app-shell-surface-backing=") &&
                      s.includes(":has(> * > * > main[data-app-shell-main-surface=") &&
                      s.includes("> * > * > [data-app-shell-active-page="));
                })()
                """));
            var writes = await page.EvaluateExpressionAsync<int>("window.pathEdits");
            Assert.True(writes >= 2);
            await page.EvaluateExpressionAsync("""
                for (let i = 0; i < 24; i++) {
                  document.getElementById("input").textContent = String(i);
                  document.getElementById("card").replaceChildren(document.createElement("span"));
                  void document.getElementById("scroller").offsetWidth;
                }
                document.getElementById("input").replaceChildren();
                document.getElementById("card").replaceChildren();
                """);
            Assert.True(await page.EvaluateExpressionAsync<bool>(heartbeat));
            Assert.Equal(writes, await page.EvaluateExpressionAsync<int>("window.pathEdits"));
            Assert.Equal(controls, await page.EvaluateExpressionAsync<string>(ProtectedWorkspace));
            Assert.Equal(first, await page.EvaluateExpressionAsync<string[]>(SharedPaint));

            await page.EvaluateExpressionAsync("""
                document.getElementById("route").dataset.appShellActivePage = "false";
                """);
            Assert.Equal(native[2], (await page.EvaluateExpressionAsync<string[]>(SharedPaint))[2]);
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                "globalThis.__codexWallpaperOwnedState_v1.media === window.originalPlayer"));
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCleanup(Generation)));
            Assert.Equal(native, await page.EvaluateExpressionAsync<string[]>(SharedPaint));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_TurnsAndWideTablesUseSemanticOwnersAcrossModuleRenames()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, SharedWorkspace);
            await ActivateWorkspaceImageAsync(page);
            await page.EvaluateExpressionAsync("""
                document.head.appendChild(document.createElement("style")).textContent =
                  "[data-fixture-id] { background: rgb(41 42 43) }";
                document.getElementById("card").innerHTML = `
                  <div data-content-search-unit-key>
                    <div data-response-annotation-target data-fixture-id="answer">
                      <div data-selected-text-overlay-target data-markdown-text-style="assistant-message"></div>
                    </div>
                  </div>
                  <div data-content-search-unit-key>
                    <div data-response-annotation-conversation data-fixture-id="wide">
                      <div data-selected-text-overlay-target data-markdown-text-style="assistant-message">
                        <div data-markdown-table="true" data-wide-block>
                          <div><div><table data-fixture-id="cells"></table></div></div>
                        </div>
                      </div>
                    </div>
                  </div>
                  <div data-content-search-unit-key><div><div>
                    <div data-user-message-has-prompt="true" data-fixture-id="prompt">
                      <div><div data-selected-text-overlay-target></div></div>
                    </div>
                    <div data-user-message-has-prompt="true" data-fixture-id="empty"></div>
                  </div></div></div>
                  <div data-content-search-unit-key>
                    <div data-fixture-id="other"><div data-selected-text-overlay-target
                      data-markdown-text-style="user-message"></div></div>
                    <div contenteditable="true" data-fixture-id="editor"><div data-selected-text-overlay-target
                      data-markdown-text-style="assistant-message"></div></div>
                  </div>
                  <div data-fixture-id="outside"><div data-selected-text-overlay-target
                    data-markdown-text-style="assistant-message"></div></div>`;
                document.querySelectorAll("#card *").forEach(el => el.className = "renamed");
                """);
            var styled = await ReadSnapshotsAsync(page);
            AssertGlass(styled, "answer");
            AssertGlass(styled, "prompt");
            AssertClear(styled, "wide");
            AssertPseudoGlass(styled, "wide");
            AssertNative(styled, "cells", "empty", "other", "outside", "editor");

            (string Attribute, string Value)[] boundaries =
            [
                ("role", "dialog"),
                ("role", "tabpanel"),
                ("data-app-shell-active-page", "false"),
                ("data-mcp-extension-surface", "true"),
            ];
            foreach (var (attribute, value) in boundaries)
            {
                await page.EvaluateFunctionAsync(
                    "(name, value) => document.getElementById('card').setAttribute(name, value)", attribute, value);
                AssertNative(await ReadSnapshotsAsync(page), "answer", "prompt", "wide", "cells");
                await page.EvaluateFunctionAsync("key => document.getElementById('card').removeAttribute(key)", attribute);
            }

            await page.EvaluateExpressionAsync("""
                document.querySelector('[data-fixture-id="answer"]').removeAttribute("data-response-annotation-target");
                document.querySelector('[data-wide-block]').removeAttribute("data-wide-block");
                document.querySelector('[data-fixture-id="prompt"]').dataset.userMessageBubble = "false";
                """);
            var changed = await ReadSnapshotsAsync(page);
            AssertGlass(changed, "answer");
            AssertGlass(changed, "wide");
            AssertNative(changed, "cells", "prompt");
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCapabilityDowngrade(
                Generation, CreateCapabilities(glassAvailable: true, advancedAvailable: false))));
            AssertNative(await ReadSnapshotsAsync(page), "wide", "answer", "prompt");
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCleanup(Generation)));
        });
    }
}
