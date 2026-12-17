using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

public sealed partial class ReviewedSelectorBrowserContractTests
{
    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex261209_MainPaneCountsAsOneOwnedViewportWithoutAnInlineHeader()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            async Task<bool> MatchesAsync() => PresentationEvidenceScriptBuilder.Parse(
                await page.EvaluateExpressionAsync<string>(PresentationEvidenceScriptBuilder.Build()))
                .ShellStructure;

            await LoadFixtureAsync(page, Codex261209Fixture);
            Assert.True(await MatchesAsync());

            // Settings omits workspace-layout. Either viewport marker can survive a rename.
            await page.EvaluateExpressionAsync("""
                (() => {
                  const pane = document.querySelector('[data-app-shell-main-pane]');
                  pane.removeAttribute('data-app-shell-workspace-layout');
                  pane.removeAttribute('data-app-shell-main-pane');
                })()
                """);
            Assert.True(await MatchesAsync());
            await page.EvaluateExpressionAsync("""
                (() => {
                  const pane = document.querySelector('[data-app-shell-right-panel-full-width]');
                  pane.dataset.appShellMainPane = 'true';
                  pane.removeAttribute('data-app-shell-right-panel-full-width');
                })()
                """);
            Assert.True(await MatchesAsync());

            await page.EvaluateExpressionAsync("""
                document.querySelector('[data-app-shell-main-pane]').dataset.appShellMainPane = 'false'
                """);
            Assert.False(await MatchesAsync());

            await LoadFixtureAsync(page, Codex261209Fixture);
            await page.EvaluateExpressionAsync("""
                (() => {
                  const main = document.querySelector('main[data-app-shell-main-surface]');
                  const nested = document.createElement('main');
                  nested.append(main.firstElementChild);
                  main.append(nested);
                })()
                """);
            Assert.False(await MatchesAsync());

            await LoadFixtureAsync(page, Codex261209Fixture);
            await page.EvaluateExpressionAsync("""
                document.querySelector('[data-app-shell-active-page="false"]').hidden = false
                """);
            Assert.False(await MatchesAsync());
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex261209_WorkspaceBackingClearsEvenAfterOptionalEffectsAreDisabled()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            string[] themes = ["electron-dark", "electron-light"];
            foreach (var theme in themes)
            {
                await LoadFixtureAsync(page, Codex261209Fixture.Replace("electron-dark", theme, StringComparison.Ordinal));
                var original = await ReadSnapshotsAsync(page);
                AssertNative(original, "backing", "settings", "tab-content", "new-tab");
                Assert.NotEqual("none", original["frame"].BackgroundImage);
                Assert.NotEqual("none", original["fade"].BackgroundImage);

                await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
                var styled = await ReadSnapshotsAsync(page);
                AssertClear(styled, "frame");
                Assert.Equal("none", styled["frame"].BackgroundImage);
                AssertClear(styled, "backing");
                Assert.Equal("none", styled["backing"].PointerEvents);
                Assert.Equal("none", styled["fade"].BackgroundImage);
                AssertGlass(styled, "menu");
                AssertGlass(styled, "settings");
                AssertGlass(styled, "pane");
                AssertClear(styled, "tab-content");
                AssertClear(styled, "new-tab");
                AssertNative(styled, "unmarked", "interactive", "card", "action", "editor", "unrelated-tab");
                Assert.Equal(original["content-fade"], styled["content-fade"]);
                Assert.Empty((await ReadCssomProbeAsync(page)).InvalidSelectors);

                Assert.True(await page.EvaluateExpressionAsync<bool>(
                    InjectionScriptBuilder.BuildCapabilityDowngrade(
                        Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: false))));
                var degraded = await ReadSnapshotsAsync(page);
                AssertClear(degraded, "frame");
                Assert.Equal("none", degraded["frame"].BackgroundImage);
                AssertClear(degraded, "backing");
                AssertNative(degraded, "menu", "settings", "pane", "tab-content", "new-tab");
                Assert.Equal(original["fade"], degraded["fade"]);

                await page.EvaluateExpressionAsync("""
                    document.querySelector('main[data-app-shell-main-surface]').dataset.appShellMainSurface = 'browser'
                    """);
                AssertNative(await ReadSnapshotsAsync(page), "backing");
            }
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex261212_SharedPaneKeepsTheBackingClearWhenActivePageMovesInsideMain()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, Codex261209Fixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
            AssertClear(await ReadSnapshotsAsync(page), "backing");

            await page.EvaluateExpressionAsync("""
                (() => {
                  const workspace = document.querySelector('[data-app-shell-workspace="true"]');
                  workspace.parentElement.replaceWith(workspace);
                  workspace.dataset.appShellWorkspaceRow = 'true';
                })()
                """);
            var current = await ReadSnapshotsAsync(page);
            AssertClear(current, "frame");
            AssertClear(current, "backing");

            // In a shared workspace the active marker is inside the pane. The previous
            // conversation can remain mounted beside it, including its own active marker.
            await page.EvaluateExpressionAsync("""
                (() => {
                  const wrapper = document.querySelector('[data-app-shell-active-page="true"]');
                  const pane = wrapper.querySelector('[data-app-shell-main-pane]');
                  const inner = pane.firstElementChild;
                  const retained = document.querySelector('[data-app-shell-active-page="false"]');
                  const oldPane = retained.querySelector('[data-app-shell-main-pane]');
                  oldPane.appendChild(document.createElement('div')).dataset.appShellActivePage = 'true';
                  wrapper.removeAttribute('data-app-shell-active-page');
                  inner.dataset.appShellActivePage = 'true';
                })()
                """);
            var shared = await ReadSnapshotsAsync(page);
            AssertClear(shared, "frame");
            AssertClear(shared, "backing");
            AssertNative(shared, "unmarked", "interactive", "card", "editor");
            Assert.Empty((await ReadCssomProbeAsync(page)).InvalidSelectors);

            await page.EvaluateExpressionAsync("""
                (() => {
                  const pane = document.querySelector('[data-app-shell-main-pane]');
                  pane.firstElementChild.dataset.appShellActivePage = 'false';
                  pane.appendChild(document.createElement('aside')).appendChild(document.createElement('div'))
                    .dataset.appShellActivePage = 'true';
                })()
                """);
            AssertNative(await ReadSnapshotsAsync(page), "backing");

            await page.EvaluateExpressionAsync("""
                (() => {
                  const pane = document.querySelector('[data-app-shell-main-pane]');
                  pane.firstElementChild.dataset.appShellActivePage = 'true';
                  pane.closest('main').dataset.appShellMainSurface = 'browser';
                })()
                """);
            AssertNative(await ReadSnapshotsAsync(page), "backing");
            await page.EvaluateExpressionAsync("""
                document.querySelector('main[data-app-shell-main-surface]').dataset.appShellMainSurface = 'default'
                """);
            AssertClear(await ReadSnapshotsAsync(page), "backing");
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCapabilityDowngrade(
                Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: false))));
            AssertClear(await ReadSnapshotsAsync(page), "backing");
        });
    }

    // Reduced 26.1209 shell. The right panel and settings share the same workspace backing.
    private const string Codex261209Fixture =
        $$"""
        <html class="electron-dark" data-codex-window-type="electron" data-codex-window-chrome="application-menu">
        <head>{{NativeStyles}}</head><body><div id="root">
          <div aria-hidden="true" class="invisible"><main></main></div>
          <div class="contents">
            <div data-app-shell-frame="true" data-app-shell-page-surface="true" data-app-shell-application-menu-bar="true" data-native-fade data-fixture-id="frame">
              <div data-fixture-id="menu"><div role="menubar" data-orientation="horizontal"></div></div>
              <div data-app-shell-workspace-row="true">
                <div data-app-shell-workspace="true">
                  <div data-app-shell-surface-backing="true" aria-hidden="true" class="pointer-events-none absolute inset-y-0 end-0 bg-surface" style="pointer-events:none" data-fixture-id="backing"></div>
                  <div aria-hidden="true" class="pointer-events-none absolute inset-y-0 end-0 bg-surface" data-fixture-id="unmarked"></div>
                  <div data-app-shell-surface-backing="true" class="bg-surface" data-fixture-id="interactive"></div>
                  <aside class="app-shell-left-panel"><button data-settings-panel-slug="general"></button></aside>
                  <div data-app-shell-active-page="true">
                    <div data-app-shell-page-surface="true">
                      <header data-app-shell-titlebar="true" data-app-shell-application-menu-bar="true"></header>
                      <div><main data-app-shell-main-surface="default" data-codex-history-swipe-page="true">
                        <div>
                          <div data-app-shell-main-pane="true" data-app-shell-right-panel-full-width="false" data-app-shell-workspace-layout="split">
                            <div class="@container/app-shell-main-content"><div>
                              <div data-app-shell-fade="true" aria-hidden="true" class="pointer-events-none absolute inset-x-0 top-0" data-native-fade data-fixture-id="fade"></div>
                              <div data-app-shell-focus-area="main">
                                <div data-settings-panel>
                                  <div class="flex h-full min-h-0 flex-col electron:overflow-hidden electron:bg-surface windows:rounded-tl-lg" data-fixture-id="settings">
                                    <div data-fixture-id="card">
                                      <div data-app-shell-fade="true" aria-hidden="true" class="pointer-events-none absolute inset-x-0 top-0" data-native-fade data-fixture-id="content-fade"></div>
                                    </div>
                                  </div>
                                </div>
                              </div>
                            </div></div>
                          </div>
                          <aside data-app-shell-focus-area="right-panel">
                            <div class="absolute inset-x-0 bottom-0 min-h-0 min-w-0 overflow-visible">
                              <div class="absolute inset-0 min-h-0 min-w-0 overflow-hidden">
                                <div class="absolute top-0 bottom-0 min-w-0 left-0" data-fixture-id="pane">
                                  <div data-app-shell-tabs="true" class="isolate flex h-full min-h-0 flex-col [contain:layout_paint]">
                                    <div class="relative flex min-h-0 min-w-0 flex-1 bg-[var(--app-shell-panel-background,var(--color-surface))]" data-fixture-id="tab-content">
                                      <div role="tabpanel" data-app-shell-tab-panel-controller="right">
                                        <div data-new-tab-scroll-root="true" class="@container-size flex h-full min-h-0 flex-col overflow-x-hidden overflow-y-auto bg-surface px-panel select-none" data-fixture-id="new-tab">
                                          <button data-fixture-id="action"></button>
                                        </div>
                                        <div class="monaco-editor bg-surface" data-fixture-id="editor"></div>
                                      </div>
                                    </div>
                                  </div>
                                </div>
                              </div>
                            </div>
                          </aside>
                        </div>
                      </main></div>
                    </div>
                  </div>
                  <div data-app-shell-active-page="false" hidden>
                    <main data-app-shell-main-surface="default">
                      <div data-app-shell-main-pane="true" data-app-shell-right-panel-full-width="false"></div>
                    </main>
                  </div>
                  <div data-new-tab-scroll-root="true" class="@container-size flex h-full min-h-0 flex-col overflow-x-hidden overflow-y-auto bg-surface px-panel select-none" data-fixture-id="unrelated-tab"></div>
                </div>
              </div>
            </div>
          </div>
        </div></body></html>
        """;
}
