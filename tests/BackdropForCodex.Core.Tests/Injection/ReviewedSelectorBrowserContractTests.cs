using System.Text.Json;
using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Tests.Infrastructure;
using PuppeteerSharp;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

[CollectionDefinition("Reviewed selector browser contracts", DisableParallelization = true)]
public sealed class ReviewedSelectorBrowserContractGroup
{
}

[Collection("Reviewed selector browser contracts")]
public sealed partial class ReviewedSelectorBrowserContractTests
{
    private const long Generation = 7;
    private const string NativeBackground = "rgb(41, 42, 43)";
    private const string TransparentBackground = "rgba(0, 0, 0, 0)";

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task PresentationProbe_UsesAUniqueColocatedTwoOfThreeShellQuorum()
    {
        (string Name, string Body, bool ExpectedShellStructure)[] cases =
        [
            (
                "decoy first main",
                """
                <html><body><div id="root">
                  <main data-fixture-id="decoy"></main>
                  <main data-app-shell-main-surface="default">
                    <header data-app-shell-application-menu-bar
                            data-app-shell-header-edge-scroll></header>
                    <div data-app-shell-main-content-layout
                         data-app-shell-right-panel-full-width></div>
                  </main>
                </div></body></html>
                """,
                true),
            (
                "typed main signal missing",
                """
                <html><body><div id="root"><main>
                  <header data-app-shell-application-menu-bar
                          data-app-shell-header-edge-scroll></header>
                  <div data-app-shell-main-content-layout
                       data-app-shell-right-panel-full-width></div>
                </main></div></body></html>
                """,
                true),
            (
                "header signal missing",
                """
                <html><body><div id="root">
                  <main data-app-shell-main-surface="default">
                    <div data-app-shell-main-content-layout
                         data-app-shell-right-panel-full-width></div>
                  </main>
                </div></body></html>
                """,
                true),
            (
                "viewport signal missing",
                """
                <html><body><div id="root">
                  <main data-app-shell-main-surface="default">
                    <header data-app-shell-application-menu-bar
                            data-app-shell-header-edge-scroll></header>
                  </main>
                </div></body></html>
                """,
                true),
            (
                "ambiguous qualifying mains",
                """
                <html><body><div id="root">
                  <main data-app-shell-main-surface="default">
                    <header data-app-shell-application-menu-bar
                            data-app-shell-header-edge-scroll></header>
                  </main>
                  <main data-app-shell-main-surface="browser">
                    <div data-app-shell-main-content-layout
                         data-app-shell-right-panel-full-width></div>
                  </main>
                </div></body></html>
                """,
                false),
            (
                "only one shell signal",
                """
                <html><body><div id="root">
                  <main data-app-shell-main-surface="default"></main>
                </div></body></html>
                """,
                false),
            (
                "duplicate anchors do not inflate one signal family",
                """
                <html><body><div id="root"><main>
                  <header data-app-shell-application-menu-bar
                          data-app-shell-header-edge-scroll></header>
                  <header data-app-shell-application-menu-bar
                          data-app-shell-header-edge-scroll></header>
                </main></div></body></html>
                """,
                false),
            (
                "signals scattered across mains",
                """
                <html><body><div id="root">
                  <main data-app-shell-main-surface="default"></main>
                  <main><header data-app-shell-application-menu-bar
                                data-app-shell-header-edge-scroll></header></main>
                  <main><div data-app-shell-main-content-layout
                             data-app-shell-right-panel-full-width></div></main>
                </div></body></html>
                """,
                false),
            (
                "outer typed main cannot borrow nested viewport",
                """
                <html><body><div id="root">
                  <main data-app-shell-main-surface="default">
                    <main>
                      <div data-app-shell-main-content-layout
                           data-app-shell-right-panel-full-width></div>
                    </main>
                  </main>
                </div></body></html>
                """,
                false),
            (
                "valid outer shell ignores nested route candidate",
                """
                <html><body><div id="root">
                  <main data-app-shell-main-surface="default">
                    <header data-app-shell-application-menu-bar
                            data-app-shell-header-edge-scroll></header>
                    <main data-app-shell-main-surface="settings">
                      <div data-app-shell-main-content-layout
                           data-app-shell-right-panel-full-width></div>
                    </main>
                  </main>
                </div></body></html>
                """,
                true),
            (
                "nested-only shell cannot masquerade as app shell",
                """
                <html><body><div id="root"><main>
                  <main data-app-shell-main-surface="settings">
                    <header data-app-shell-application-menu-bar
                            data-app-shell-header-edge-scroll></header>
                  </main>
                </main></div></body></html>
                """,
                false),
        ];

        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            foreach (var testCase in cases)
            {
                await LoadFixtureAsync(page, testCase.Body);
                var json = await page.EvaluateExpressionAsync<string>(
                    PresentationEvidenceScriptBuilder.Build());
                var evidence = PresentationEvidenceScriptBuilder.Parse(json);

                Assert.True(evidence.GlobalStructure);
                Assert.True(
                    evidence.ShellStructure == testCase.ExpectedShellStructure,
                    $"Case '{testCase.Name}' expected shell structure " +
                    $"'{testCase.ExpectedShellStructure}', but observed '{evidence}'.");
            }
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task PresentationProbe_IgnoresRetainedDisplayNoneShells()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            (string WrapperStyle, string MainStyle, bool ExpectedShell)[] cases =
            [
                ("display:none", "", true),
                ("display:contents", "display:none", true),
                ("display:contents", "", false),
                ("opacity:0", "", false),
            ];
            foreach (var testCase in cases)
            {
                await LoadFixtureAsync(page, $$"""
                    <html><body><div id="root">
                      <div style="display:contents">
                        <main data-app-shell-main-surface="default" inert aria-hidden="true">
                          <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div>
                        </main>
                      </div>
                      <div style="{{testCase.WrapperStyle}}">
                        <main data-app-shell-main-surface="default" style="{{testCase.MainStyle}}">
                          <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div>
                        </main>
                      </div>
                    </div></body></html>
                    """);
                var evidence = PresentationEvidenceScriptBuilder.Parse(
                    await page.EvaluateExpressionAsync<string>(PresentationEvidenceScriptBuilder.Build()));
                Assert.True(evidence.GlobalStructure);
                Assert.Equal(testCase.ExpectedShell, evidence.ShellStructure);
            }

            await page.EvaluateExpressionAsync("document.querySelector('#root').style.display = 'none'");
            var hidden = PresentationEvidenceScriptBuilder.Parse(
                await page.EvaluateExpressionAsync<string>(PresentationEvidenceScriptBuilder.Build()));
            Assert.True(hidden.GlobalStructure);
            Assert.False(hidden.ShellStructure);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task ShellSelectors_MatchReviewedSurfacesAndPreserveNearMisses()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, ShellFixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet());

            var snapshots = await ReadSnapshotsAsync(page);
            AssertGlass(snapshots, "left-panel-lookalike");
            AssertGlass(snapshots, "right-panel-glass-shell");
            AssertGlass(snapshots, "launcher-glass-shell");
            AssertGlass(snapshots, "current-right-panel-glass-shell");
            AssertGlass(snapshots, "current-launcher-glass-shell");
            AssertGlass(snapshots, "top-app-bar");

            AssertClear(snapshots, "current-tabs-root");
            AssertClear(snapshots, "current-toolbar");
            AssertClear(snapshots, "current-right-tabs-root");
            AssertClear(snapshots, "current-right-toolbar");
            AssertClear(snapshots, "current-launcher-tabs-root");
            AssertClear(snapshots, "current-launcher-toolbar");
            AssertClear(snapshots, "current-launcher-empty-scroll-surface");
            AssertClear(snapshots, "current-launcher-empty-sticky-surface");
            AssertClear(snapshots, "current-browser-launcher-empty-scroll-surface");
            AssertClear(snapshots, "current-browser-launcher-empty-sticky-surface");
            AssertClear(snapshots, "file-layout-shell");
            AssertClear(snapshots, "markdown-shell-legacy");
            AssertClear(snapshots, "markdown-shell-module");
            AssertClear(snapshots, "launcher-tabs-root");
            AssertClear(snapshots, "launcher-toolbar");
            AssertClear(snapshots, "launcher-scroll-content");
            AssertClear(snapshots, "edge-scroll-header");
            AssertClear(snapshots, "main-header-context");

            AssertNative(
                snapshots,
                "editor-surface",
                "diff-surface",
                "code-surface",
                "table-surface",
                "popcorn-surface",
                "markdown-substring-near-miss",
                "rounded-surface-without-markdown",
                "right-panel-near-miss",
                "current-selected-tab",
                "launcher-review-card",
                "current-launcher-review-card",
                "current-browser-launcher-review-card",
                "left-launcher-glass-shell",
                "wrong-controller-glass-shell",
                "current-right-content",
                "current-active-browser-content-surface",
                "current-right-panel-wrong-controller",
                "populated-editor-surface",
                "wrong-orientation-topbar",
                "css-module-header-without-data-markers");

            Assert.Equal("2", snapshots["browser-host-current"].ZIndex);
            Assert.Equal("2", snapshots["browser-host-legacy"].ZIndex);
            Assert.Equal("auto", snapshots["browser-host-current"].PointerEvents);
            Assert.Equal("visible", snapshots["browser-host-current"].Visibility);
            Assert.Equal(NativeBackground, snapshots["browser-host-current"].BackgroundColor);
            Assert.Equal("none", snapshots["browser-host-current-hidden"].Display);
            Assert.Equal("auto", snapshots["browser-host-current-nested"].ZIndex);
            Assert.Equal("auto", snapshots["browser-host-legacy-near-miss"].ZIndex);

            var cssom = await ReadCssomProbeAsync(page);
            Assert.Empty(cssom.InvalidSelectors);
            Assert.True(cssom.RuleCount > 20);
            Assert.Contains("right-panel-glass-shell", cssom.MatchedFixtureIds);
            Assert.Contains("launcher-glass-shell", cssom.MatchedFixtureIds);
            Assert.Contains("current-right-panel-glass-shell", cssom.MatchedFixtureIds);
            Assert.Contains("current-launcher-glass-shell", cssom.MatchedFixtureIds);
            Assert.Contains("current-launcher-empty-scroll-surface", cssom.MatchedFixtureIds);
            Assert.Contains("current-launcher-empty-sticky-surface", cssom.MatchedFixtureIds);
            Assert.Contains("current-browser-launcher-empty-scroll-surface", cssom.MatchedFixtureIds);
            Assert.Contains("current-browser-launcher-empty-sticky-surface", cssom.MatchedFixtureIds);
            Assert.Contains("top-app-bar", cssom.MatchedFixtureIds);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task AdvancedSelectors_UseNativeCssForMessagesFadesAndWideTables()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, AdvancedFixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet());

            var snapshots = await ReadSnapshotsAsync(page);
            Assert.Equal("none", snapshots["main-content-top-fade"].BackgroundImage);
            Assert.Equal("none", snapshots["composer-surface-fade"].BackgroundImage);
            Assert.Equal("none", snapshots["current-thread-bottom-fade"].BackgroundImage);
            Assert.Equal("none", snapshots["changed-files-composer-fade"].BackgroundImage);
            Assert.NotEqual(
                "none",
                snapshots["current-thread-bottom-fade-outside-thread"].BackgroundImage);
            Assert.NotEqual(
                "none",
                snapshots["current-thread-bottom-fade-without-footer"].BackgroundImage);
            Assert.NotEqual(
                "none",
                snapshots["current-thread-bottom-fade-other-token"].BackgroundImage);
            AssertGlass(snapshots, "fallback-assistant-message");
            AssertGlass(snapshots, "annotated-assistant-message");
            AssertGlass(snapshots, "codex-current-regular-assistant");
            AssertGlass(snapshots, "codex-current-narrow-table-message");
            AssertGlass(snapshots, "user-message-bubble");

            AssertClear(snapshots, "wide-fallback-assistant");
            AssertPseudoGlass(snapshots, "wide-fallback-assistant");
            AssertClear(snapshots, "codex-current-wide-table-message");
            AssertPseudoGlass(snapshots, "codex-current-wide-table-message");
            AssertClear(snapshots, "wide-annotated-assistant-rtl");
            AssertPseudoGlass(snapshots, "wide-annotated-assistant-rtl");
            Assert.NotEqual("auto", snapshots["wide-annotated-assistant-rtl"].BeforeRight);
            Assert.Equal("none", snapshots["wide-annotated-assistant-rtl"].BeforeTransform);

            AssertNative(
                snapshots,
                "ordinary-selected-text-container",
                "non-adjacent-assistant-lookalike",
                "assistant-heading-without-sr-only",
                "assistant-wrapper-without-required-classes",
                "assistant-target-not-direct-child",
                "assistant-message-outside-main",
                "codex-current-non-assistant-markdown",
                "wide-table-outside-assistant",
                "codex-current-wide-table-outside-assistant",
                "ordinary-table",
                "current-thread-bottom-chrome",
                "composer-surface-chrome");
            Assert.NotEqual(
                NativeBackground,
                snapshots["activity-surface"].BackgroundColor);

            var cssom = await ReadCssomProbeAsync(page);
            Assert.Empty(cssom.InvalidSelectors);
            Assert.Contains("fallback-assistant-message", cssom.MatchedFixtureIds);
            Assert.Contains("wide-fallback-assistant", cssom.MatchedFixtureIds);
            Assert.Contains("codex-current-regular-assistant", cssom.MatchedFixtureIds);
            Assert.Contains("codex-current-wide-table-message", cssom.MatchedFixtureIds);
            Assert.Contains("current-thread-bottom-fade", cssom.MatchedFixtureIds);
            Assert.Contains("changed-files-composer-fade", cssom.MatchedFixtureIds);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task RouteSelectors_ClearOnlyReviewedChromeAndKeepContentOpaque()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, RouteFixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet());

            var snapshots = await ReadSnapshotsAsync(page);
            AssertClearWithAfter(snapshots, "plugins-search-sticky");
            AssertClearWithAfter(snapshots, "scheduled-search-sticky");
            AssertGlass(snapshots, "sites-route-root");
            AssertClearWithAfter(snapshots, "sites-search-sticky");
            AssertGlass(snapshots, "pull-request-list-root");
            AssertClearWithAfter(snapshots, "pull-request-search-sticky");
            AssertGlass(snapshots, "pull-request-detail-shell");
            AssertGlass(snapshots, "pull-request-ordinary-tab-shell");
            AssertClear(snapshots, "pull-request-detail-section");
            AssertClear(snapshots, "pull-request-detail-root");
            AssertGlass(snapshots, "settings-content-canvas");
            AssertGlass(snapshots, "settings-current-content-canvas");
            AssertClearWithAfter(snapshots, "keyboard-search-sticky");
            Assert.Equal("none", snapshots["changed-files-route-fade"].BackgroundImage);

            AssertNative(
                snapshots,
                "plugins-featured-card",
                "plugins-search-sticky-wrong-id",
                "scheduled-task-row",
                "scheduled-search-sticky-wrong-id",
                "sites-card",
                "sites-route-root-wrong-id",
                "sites-search-sticky-outside-route",
                "pull-request-card",
                "pull-request-list-root-wrong-id",
                "pull-request-detail-root-near-miss",
                "pull-request-editor",
                "pull-request-diff",
                "pull-request-code",
                "settings-permissions-card",
                "settings-general-card",
                "settings-browser-canvas",
                "settings-current-browser-canvas",
                "settings-canvas-without-data-anchor",
                "settings-current-card",
                "settings-current-canvas-without-data-anchor",
                "keyboard-search-input",
                "keyboard-shortcut-row",
                "keyboard-sticky-non-text-input",
                "changed-files-summary-button",
                "composer-surface-chrome-route");

            var cssom = await ReadCssomProbeAsync(page);
            Assert.Empty(cssom.InvalidSelectors);
            Assert.Contains("plugins-search-sticky", cssom.MatchedFixtureIds);
            Assert.Contains("sites-route-root", cssom.MatchedFixtureIds);
            Assert.Contains("pull-request-detail-shell", cssom.MatchedFixtureIds);
            Assert.Contains("settings-content-canvas", cssom.MatchedFixtureIds);
            Assert.Contains("settings-current-content-canvas", cssom.MatchedFixtureIds);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task CapabilityDowngrade_RemovesOnlyTheOwnedGlassOrAdvancedRules()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, DowngradeFixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);

            var initial = await ReadSnapshotsAsync(page);
            AssertGlass(initial, "downgrade-glass-surface");
            Assert.Equal("none", initial["downgrade-advanced-fade"].BackgroundImage);

            var glassDowngradeApplied = await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(
                    Generation,
                    CreateCapabilities(glassAvailable: false, advancedAvailable: true)));
            Assert.True(glassDowngradeApplied);

            var glassDowngraded = await ReadSnapshotsAsync(page);
            AssertNative(glassDowngraded, "downgrade-glass-surface");
            Assert.Equal(
                "none",
                glassDowngraded["downgrade-advanced-fade"].BackgroundImage);
            var glassMarkers = await ReadCapabilityMarkersAsync(page);
            Assert.False(glassMarkers.GlassPresent);
            Assert.True(glassMarkers.AdvancedPresent);

            await LoadFixtureAsync(page, DowngradeFixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
            var advancedDowngradeApplied = await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(
                    Generation,
                    CreateCapabilities(glassAvailable: true, advancedAvailable: false)));
            Assert.True(advancedDowngradeApplied);

            var advancedDowngraded = await ReadSnapshotsAsync(page);
            AssertGlass(advancedDowngraded, "downgrade-glass-surface");
            Assert.NotEqual(
                "none",
                advancedDowngraded["downgrade-advanced-fade"].BackgroundImage);
            var advancedMarkers = await ReadCapabilityMarkersAsync(page);
            Assert.True(advancedMarkers.GlassPresent);
            Assert.False(advancedMarkers.AdvancedPresent);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex26901_UnifiedUnderlayClearsWithGlobalWallpaperOnly()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, Codex26901UnifiedFixture);
            var original = await ReadSnapshotsAsync(page);
            Assert.Equal(NativeBackground, original["unified-main"].BeforeBackgroundColor);

            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
            var snapshots = await ReadSnapshotsAsync(page);
            Assert.Equal(TransparentBackground, snapshots["unified-main"].BeforeBackgroundColor);
            string[] preservedUnderlays =
                ["unified-browser", "unified-without-viewport", "regular-main", "outside-app-main"];
            foreach (var id in preservedUnderlays)
            {
                Assert.Equal(NativeBackground, snapshots[id].BeforeBackgroundColor);
            }

            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(
                    Generation,
                    CreateCapabilities(glassAvailable: false, advancedAvailable: false))));
            var downgraded = await ReadSnapshotsAsync(page);
            Assert.Equal(TransparentBackground, downgraded["unified-main"].BeforeBackgroundColor);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex26901_TabPanelsClearOnlyTheirToolbarAndContentWrapper()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, Codex26901TabPanelFixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);

            var snapshots = await ReadSnapshotsAsync(page);
            AssertGlass(snapshots, "new-panel-shell");
            AssertClear(snapshots, "new-panel-toolbar");
            AssertClear(snapshots, "new-panel-content-wrapper");
            AssertNative(
                snapshots,
                "new-panel-selected-tab",
                "new-panel-browser-content",
                "new-panel-editor",
                "new-panel-nested-wrapper",
                "new-panel-unrelated-child");

            // The semantic right panel can be placed on the left in the unified workspace.
            await page.EvaluateExpressionAsync(
                """
                (() => {
                  const shell = document.querySelector('[data-fixture-id="new-panel-shell"]');
                  shell.classList.replace("left-0", "right-0");
                  shell.classList.remove("bg-[var(--app-shell-panel-background,var(--color-surface))]");
                })()
                """);
            AssertGlass(await ReadSnapshotsAsync(page), "new-panel-shell");

            // A mismatched controller must not gain permission from nearby right-panel tabs.
            await page.EvaluateExpressionAsync(
                """
                (() => {
                  const panel = document.querySelector('[data-app-shell-tab-panel-controller="right"]');
                  panel.setAttribute("data-app-shell-tab-panel-controller", "left");
                })()
                """);
            AssertNative(
                await ReadSnapshotsAsync(page),
                "new-panel-shell",
                "new-panel-toolbar",
                "new-panel-content-wrapper");

            await LoadFixtureAsync(page, Codex26901TabPanelFixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(
                    Generation,
                    CreateCapabilities(glassAvailable: false, advancedAvailable: true))));
            AssertNative(
                await ReadSnapshotsAsync(page),
                "new-panel-shell",
                "new-panel-toolbar",
                "new-panel-content-wrapper");
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex26901_SettingsCanvasNoLongerRequiresElevation()
    {
        // 26.901 keeps the settings route and wrapper chain but removes the elevation token.
        var fixture = RouteFixture.Replace(
            "electron:bg-surface electron:elevation-prominent",
            "electron:bg-surface",
            StringComparison.Ordinal);
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, fixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
            var snapshots = await ReadSnapshotsAsync(page);
            AssertGlass(snapshots, "settings-current-content-canvas");
            AssertNative(
                snapshots,
                "settings-current-card",
                "settings-current-browser-canvas",
                "settings-current-canvas-without-data-anchor");

            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(
                    Generation,
                    CreateCapabilities(glassAvailable: false, advancedAvailable: true))));
            AssertNative(await ReadSnapshotsAsync(page), "settings-current-content-canvas");
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex26924_WorkspaceBackgroundsClearWithoutChangingLayout()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            string[] themes = ["electron-dark", "electron-light"];
            int[] widths = [720, 1280];
            const string geometryProbe = """
                JSON.stringify(Array.from(document.querySelectorAll('[data-layout-probe]'), node => {
                  const style = getComputedStyle(node);
                  const before = getComputedStyle(node, '::before');
                  return [node.getBoundingClientRect().toJSON(), style.position, style.overflow,
                    style.isolation, before.top, before.bottom, before.zIndex, before.pointerEvents];
                }))
                """;
            foreach (var theme in themes)
            {
                foreach (var width in widths)
                {
                    await page.SetViewportAsync(new ViewPortOptions { Width = width, Height = 900 });
                    await LoadFixtureAsync(page, Codex26924LayoutFixture.Replace(
                        "electron-dark", theme, StringComparison.Ordinal));
                    var geometry = await page.EvaluateExpressionAsync<string>(geometryProbe);
                    var original = await ReadSnapshotsAsync(page);
                    Assert.Equal(NativeBackground, original["workspace-underlay"].BeforeBackgroundColor);
                    AssertNative(original, "page-frame", "page-workspace", "tab-frame");

                    await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
                    var snapshots = await ReadSnapshotsAsync(page);
                    AssertClear(snapshots, "page-frame");
                    AssertClear(snapshots, "page-workspace");
                    AssertClear(snapshots, "tab-frame");
                    Assert.Equal(TransparentBackground, snapshots["workspace-underlay"].BeforeBackgroundColor);
                    string[] nativeUnderlays =
                        ["nested-underlay", "browser-underlay", "missing-viewport-underlay", "non-unified-underlay", "outside-underlay"];
                    foreach (var id in nativeUnderlays)
                    {
                        Assert.Equal(NativeBackground, snapshots[id].BeforeBackgroundColor);
                    }

                    AssertNative(snapshots, "untyped-frame", "browser-frame", "outside-frame", "content-card");
                    Assert.Equal(geometry, await page.EvaluateExpressionAsync<string>(geometryProbe));
                    Assert.Empty((await ReadCssomProbeAsync(page)).InvalidSelectors);

                    Assert.True(await page.EvaluateExpressionAsync<bool>(
                        InjectionScriptBuilder.BuildCapabilityDowngrade(
                            Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: false))));
                    var downgraded = await ReadSnapshotsAsync(page);
                    AssertClear(downgraded, "page-frame");
                    AssertClear(downgraded, "page-workspace");
                    AssertClear(downgraded, "tab-frame");
                    Assert.Equal(TransparentBackground, downgraded["workspace-underlay"].BeforeBackgroundColor);
                }
            }
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex26924_PageChromeClearsOnlyReviewedSidebarAndHeaderSurfaces()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, Codex26924LayoutFixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
            var snapshots = await ReadSnapshotsAsync(page);
            AssertGlass(snapshots, "page-sidebar");
            AssertClear(snapshots, "page-sidebar-navigation");
            AssertClear(snapshots, "page-overlay-header");
            AssertNative(snapshots, "sidebar-card", "nested-navigation", "header-control", "unreviewed-page-header");

            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(
                    Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: true))));
            var downgraded = await ReadSnapshotsAsync(page);
            AssertNative(downgraded, "page-sidebar", "page-sidebar-navigation", "page-overlay-header");
            AssertClear(downgraded, "page-frame");
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex26924_TabContentWrapperRetainsOneGlassOwner()
    {
        var fixture = Codex26901TabPanelFixture.Replace(
            "relative flex min-h-0 flex-1 flex-col bg-[var(--app-shell-panel-background,var(--color-surface))]\"",
            "relative flex min-h-0 min-w-0 flex-1 bg-[var(--app-shell-panel-background,var(--color-surface))]\" data-app-shell-compact-page-gutter=\"false\"",
            StringComparison.Ordinal);
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, fixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
            var snapshots = await ReadSnapshotsAsync(page);
            AssertGlass(snapshots, "new-panel-shell");
            AssertClear(snapshots, "new-panel-toolbar");
            AssertClear(snapshots, "new-panel-content-wrapper");
            Assert.Equal("none", snapshots["new-panel-content-wrapper"].BackdropFilter);
            AssertNative(snapshots, "new-panel-editor", "new-panel-browser-content",
                "new-panel-selected-tab", "new-panel-nested-wrapper", "new-panel-unrelated-child");

            await page.EvaluateExpressionAsync("""
                document.querySelector('[data-fixture-id="new-panel-content-wrapper"]')
                  .removeAttribute('data-app-shell-compact-page-gutter')
                """);
            AssertNative(await ReadSnapshotsAsync(page), "new-panel-content-wrapper");

            await LoadFixtureAsync(page, fixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
            await page.EvaluateExpressionAsync("""
                document.querySelector('[data-app-shell-tab-panel-controller="right"]')
                  .setAttribute('data-app-shell-tab-panel-controller', 'left')
                """);
            AssertNative(await ReadSnapshotsAsync(page), "new-panel-shell", "new-panel-content-wrapper");

            await LoadFixtureAsync(page, fixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(
                    Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: true))));
            AssertNative(await ReadSnapshotsAsync(page), "new-panel-shell", "new-panel-content-wrapper");
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex26924_NestedTopFadeFollowsAdvancedCapability()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, Codex26924LayoutFixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
            var snapshots = await ReadSnapshotsAsync(page);
            Assert.Equal("none", snapshots["nested-top-fade"].BackgroundImage);
            Assert.NotEqual("none", snapshots["unreviewed-top-fade"].BackgroundImage);
            Assert.NotEqual("none", snapshots["content-fade"].BackgroundImage);

            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(
                    Generation, CreateCapabilities(glassAvailable: true, advancedAvailable: false))));
            var downgraded = await ReadSnapshotsAsync(page);
            Assert.NotEqual("none", downgraded["nested-top-fade"].BackgroundImage);
            AssertGlass(downgraded, "page-sidebar");
            AssertClear(downgraded, "page-sidebar-navigation");
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex26924_ComposerBackdropClearsOnlyDecorativeFade()
    {
        // The 26.924 fade extends 32px above its spacer instead of using h-full.
        var fixture = AdvancedFixture.Replace(
            "z-0 h-full bg-gradient-to-t",
            "z-0 -top-8 bg-gradient-to-t via-[calc(100%-var(--spacing)*8)]",
            StringComparison.Ordinal);
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, fixture);
            Assert.NotEqual("none", (await ReadSnapshotsAsync(page))["current-thread-bottom-fade"].BackgroundImage);
            await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
            var snapshots = await ReadSnapshotsAsync(page);
            Assert.Equal("none", snapshots["current-thread-bottom-fade"].BackgroundImage);
            AssertNative(snapshots, "current-thread-bottom-chrome", "composer-surface-chrome");
            string[] protectedFades =
                ["current-thread-bottom-fade-outside-thread", "current-thread-bottom-fade-without-footer", "current-thread-bottom-fade-other-token"];
            foreach (var id in protectedFades)
            {
                Assert.NotEqual("none", snapshots[id].BackgroundImage);
            }

            Assert.Empty((await ReadCssomProbeAsync(page)).InvalidSelectors);
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(
                    Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: true))));
            Assert.Equal("none", (await ReadSnapshotsAsync(page))["current-thread-bottom-fade"].BackgroundImage);

            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(
                    Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: false))));
            Assert.NotEqual("none", (await ReadSnapshotsAsync(page))["current-thread-bottom-fade"].BackgroundImage);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex261007_SlateSidebarClearsOnlyItsOuterContentSurface()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            string[] themes = ["electron-dark", "electron-light"];
            foreach (var theme in themes)
            {
                await LoadFixtureAsync(page, Codex261007SidebarFixture.Replace(
                    "electron-dark", theme, StringComparison.Ordinal));
                var original = await ReadSnapshotsAsync(page);
                Assert.NotEqual(TransparentBackground, original["slate-content"].BackgroundColor);

                await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
                var snapshots = await ReadSnapshotsAsync(page);
                AssertGlass(snapshots, "slate-sidebar");
                AssertClear(snapshots, "slate-content");
                Assert.Equal("none", snapshots["slate-content"].BackdropFilter);
                AssertNative(snapshots, "slate-nested-navigation", "slate-action",
                    "unmarked-slate-content", "false-slate-content", "outside-slate-content");
                Assert.Empty((await ReadCssomProbeAsync(page)).InvalidSelectors);

                Assert.True(await page.EvaluateExpressionAsync<bool>(
                    InjectionScriptBuilder.BuildCapabilityDowngrade(
                        Generation, CreateCapabilities(glassAvailable: true, advancedAvailable: false))));
                AssertClear(await ReadSnapshotsAsync(page), "slate-content");

                Assert.True(await page.EvaluateExpressionAsync<bool>(
                    InjectionScriptBuilder.BuildCapabilityDowngrade(
                        Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: false))));
                var downgraded = await ReadSnapshotsAsync(page);
                Assert.Equal(original["slate-content"].BackgroundColor, downgraded["slate-content"].BackgroundColor);
                AssertNative(downgraded, "slate-sidebar");
            }
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task Codex261007_SplitComposerBackdropClearsWithoutChangingControlsOrLayout()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            const string geometryProbe = """
                JSON.stringify(Array.from(document.querySelectorAll('[data-layout-probe]'), node => {
                  const style = getComputedStyle(node);
                  return [node.getBoundingClientRect().toJSON(), style.position,
                    style.pointerEvents, style.zIndex, style.overflow];
                }))
                """;
            string[] surfaces = ["split-surface", "split-disclaimer-surface"];
            string[] themes = ["electron-dark", "electron-light"];
            int[] widths = [720, 1280];
            foreach (var theme in themes)
            {
                foreach (var width in widths)
                {
                    await page.SetViewportAsync(new ViewPortOptions { Width = width, Height = 900 });
                    await LoadFixtureAsync(page, Codex261007ComposerFixture.Replace(
                        "electron-dark", theme, StringComparison.Ordinal));
                    // A neighboring scroller without a reviewed footer must not borrow its identity.
                    await page.EvaluateExpressionAsync("""
                        (() => {
                          const original = document.querySelector('[data-request-input-activity-root]');
                          const copy = original.cloneNode(true);
                          copy.querySelector('[data-thread-scroll-footer]').removeAttribute('data-thread-scroll-footer');
                          for (const node of copy.querySelectorAll('[data-fixture-id]')) {
                            node.dataset.fixtureId = 'unreviewed-' + node.dataset.fixtureId;
                          }
                          original.after(copy);
                        })()
                        """);
                    var original = await ReadSnapshotsAsync(page);
                    Assert.NotEqual("none", original["split-fade"].BackgroundImage);
                    AssertNative(original, surfaces);
                    var geometry = await page.EvaluateExpressionAsync<string>(geometryProbe);

                    await AddOwnedStyleAsync(page, BuildStyleSheet(), initializeOwnership: true);
                    var snapshots = await ReadSnapshotsAsync(page);
                    Assert.Equal("none", snapshots["split-fade"].BackgroundImage);
                    foreach (var id in surfaces)
                    {
                        AssertClear(snapshots, id);
                    }

                    AssertGlass(snapshots, "split-composer");
                    AssertNative(snapshots, "split-send-button", "split-content-card",
                        "split-nested-surface", "split-disclaimer-text", "unreviewed-split-surface",
                        "unreviewed-split-disclaimer-surface");
                    Assert.Equal(original["unreviewed-split-fade"].BackgroundImage,
                        snapshots["unreviewed-split-fade"].BackgroundImage);
                    Assert.Equal(geometry, await page.EvaluateExpressionAsync<string>(geometryProbe));
                    Assert.Empty((await ReadCssomProbeAsync(page)).InvalidSelectors);

                    Assert.True(await page.EvaluateExpressionAsync<bool>(
                        InjectionScriptBuilder.BuildCapabilityDowngrade(
                            Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: true))));
                    var withoutGlass = await ReadSnapshotsAsync(page);
                    Assert.Equal("none", withoutGlass["split-fade"].BackgroundImage);
                    foreach (var id in surfaces)
                    {
                        AssertClear(withoutGlass, id);
                    }

                    Assert.True(await page.EvaluateExpressionAsync<bool>(
                        InjectionScriptBuilder.BuildCapabilityDowngrade(
                            Generation, CreateCapabilities(glassAvailable: false, advancedAvailable: false))));
                    var downgraded = await ReadSnapshotsAsync(page);
                    AssertNative(downgraded, surfaces);
                    AssertNative(downgraded, "split-composer", "split-send-button");
                    Assert.Equal(original["split-fade"].BackgroundImage, downgraded["split-fade"].BackgroundImage);
                }
            }
        });
    }

    private static Task LoadFixtureAsync(IPage page, string body) =>
        page.SetContentAsync(
            $$"""
            <!doctype html>
            {{body}}
            """);

    private static async Task AddOwnedStyleAsync(
        IPage page,
        string styleSheet,
        bool initializeOwnership = false)
    {
        var script = $$"""
            (() => {
              const style = document.createElement("style");
              style.id = {{JsonSerializer.Serialize(InjectionScriptBuilder.StyleElementId)}};
              style.dataset.codexWallpaperOwner =
                {{JsonSerializer.Serialize(InjectionScriptBuilder.Owner)}};
              style.dataset.codexWallpaperGeneration = "{{Generation}}";
              style.textContent = {{JsonSerializer.Serialize(styleSheet)}};
              document.head.append(style);
              if ({{(initializeOwnership ? "true" : "false")}}) {
                const root = document.createElement("div");
                root.id = {{JsonSerializer.Serialize(InjectionScriptBuilder.RootElementId)}};
                root.dataset.codexWallpaperOwner =
                  {{JsonSerializer.Serialize(InjectionScriptBuilder.Owner)}};
                root.dataset.codexWallpaperGeneration = "{{Generation}}";
                const overlay = document.createElement("div");
                overlay.dataset.codexWallpaperOverlay = "";
                overlay.dataset.codexWallpaperOwner =
                  {{JsonSerializer.Serialize(InjectionScriptBuilder.Owner)}};
                overlay.dataset.codexWallpaperGeneration = "{{Generation}}";
                root.append(overlay);
                document.body.append(root);
                globalThis[{{JsonSerializer.Serialize(InjectionScriptBuilder.StateProperty)}}] = {
                  cleaned: false,
                  generation: {{Generation}},
                  root,
                  overlay,
                  style,
                  glassEnabled: true,
                  advancedSurfacesEnabled: true
                };
              }
              return style.sheet?.cssRules.length > 0;
            })()
            """;

        Assert.True(await page.EvaluateExpressionAsync<bool>(script));
        Assert.True(await page.EvaluateExpressionAsync<bool>(
            "matchMedia('(forced-colors: none)').matches"));
    }

    private static string BuildStyleSheet()
    {
        var script = InjectionScriptBuilder.BuildInstall(
            new WallpaperInjectionOptions(
                Generation,
                @"C:\Wallpapers\wallpaper.png",
                1234,
                WallpaperMediaKind.Image),
            PresentationContractCatalog.CreateFullySupportedCapabilities());
        return InjectionScriptPayloadTestHelper.ExtractStyleSheet(script);
    }

    private static CompatibilityCapabilities CreateCapabilities(
        bool glassAvailable,
        bool advancedAvailable)
    {
        var declared = PresentationContractCatalog.CreateFullySupportedCapabilities();
        return declared.DowngradeWith(new CompatibilityCapabilities(
            declared.Global,
            declared.Regions,
            glassAvailable
                ? declared.Glass
                : CompatibilityCapability.Disabled(
                    CompatibilityCapabilityReasonCode.StructuralProbeFailed),
            declared.Audio,
            advancedAvailable
                ? declared.Advanced
                : CompatibilityCapability.Disabled(
                    CompatibilityCapabilityReasonCode.StructuralProbeFailed)));
    }

    private static async Task<IReadOnlyDictionary<string, ComputedStyleSnapshot>>
        ReadSnapshotsAsync(IPage page)
    {
        var snapshots = await page.EvaluateExpressionAsync<ComputedStyleSnapshot[]>(
            """
            (() => Array.from(document.querySelectorAll("[data-fixture-id]"), node => {
              const style = getComputedStyle(node);
              const before = getComputedStyle(node, "::before");
              const after = getComputedStyle(node, "::after");
              return {
                id: node.dataset.fixtureId,
                backgroundColor: style.backgroundColor,
                backgroundImage: style.backgroundImage,
                backdropFilter: style.backdropFilter || style.webkitBackdropFilter,
                zIndex: style.zIndex,
                display: style.display,
                visibility: style.visibility,
                pointerEvents: style.pointerEvents,
                beforeBackgroundColor: before.backgroundColor,
                beforeBackdropFilter:
                  before.backdropFilter || before.webkitBackdropFilter,
                beforeLeft: before.left,
                beforeRight: before.right,
                beforeTransform: before.transform,
                afterBackgroundImage: after.backgroundImage
              };
            }))()
            """);
        return snapshots.ToDictionary(snapshot => snapshot.Id, StringComparer.Ordinal);
    }

    private static Task<CssomProbe> ReadCssomProbeAsync(IPage page) =>
        page.EvaluateExpressionAsync<CssomProbe>(
            $$"""
            (() => {
              const style = document.querySelector(
                "#{{InjectionScriptBuilder.StyleElementId}}"
              );
              if (!style?.sheet) throw new Error("Missing owned stylesheet.");
              const selectors = [];
              const visit = rules => {
                for (const rule of rules) {
                  if (rule instanceof CSSStyleRule) selectors.push(rule.selectorText);
                  if (rule.cssRules) visit(rule.cssRules);
                }
              };
              visit(style.sheet.cssRules);
              const invalidSelectors = [];
              const matchedFixtureIds = new Set();
              for (const selector of selectors) {
                try {
                  for (const node of document.querySelectorAll(selector)) {
                    if (node.dataset.fixtureId) {
                      matchedFixtureIds.add(node.dataset.fixtureId);
                    }
                  }
                } catch (error) {
                  invalidSelectors.push(`${selector}: ${error}`);
                }
              }
              return {
                ruleCount: selectors.length,
                invalidSelectors,
                matchedFixtureIds: Array.from(matchedFixtureIds).sort()
              };
            })()
            """);

    private static Task<CapabilityMarkers> ReadCapabilityMarkersAsync(IPage page) =>
        page.EvaluateExpressionAsync<CapabilityMarkers>(
            $$"""
            (() => {
              const css = document.querySelector(
                "#{{InjectionScriptBuilder.StyleElementId}}"
              )?.textContent ?? "";
              return {
                glassPresent:
                  css.includes("codex-wallpaper-glass:start") &&
                  css.includes("codex-wallpaper-glass:end"),
                advancedPresent:
                  css.includes("codex-wallpaper-advanced:start") &&
                  css.includes("codex-wallpaper-advanced:end")
              };
            })()
            """);

    private static void AssertGlass(
        IReadOnlyDictionary<string, ComputedStyleSnapshot> snapshots,
        string id)
    {
        var snapshot = snapshots[id];
        Assert.NotEqual(NativeBackground, snapshot.BackgroundColor);
        Assert.NotEqual(TransparentBackground, snapshot.BackgroundColor);
        Assert.Contains("blur(", snapshot.BackdropFilter, StringComparison.Ordinal);
    }

    private static void AssertPseudoGlass(
        IReadOnlyDictionary<string, ComputedStyleSnapshot> snapshots,
        string id)
    {
        var snapshot = snapshots[id];
        Assert.NotEqual(TransparentBackground, snapshot.BeforeBackgroundColor);
        Assert.Contains("blur(", snapshot.BeforeBackdropFilter, StringComparison.Ordinal);
    }

    private static void AssertClear(
        IReadOnlyDictionary<string, ComputedStyleSnapshot> snapshots,
        string id)
    {
        Assert.Equal(TransparentBackground, snapshots[id].BackgroundColor);
    }

    private static void AssertClearWithAfter(
        IReadOnlyDictionary<string, ComputedStyleSnapshot> snapshots,
        string id)
    {
        AssertClear(snapshots, id);
        Assert.Equal("none", snapshots[id].AfterBackgroundImage);
    }

    private static void AssertNative(
        IReadOnlyDictionary<string, ComputedStyleSnapshot> snapshots,
        params string[] ids)
    {
        Assert.All(ids, id => Assert.Equal(NativeBackground, snapshots[id].BackgroundColor));
    }

    private sealed record ComputedStyleSnapshot(
        string Id,
        string BackgroundColor,
        string BackgroundImage,
        string BackdropFilter,
        string ZIndex,
        string Display,
        string Visibility,
        string PointerEvents,
        string BeforeBackgroundColor,
        string BeforeBackdropFilter,
        string BeforeLeft,
        string BeforeRight,
        string BeforeTransform,
        string AfterBackgroundImage);

    private sealed record CssomProbe(
        int RuleCount,
        string[] InvalidSelectors,
        string[] MatchedFixtureIds);

    private sealed record CapabilityMarkers(
        bool GlassPresent,
        bool AdvancedPresent);

    // Non-sensitive structures from the 26.901 packaged shell. CSS module hashes are illustrative.
    private const string Codex26901UnifiedFixture =
        $$"""
        <html class="electron-dark" data-codex-window-type="electron">
          <head>
            {{NativeStyles}}
            <style>
              ._MainContentSurface_fixture { isolation: isolate; position: relative; }
              ._MainContentSurface_fixture::before {
                content: "";
                position: absolute;
                inset: 48px 0 0;
                z-index: -10;
                background-color: rgb(41 42 43);
                pointer-events: none;
              }
            </style>
          </head>
          <body>
            <div id="root">
              <div data-app-shell-unified-tab-strip="true">
                <div><main class="_MainContentSurface_fixture" data-app-shell-main-surface="default"
                           data-fixture-id="unified-main">
                  <header data-app-shell-application-menu-bar data-app-shell-header-edge-scroll></header>
                  <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div>
                </main></div>
                <main class="_MainContentSurface_fixture" data-app-shell-main-surface="browser"
                      data-fixture-id="unified-browser">
                  <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div>
                </main>
                <main class="_MainContentSurface_fixture" data-app-shell-main-surface="default"
                      data-fixture-id="unified-without-viewport"></main>
              </div>
              <div data-app-shell-unified-tab-strip="false">
                <main class="_MainContentSurface_fixture" data-app-shell-main-surface="default"
                      data-fixture-id="regular-main">
                  <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div>
                </main>
              </div>
            </div>
            <div data-app-shell-unified-tab-strip="true">
              <main class="_MainContentSurface_fixture" data-app-shell-main-surface="default"
                    data-fixture-id="outside-app-main">
                <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div>
              </main>
            </div>
          </body>
        </html>
        """;

    private const string Codex26901TabPanelFixture =
        $$"""
        <html class="electron-dark" data-codex-window-type="electron">
          <head>{{NativeStyles}}</head>
          <body>
            <aside data-app-shell-focus-area="right-panel">
              <div class="absolute inset-x-0 bottom-0 min-h-0 min-w-0 overflow-visible top-0">
                <div class="absolute inset-0 min-h-0 min-w-0 overflow-hidden">
                  <div class="absolute top-0 bottom-0 left-0 min-w-0 bg-[var(--app-shell-panel-background,var(--color-surface))]"
                       data-fixture-id="new-panel-shell">
                    <div class="h-full min-h-0 min-w-0 overflow-hidden">
                      <div data-app-shell-tabs="true" class="isolate flex h-full min-h-0 flex-col">
                        <div class="h-toolbar-pane isolate flex bg-[var(--app-shell-panel-background,var(--color-surface))]"
                             data-fixture-id="new-panel-toolbar">
                          <div data-app-shell-tab-strip-controller="right">
                            <button class="bg-[var(--app-shell-panel-background,var(--color-surface))]"
                                    data-fixture-id="new-panel-selected-tab"></button>
                          </div>
                        </div>
                        <div class="relative flex min-h-0 flex-1 flex-col bg-[var(--app-shell-panel-background,var(--color-surface))]"
                             data-fixture-id="new-panel-content-wrapper">
                          <div role="tabpanel" data-app-shell-tab-panel-controller="right"
                               class="relative min-h-0 flex-1 outline-none">
                            <div class="bg-surface" data-fixture-id="new-panel-browser-content"></div>
                            <div class="monaco-editor bg-surface" data-fixture-id="new-panel-editor"></div>
                            <div class="relative flex min-h-0 flex-1 flex-col bg-[var(--app-shell-panel-background,var(--color-surface))]"
                                 data-fixture-id="new-panel-nested-wrapper"></div>
                          </div>
                        </div>
                        <div class="bg-[var(--app-shell-panel-background,var(--color-surface))]"
                             data-fixture-id="new-panel-unrelated-child"></div>
                      </div>
                    </div>
                  </div>
                </div>
              </div>
            </aside>
          </body>
        </html>
        """;

    // 26.924 packaged shell structure; no account content or CSS module hashes.
    private const string Codex26924LayoutFixture =
        $$"""
        <html class="electron-dark" data-codex-window-type="electron">
          <head>
            {{NativeStyles}}
            <style>
              body { margin: 0; }
              [data-app-shell-frame] { position: relative; width: 100%; }
              [data-app-shell-workspace-row] { display: flex; height: 400px; }
              .app-shell-left-panel { width: 180px; }
              [data-app-shell-unified-tab-strip] { display: contents; }
              main { position: relative; flex: 1; min-width: 0; }
              .workspace-content { position: relative; isolation: isolate; display: flex; overflow: hidden; height: 300px; }
              .workspace-content::before {
                content: ""; position: absolute; inset: 48px 0 0; z-index: -10;
                pointer-events: none; background-color: rgb(41 42 43);
              }
            </style>
          </head>
          <body>
            <div id="root">
              <div data-app-shell-frame="true" data-app-shell-page-surface="true" data-fixture-id="page-frame" data-layout-probe>
                <div data-app-shell-workspace-row="true">
                  <aside class="app-shell-left-panel" data-app-shell-left-panel-appearance="default" data-fixture-id="page-sidebar">
                    <div><div class="relative flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden sidebar-navigation" data-fixture-id="page-sidebar-navigation">
                      <button data-fixture-id="sidebar-card">Navigation action</button>
                      <div class="sidebar-navigation" data-fixture-id="nested-navigation"></div>
                    </div></div>
                  </aside>
                  <div data-app-shell-unified-tab-strip="true" data-app-shell-page-surface="true" data-fixture-id="page-workspace">
                    <div><main data-app-shell-main-surface="default" data-layout-probe>
                      <header data-app-shell-application-menu-bar data-app-shell-header-edge-scroll>
                        <div data-app-shell-main-titlebar="true" data-testid="app-shell-header-context-menu-surface">
                          <div data-app-shell-page-header="true" data-app-shell-titlebar-content="true" data-fixture-id="page-overlay-header">
                            <div data-app-shell-overlay-page-header><button data-fixture-id="header-control">Header action</button></div>
                          </div>
                        </div>
                      </header>
                      <div class="workspace-content relative isolate flex min-h-0 flex-1 overflow-hidden" data-fixture-id="workspace-underlay" data-layout-probe>
                        <div data-app-shell-main-content-layout="default" data-app-shell-right-panel-full-width="false">
                          <div data-app-shell-thread-edge-divider="false">
                            <div data-app-shell-main-content-top-fade="visible">
                              <div class="pointer-events-none _MainContentTopFade_fixture" aria-hidden="true" data-native-fade data-fixture-id="nested-top-fade"></div>
                              <div data-fixture-id="content-card">
                                <div class="_MainContentTopFade_fixture" data-native-fade data-fixture-id="content-fade"></div>
                                <div class="workspace-content relative isolate flex min-h-0 flex-1 overflow-hidden" data-fixture-id="nested-underlay">
                                  <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div>
                                </div>
                              </div>
                            </div>
                          </div>
                        </div>
                      </div>
                      <div data-app-shell-page-header="true" data-app-shell-titlebar-content="true" data-fixture-id="unreviewed-page-header">
                        <div data-app-shell-overlay-page-header></div>
                      </div>
                      <div class="_MainContentTopFade_fixture" data-native-fade data-fixture-id="unreviewed-top-fade"></div>
                      <div class="workspace-content relative isolate flex min-h-0 flex-1 overflow-hidden" data-fixture-id="missing-viewport-underlay"></div>
                    </main></div>
                  </div>
                </div>
              </div>
              <div data-app-shell-frame="true" data-app-shell-page-surface="false" data-app-shell-workspace-tab-chrome data-fixture-id="tab-frame">
                <main data-app-shell-main-surface="default"><div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div></main>
              </div>
              <div data-app-shell-page-surface="true" data-fixture-id="untyped-frame">
                <main data-app-shell-main-surface="default"><div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div></main>
              </div>
              <div data-app-shell-frame="true" data-app-shell-page-surface="true" data-fixture-id="browser-frame">
                <div data-app-shell-unified-tab-strip="true"><main data-app-shell-main-surface="browser">
                  <div class="workspace-content relative isolate flex min-h-0 flex-1 overflow-hidden" data-fixture-id="browser-underlay">
                    <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div>
                  </div>
                </main></div>
              </div>
              <div data-app-shell-unified-tab-strip="false"><main data-app-shell-main-surface="default">
                <div class="workspace-content relative isolate flex min-h-0 flex-1 overflow-hidden" data-fixture-id="non-unified-underlay">
                  <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div>
                </div>
              </main></div>
            </div>
            <div data-app-shell-frame="true" data-app-shell-page-surface="true" data-fixture-id="outside-frame">
              <div data-app-shell-unified-tab-strip="true"><main data-app-shell-main-surface="default">
                <div class="workspace-content relative isolate flex min-h-0 flex-1 overflow-hidden" data-fixture-id="outside-underlay">
                  <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div>
                </div>
              </main></div>
            </div>
          </body>
        </html>
        """;

    // 26.1007.21434 packaged structure. The new sidebar owner has no relative class.
    private const string Codex261007SidebarFixture =
        $$"""
        <html class="electron-dark">
          <head>
            {{NativeStyles}}
            <style>
              :root { --color-surface: rgb(41 42 43); }
              .electron-light { --color-surface: rgb(246 246 247); }
              [data-app-shell-frame="true"][data-app-shell-page-surface="true"]
                [data-slate-sidebar-content="true"]:not(.sidebar-navigation .sidebar-navigation) {
                background-color: color-mix(in oklab, var(--color-surface) 65%, transparent);
              }
            </style>
          </head>
          <body>
            <div id="root">
              <div data-app-shell-frame="true" data-app-shell-page-surface="true">
                <aside class="app-shell-left-panel" data-app-shell-left-panel-appearance="default" data-fixture-id="slate-sidebar">
                  <div data-slate-sidebar-content="true" class="flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden sidebar-navigation" data-fixture-id="slate-content">
                    <div class="flex min-h-0 min-w-0 flex-1 flex-col">
                      <div data-slate-sidebar-content="true" class="relative flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden sidebar-navigation" data-fixture-id="slate-nested-navigation">
                        <button data-fixture-id="slate-action">Navigation action</button>
                      </div>
                    </div>
                  </div>
                  <div class="flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden sidebar-navigation" data-fixture-id="unmarked-slate-content"></div>
                  <div data-slate-sidebar-content="false" class="flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden sidebar-navigation" data-fixture-id="false-slate-content"></div>
                </aside>
              </div>
              <aside class="app-shell-left-panel" data-app-shell-left-panel-appearance="default">
                <div data-slate-sidebar-content="true" class="flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden sidebar-navigation" data-fixture-id="outside-slate-content"></div>
              </aside>
            </div>
          </body>
        </html>
        """;

    // The fade stays in the transcript spacer; the surface moves to its sibling absolute footer.
    private const string Codex261007ComposerFixture =
        $$"""
        <html class="electron-dark">
          <head>
            {{NativeStyles}}
            <style>
              body { margin: 0; }
              [data-request-input-activity-root] { position: relative; height: 320px; }
              .thread-scroll-container { display: flex; flex-direction: column; height: 100%; overflow-y: auto; }
              [class~="[container-name:thread-content]"] { display: flex; flex-direction: column; min-height: 100%; }
              [class~="sticky"] { position: sticky; bottom: 0; height: 80px; margin-top: auto; }
              [class~="pointer-events-none"] { pointer-events: none; }
              [class~="absolute"] { position: absolute; left: 0; right: 0; }
              [class~="-top-8"] { top: -32px; }
              [class~="bottom-0"] { bottom: 0; }
              [class~="h-8"] { height: 32px; }
              [class~="mt-8"] { margin-top: 32px; }
              [class~="z-0"] { z-index: 0; }
              [class~="z-10"] { z-index: 10; }
              [class~="z-20"] { z-index: 20; }
              [data-pip-obstacle="thread-footer"], .composer-disclaimer-above { position: relative; pointer-events: auto; }
              [data-fixture-id$="split-composer"] { position: relative; height: 64px; }
              [data-native-fade] { background-color: transparent; }
            </style>
          </head>
          <body>
            <div id="root"><main data-app-shell-main-surface="default">
              <div data-request-input-activity-root="true" class="group/thread-scroll-layout relative h-full flex-1" data-layout-probe>
                <div class="thread-scroll-container overflow-x-hidden overflow-y-auto h-full flex flex-col" data-layout-probe>
                  <div class="[container-type:inline-size] flex min-h-full shrink-0 flex-col justify-start overflow-x-clip [container-name:thread-content]">
                    <div data-mcp-app-portal-target="true" data-thread-user-message-navigation-content="true" class="relative flex flex-1 shrink-0 flex-col">
                      <article data-fixture-id="split-content-card">Conversation content</article>
                    </div>
                    <div aria-hidden="true" class="pointer-events-none sticky bottom-0 z-10 mt-auto w-full shrink-0" data-layout-probe>
                      <div aria-hidden="true" class="pointer-events-none absolute inset-x-0 -top-8 z-0 h-8 bg-gradient-to-t from-surface extension:from-surface-secondary" data-native-fade data-fixture-id="split-fade" data-layout-probe></div>
                    </div>
                  </div>
                  <div data-thread-scroll-footer="true" class="pointer-events-none absolute inset-x-0 z-20 bottom-0 pb-(--thread-composer-bottom-inset)" data-layout-probe>
                    <div aria-hidden="true" class="pointer-events-none absolute inset-x-0 -top-8 z-0 bottom-0 mt-8 bg-surface extension:bg-surface-secondary" data-fixture-id="split-surface" data-layout-probe></div>
                    <div class="relative z-10 flex flex-col" data-pip-obstacle="thread-footer">
                      <div class="composer-disclaimer-above relative">
                        <div aria-hidden="true" class="pointer-events-none absolute inset-x-0 -top-8 z-0 bottom-0 mt-8 bg-surface extension:bg-surface-secondary" data-fixture-id="split-disclaimer-surface"></div>
                        <div class="relative" data-fixture-id="split-disclaimer-text">Composer notice</div>
                      </div>
                      <div data-codex-composer-root class="bg-surface" data-fixture-id="split-composer" data-layout-probe>
                        <button data-fixture-id="split-send-button" data-layout-probe>Send</button>
                        <div aria-hidden="true" class="pointer-events-none absolute inset-x-0 -top-8 z-0 bottom-0 mt-8 bg-surface" data-fixture-id="split-nested-surface"></div>
                      </div>
                    </div>
                  </div>
                </div>
              </div>
            </main></div>
          </body>
        </html>
        """;

    private const string NativeStyles =
        """
        <style>
          [data-fixture-id] {
            background-color: rgb(41 42 43);
            background-image: none;
            -webkit-backdrop-filter: none;
            backdrop-filter: none;
            border-color: rgb(90 91 92);
            box-shadow: none;
          }
          [data-native-fade] {
            background-image: linear-gradient(to bottom, rgb(41 42 43), transparent);
          }
          [data-native-sticky]::after {
            content: "";
            position: absolute;
            inset: 100% 0 auto;
            height: 32px;
            background-image: linear-gradient(to bottom, rgb(41 42 43), transparent);
          }
        </style>
        """;

    private const string ShellFixture =
        $$"""
        <html class="electron-dark"
              data-codex-window-type="electron"
              data-codex-window-chrome="application-menu">
          <head>{{NativeStyles}}</head>
          <body>
            <div id="root">
              <div>
                <div data-fixture-id="top-app-bar">
                  <div role="menubar" data-orientation="horizontal"></div>
                </div>
                <div data-fixture-id="wrong-orientation-topbar">
                  <div role="menubar" data-orientation="vertical"></div>
                </div>
                <main>
                  <header data-app-shell-application-menu-bar
                          data-app-shell-header-edge-scroll
                          data-fixture-id="edge-scroll-header">
                    <div data-testid="app-shell-header-context-menu-surface"
                         data-fixture-id="main-header-context"></div>
                  </header>
                  <header class="_Header_fixture"
                          data-fixture-id="css-module-header-without-data-markers"></header>
                </main>
              </div>
            </div>

            <aside data-app-shell-focus-area="left-panel"
                   data-fixture-id="left-panel-lookalike"></aside>

            <aside data-app-shell-focus-area="right-panel">
              <div>
                <div class="bg-token-main-surface-primary"
                     data-fixture-id="right-panel-glass-shell">
                  <div class="bg-token-main-surface-primary"
                       data-app-shell-tabs="true"
                       data-fixture-id="current-tabs-root">
                    <div class="bg-token-main-surface-primary"
                         data-fixture-id="current-toolbar">
                      <div data-app-shell-tab-strip-controller="right">
                        <button class="bg-token-main-surface-primary"
                                data-fixture-id="current-selected-tab"></button>
                      </div>
                    </div>
                    <div role="tabpanel"
                         data-app-shell-tab-panel-controller="right">
                      <div class="bg-token-main-surface-primary"
                           data-fixture-id="file-layout-shell">
                        <div class="monaco-editor bg-token-main-surface-primary"
                             data-fixture-id="editor-surface"></div>
                        <div class="bg-token-main-surface-primary"
                             data-diff-view="unified"
                             data-fixture-id="diff-surface"></div>
                        <pre class="bg-token-main-surface-primary"
                             data-fixture-id="code-surface"><code>code</code></pre>
                        <table class="bg-token-main-surface-primary"
                               data-fixture-id="table-surface"><tbody></tbody></table>
                        <div class="bg-token-main-surface-primary"
                             data-popcorn-root
                             data-fixture-id="popcorn-surface"></div>
                      </div>
                      <section>
                        <div class="relative rounded-lg bg-token-main-surface-primary"
                             data-fixture-id="markdown-shell-legacy">
                          <article class="markdown"></article>
                        </div>
                        <div class="relative rounded-lg bg-token-main-surface-primary"
                             data-fixture-id="markdown-shell-module">
                          <article class="_markdownContent_fixture"></article>
                        </div>
                        <div class="relative rounded-lg bg-token-main-surface-primary"
                             data-fixture-id="markdown-substring-near-miss">
                          <article class="prefix_markdownContent_fixture"></article>
                        </div>
                        <div class="relative rounded-lg bg-token-main-surface-primary"
                             data-fixture-id="rounded-surface-without-markdown"></div>
                      </section>
                    </div>
                  </div>
                </div>
              </div>
            </aside>

            <aside data-app-shell-focus-area="right-panel">
              <div><div><div class="bg-token-main-surface-primary"
                   data-fixture-id="right-panel-near-miss">
                <div><div role="tabpanel"
                          data-app-shell-tab-panel-controller="right"></div></div>
              </div></div></div>
            </aside>

            <aside data-app-shell-focus-area="right-panel">
              <div>
                <div class="bg-token-main-surface-primary"
                     data-fixture-id="launcher-glass-shell">
                  <div class="bg-token-main-surface-primary"
                       data-app-shell-tabs="true"
                       data-fixture-id="launcher-tabs-root">
                    <div class="bg-token-main-surface-primary"
                         data-fixture-id="launcher-toolbar"></div>
                    <div class="bg-token-main-surface-primary"
                         data-fixture-id="launcher-scroll-content">
                      <button class="bg-token-main-surface-secondary"
                              data-fixture-id="launcher-review-card"></button>
                    </div>
                  </div>
                </div>
              </div>
            </aside>

            <aside data-app-shell-focus-area="left-panel">
              <div><div class="bg-token-main-surface-primary"
                        data-fixture-id="left-launcher-glass-shell">
                <div data-app-shell-tabs="true"></div>
              </div></div>
            </aside>
            <aside data-app-shell-focus-area="right-panel">
              <div><div class="bg-token-main-surface-primary"
                        data-fixture-id="wrong-controller-glass-shell">
                <div data-app-shell-tabs="true">
                  <div role="tabpanel"
                       data-app-shell-tab-panel-controller="left"></div>
                </div>
              </div></div>
            </aside>
            <aside data-app-shell-focus-area="right-panel">
              <div><div class="bg-token-main-surface-primary">
                <div data-app-shell-tabs="true">
                  <div role="tabpanel"
                       data-app-shell-tab-panel-controller="right">
                    <div>
                      <div class="monaco-editor bg-token-main-surface-primary"
                           data-fixture-id="populated-editor-surface"></div>
                    </div>
                  </div>
                </div>
              </div></div>
            </aside>

            <aside data-app-shell-focus-area="right-panel">
              <div class="absolute inset-x-0 bottom-0 min-h-0 min-w-0 overflow-visible top-0">
                <div class="absolute inset-0 min-h-0 min-w-0 overflow-hidden">
                  <div class="absolute top-0 bottom-0 left-0 min-w-0 bg-[var(--app-shell-panel-background,var(--color-surface))]"
                       data-fixture-id="current-right-panel-glass-shell">
                    <div class="isolate flex h-full min-h-0 flex-col bg-[var(--app-shell-panel-background,var(--color-surface))]"
                         data-app-shell-tabs="true"
                         data-fixture-id="current-right-tabs-root">
                      <div class="bg-[var(--app-shell-panel-background,var(--color-surface))]"
                           data-fixture-id="current-right-toolbar">
                        <div data-app-shell-tab-strip-controller="right"></div>
                      </div>
                       <div role="tabpanel"
                            data-app-shell-tab-panel-controller="right">
                         <div class="bg-[var(--app-shell-panel-background,var(--color-surface))]"
                              data-fixture-id="current-right-content">
                           <div class="bg-surface"
                                data-fixture-id="current-active-browser-content-surface"></div>
                         </div>
                         <div class="flex h-full min-h-0 flex-col overflow-x-hidden overflow-y-auto bg-surface p-2 select-none"
                              data-fixture-id="current-browser-launcher-empty-scroll-surface">
                           <div class="flex w-full flex-1 flex-col justify-center">
                             <div class="sticky top-0 z-10 flex flex-col gap-6 bg-surface"
                                  data-fixture-id="current-browser-launcher-empty-sticky-surface">
                               <button class="bg-primary-soft-alpha"
                                       data-fixture-id="current-browser-launcher-review-card"></button>
                             </div>
                           </div>
                         </div>
                       </div>
                    </div>
                  </div>
                </div>
              </div>
            </aside>

            <aside data-app-shell-focus-area="right-panel">
              <div class="absolute inset-x-0 bottom-0 min-h-0 min-w-0 overflow-visible top-0">
                <div class="absolute inset-0 min-h-0 min-w-0 overflow-hidden">
                  <div class="absolute top-0 bottom-0 left-0 min-w-0 bg-[var(--app-shell-panel-background,var(--color-surface))]"
                       data-fixture-id="current-launcher-glass-shell">
                    <div class="isolate flex h-full min-h-0 flex-col bg-[var(--app-shell-panel-background,var(--color-surface))]"
                         data-app-shell-tabs="true"
                         data-fixture-id="current-launcher-tabs-root">
                       <div class="bg-[var(--app-shell-panel-background,var(--color-surface))]"
                            data-fixture-id="current-launcher-toolbar"></div>
                       <div class="relative min-h-0 flex-1">
                         <div class="flex h-full min-h-0 flex-col overflow-x-hidden overflow-y-auto bg-surface p-2 select-none"
                              data-fixture-id="current-launcher-empty-scroll-surface">
                           <div class="flex w-full flex-1 flex-col justify-center">
                             <div class="sticky top-0 z-10 flex flex-col gap-6 bg-surface"
                                  data-fixture-id="current-launcher-empty-sticky-surface">
                               <button class="bg-primary-soft-alpha"
                                       data-fixture-id="current-launcher-review-card"></button>
                             </div>
                           </div>
                         </div>
                       </div>
                    </div>
                  </div>
                </div>
              </div>
            </aside>

            <aside data-app-shell-focus-area="right-panel">
              <div class="absolute inset-x-0 bottom-0 min-h-0 min-w-0 overflow-visible top-0">
                <div class="absolute inset-0 min-h-0 min-w-0 overflow-hidden">
                  <div class="absolute top-0 bottom-0 left-0 min-w-0 bg-[var(--app-shell-panel-background,var(--color-surface))]"
                       data-fixture-id="current-right-panel-wrong-controller">
                    <div class="isolate flex h-full min-h-0 flex-col bg-[var(--app-shell-panel-background,var(--color-surface))]"
                         data-app-shell-tabs="true">
                      <div role="tabpanel"
                           data-app-shell-tab-panel-controller="left"></div>
                    </div>
                  </div>
                </div>
              </div>
            </aside>

            <div data-browser-sidebar-webview-host-root
                 data-fixture-id="browser-host-current"></div>
            <div data-browser-sidebar-webview-host-root
                 data-fixture-id="browser-host-current-hidden"
                 style="display:none"></div>
            <div data-browser-sidebar-webview
                 data-app-shell-focus-area="right-panel"
                 data-fixture-id="browser-host-legacy"></div>
            <section><div data-browser-sidebar-webview-host-root
                          data-fixture-id="browser-host-current-nested"></div></section>
            <div data-browser-sidebar-webview
                 data-fixture-id="browser-host-legacy-near-miss"></div>
          </body>
        </html>
        """;

    private const string AdvancedFixture =
        $$"""
        <html class="electron-dark">
          <head>{{NativeStyles}}</head>
          <body>
            <main>
              <div data-app-shell-main-content-top-fade
                   data-native-fade
                   data-fixture-id="main-content-top-fade"></div>
              <div class="thread-scroll-container">
                <div class="bg-gradient-to-t from-token-main-surface-primary via-token-main-surface-primary"
                     data-native-fade
                     data-fixture-id="composer-surface-fade"></div>
                <div class="flex min-h-full flex-col">
                  <div class="sticky bottom-0 z-10 mt-auto w-full shrink-0">
                    <div aria-hidden="true"
                         class="pointer-events-none absolute inset-x-0 bottom-0 z-0 h-full bg-gradient-to-t from-surface via-surface extension:from-surface-secondary extension:via-surface-secondary"
                         data-native-fade
                         data-fixture-id="current-thread-bottom-fade"></div>
                  </div>
                </div>
                <div data-thread-scroll-footer="true"
                     data-fixture-id="current-thread-bottom-chrome"></div>
                <div class="sticky bottom-0 z-10 mt-auto w-full shrink-0">
                  <div aria-hidden="true"
                       class="pointer-events-none absolute inset-x-0 bottom-0 z-0 h-full bg-gradient-to-t from-accent via-accent"
                       data-native-fade
                       data-fixture-id="current-thread-bottom-fade-other-token"></div>
                </div>
              </div>
              <div class="thread-scroll-container">
                <div class="sticky bottom-0 z-10 mt-auto w-full shrink-0">
                  <div aria-hidden="true"
                       class="pointer-events-none absolute inset-x-0 bottom-0 z-0 h-full bg-gradient-to-t from-surface via-surface extension:from-surface-secondary extension:via-surface-secondary"
                       data-native-fade
                       data-fixture-id="current-thread-bottom-fade-without-footer"></div>
                </div>
              </div>
              <div class="sticky bottom-0 z-10 mt-auto w-full shrink-0">
                <div aria-hidden="true"
                     class="pointer-events-none absolute inset-x-0 bottom-0 z-0 h-full bg-gradient-to-t from-surface via-surface extension:from-surface-secondary extension:via-surface-secondary"
                     data-native-fade
                     data-fixture-id="current-thread-bottom-fade-outside-thread"></div>
              </div>
              <div data-codex-composer-root>
                <div data-above-composer-portal>
                  <div data-in-progress-fixed-content>
                    <div class="absolute inset-x-0 bottom-1 flex min-h-7 items-center justify-center gap-2 pb-1">
                      <button data-fixture-id="changed-files-summary-button"></button>
                      <div class="pointer-events-none absolute inset-x-0 -bottom-1 h-7 bg-gradient-to-t from-token-main-surface-primary to-transparent"
                           data-native-fade
                           data-fixture-id="changed-files-composer-fade"></div>
                    </div>
                  </div>
                </div>
                <div data-fixture-id="composer-surface-chrome"></div>
              </div>

              <div data-content-search-unit-key="fallback-only">
                <h4 class="sr-only select-none"></h4>
                <div class="group flex min-w-0 flex-col"
                     data-fixture-id="fallback-assistant-message">
                  <div data-selected-text-overlay-target></div>
                </div>
              </div>
              <div data-response-annotation-conversation="conversation"
                   data-response-annotation-target="response"
                   data-fixture-id="annotated-assistant-message"></div>
              <div data-user-message-bubble="true"
                   data-fixture-id="user-message-bubble"></div>

              <div data-content-search-unit-key="assistant-current-regular">
                <div class="group flex min-w-0 flex-col"
                     data-fixture-id="codex-current-regular-assistant">
                  <div class="_MarkdownRoot_fixture"
                       data-selected-text-overlay-target=""
                       data-markdown-text-style="assistant-message">
                    Current Codex assistant response
                  </div>
                </div>
              </div>

              <div data-content-search-unit-key="assistant-current-wide-table">
                <div class="group flex min-w-0 flex-col"
                     data-fixture-id="codex-current-wide-table-message">
                  <div class="_MarkdownRoot_fixture"
                       data-selected-text-overlay-target=""
                       data-markdown-text-style="assistant-message">
                    <div class="_TableContainer_fixture"
                         data-markdown-table="true"
                         data-wide-block="">
                      <div class="_TableScroller_fixture">
                        <div class="_TableWrapper_fixture">
                          <table class="_Table_fixture"></table>
                        </div>
                      </div>
                    </div>
                  </div>
                </div>
              </div>

              <div data-content-search-unit-key="assistant-current-narrow-table">
                <div class="group flex min-w-0 flex-col"
                     data-fixture-id="codex-current-narrow-table-message">
                  <div class="_MarkdownRoot_fixture"
                       data-selected-text-overlay-target=""
                       data-markdown-text-style="assistant-message">
                    <div class="_TableContainer_fixture" data-markdown-table="true">
                      <div class="_TableScroller_fixture">
                        <div class="_TableWrapper_fixture">
                          <table class="_Table_fixture"></table>
                        </div>
                      </div>
                    </div>
                  </div>
                </div>
              </div>

              <div data-content-search-unit-key="non-assistant-current">
                <div class="group flex min-w-0 flex-col"
                     data-fixture-id="codex-current-non-assistant-markdown">
                  <div class="_MarkdownRoot_fixture"
                       data-selected-text-overlay-target=""
                       data-markdown-text-style="user-message">
                    Not an assistant message
                  </div>
                </div>
              </div>

              <div data-content-search-unit-key="wide-fallback">
                <h4 class="sr-only select-none"></h4>
                <div class="group flex min-w-0 flex-col"
                     data-fixture-id="wide-fallback-assistant">
                  <div data-selected-text-overlay-target></div>
                  <div class="_tableContainer_fixture _tableWideBlock_fixture">
                    <div class="_tableScroller_fixture">
                      <div class="_tableWrapper_fixture">
                        <table class="_table_fixture"></table>
                      </div>
                    </div>
                  </div>
                </div>
              </div>
              <div dir="rtl"
                   data-response-annotation-conversation="conversation-rtl"
                   data-response-annotation-target="response-rtl"
                   data-fixture-id="wide-annotated-assistant-rtl">
                <div class="_tableContainer_fixture _tableWideBlock_fixture">
                  <div class="_tableScroller_fixture">
                    <div class="_tableWrapper_fixture">
                      <table class="_table_fixture"></table>
                    </div>
                  </div>
                </div>
              </div>

              <article data-fixture-id="ordinary-selected-text-container">
                <div data-selected-text-overlay-target></div>
              </article>
              <div data-content-search-unit-key="non-adjacent">
                <h4 class="sr-only select-none"></h4><span></span>
                <div class="group flex min-w-0 flex-col"
                     data-fixture-id="non-adjacent-assistant-lookalike">
                  <div data-selected-text-overlay-target></div>
                </div>
              </div>
              <div data-content-search-unit-key="wrong-heading">
                <h4 class="select-none"></h4>
                <div class="group flex min-w-0 flex-col"
                     data-fixture-id="assistant-heading-without-sr-only">
                  <div data-selected-text-overlay-target></div>
                </div>
              </div>
              <div data-content-search-unit-key="wrong-wrapper">
                <h4 class="sr-only select-none"></h4>
                <div data-fixture-id="assistant-wrapper-without-required-classes">
                  <div data-selected-text-overlay-target></div>
                </div>
              </div>
              <div data-content-search-unit-key="nested-target">
                <h4 class="sr-only select-none"></h4>
                <div class="group flex min-w-0 flex-col"
                     data-fixture-id="assistant-target-not-direct-child">
                  <section><div data-selected-text-overlay-target></div></section>
                </div>
              </div>
              <article data-fixture-id="wide-table-outside-assistant">
                <div class="_tableContainer_fixture _tableWideBlock_fixture">
                  <div class="_tableScroller_fixture"><div class="_tableWrapper_fixture">
                    <table class="_table_fixture"></table>
                  </div></div>
                </div>
              </article>
              <article data-fixture-id="codex-current-wide-table-outside-assistant">
                <div class="_TableContainer_fixture"
                     data-markdown-table="true"
                     data-wide-block="">
                  <div class="_TableScroller_fixture"><div class="_TableWrapper_fixture">
                    <table class="_Table_fixture"></table>
                  </div></div>
                </div>
              </article>
              <table data-fixture-id="ordinary-table"></table>
              <div data-local-conversation-item-target-ids
                   data-fixture-id="activity-surface"></div>
            </main>
            <aside>
              <div data-content-search-unit-key="outside-main">
                <h4 class="sr-only select-none"></h4>
                <div class="group flex min-w-0 flex-col"
                     data-fixture-id="assistant-message-outside-main">
                  <div data-selected-text-overlay-target></div>
                </div>
              </div>
            </aside>
          </body>
        </html>
        """;

    private const string RouteFixture =
        $$"""
        <html class="electron-dark">
          <head>{{NativeStyles}}</head>
          <body>
            <div class="sticky z-30 bg-token-main-surface-primary"
                 data-native-sticky data-fixture-id="plugins-search-sticky">
              <input id="plugins-page-search">
            </div>
            <div class="sticky z-30 bg-token-main-surface-primary"
                 data-native-sticky data-fixture-id="plugins-search-sticky-wrong-id">
              <input id="plugins-page-search-near-miss">
            </div>
            <article data-fixture-id="plugins-featured-card"></article>

            <div class="sticky z-30 bg-token-main-surface-primary"
                 data-native-sticky data-fixture-id="scheduled-search-sticky">
              <input id="scheduled-page-search">
            </div>
            <div class="sticky z-30 bg-token-main-surface-primary"
                 data-native-sticky data-fixture-id="scheduled-search-sticky-wrong-id">
              <input id="scheduled-page-search-near-miss">
            </div>
            <article data-fixture-id="scheduled-task-row"></article>

            <div class="flex h-full min-h-0 flex-col bg-token-main-surface-primary"
                 data-fixture-id="sites-route-root">
              <div class="sticky z-30 bg-token-main-surface-primary"
                   data-native-sticky data-fixture-id="sites-search-sticky">
                <input id="appgen-site-search">
              </div>
              <article data-fixture-id="sites-card"></article>
            </div>
            <div class="flex h-full min-h-0 flex-col bg-token-main-surface-primary"
                 data-fixture-id="sites-route-root-wrong-id">
              <input id="appgen-site-search-near-miss">
            </div>
            <section><div class="sticky z-30 bg-token-main-surface-primary"
                          data-native-sticky
                          data-fixture-id="sites-search-sticky-outside-route">
              <input id="appgen-site-search">
            </div></section>

            <main>
              <div class="flex h-full min-h-0 w-full flex-col bg-token-main-surface-primary"
                   data-fixture-id="pull-request-list-root">
                <div class="sticky z-30 bg-token-main-surface-primary"
                     data-native-sticky data-fixture-id="pull-request-search-sticky">
                  <input id="pull-request-inbox-search">
                </div>
                <article data-fixture-id="pull-request-card"></article>
              </div>
              <aside data-app-shell-focus-area="right-panel">
                <div class="absolute inset-0 min-h-0 min-w-0 overflow-hidden">
                  <div class="absolute top-0 bottom-0 left-0 min-w-0 bg-token-main-surface-primary"
                       data-fixture-id="pull-request-detail-shell">
                    <div class="h-full min-h-0 min-w-0 overflow-hidden"><div class="h-full">
                      <section class="h-full min-h-0 min-w-0 bg-token-main-surface-primary"
                               data-fixture-id="pull-request-detail-section">
                        <div class="@container/app-shell-detail-panel flex h-full min-h-0 flex-col bg-token-main-surface-primary"
                             data-fixture-id="pull-request-detail-root">
                          <div class="monaco-editor" data-fixture-id="pull-request-editor"></div>
                          <div data-diff-view data-fixture-id="pull-request-diff"></div>
                          <pre data-fixture-id="pull-request-code"></pre>
                        </div>
                        <div class="@container/app-shell-detail-pane flex h-full min-h-0 flex-col bg-token-main-surface-primary"
                             data-fixture-id="pull-request-detail-root-near-miss"></div>
                      </section>
                    </div></div>
                  </div>
                </div>
              </aside>
              <aside data-app-shell-focus-area="right-panel">
                <div class="absolute inset-0 min-h-0 min-w-0 overflow-hidden">
                  <div class="absolute top-0 bottom-0 left-0 min-w-0 bg-token-main-surface-primary"
                       data-fixture-id="pull-request-ordinary-tab-shell">
                    <div role="tabpanel" data-app-shell-tab-panel-controller="right"></div>
                  </div>
                </div>
              </aside>
            </main>
            <div class="flex h-full min-h-0 w-full flex-col bg-token-main-surface-primary"
                 data-fixture-id="pull-request-list-root-wrong-id">
              <input id="pull-request-inbox-search-near-miss">
            </div>

            <div class="relative isolate flex max-h-full min-h-0 w-full flex-1">
              <aside class="app-shell-left-panel"><button data-settings-panel-slug="general"></button></aside>
              <main data-app-shell-main-surface="default">
                <div class="relative isolate flex min-h-0 flex-1 overflow-hidden">
                  <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width>
                    <div data-app-shell-thread-edge-divider>
                      <div class="relative flex min-h-0 flex-1">
                        <div class="h-full min-h-0 min-w-0 flex-1">
                          <div class="h-full min-w-0 overflow-visible">
                            <div class="flex h-full min-h-0 flex-col electron:overflow-hidden electron:bg-token-main-surface-primary electron:elevation-prominent windows:rounded-tl-lg"
                                 data-fixture-id="settings-content-canvas">
                              <section data-fixture-id="settings-permissions-card"></section>
                              <section data-fixture-id="settings-general-card"></section>
                            </div>
                          </div>
                        </div>
                      </div>
                    </div>
                  </div>
                </div>
              </main>
            </div>
            <div class="relative isolate flex max-h-full min-h-0 w-full flex-1">
              <aside class="app-shell-left-panel">
                <button data-settings-panel-slug="browser-use"></button>
              </aside>
              <div>
                <main data-app-shell-main-surface="browser">
                  <div class="relative isolate flex min-h-0 flex-1 overflow-hidden">
                    <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width>
                      <div data-app-shell-thread-edge-divider>
                        <div class="relative flex min-h-0 flex-1">
                          <div class="h-full min-h-0 min-w-0 flex-1">
                            <div class="h-full min-w-0 overflow-visible">
                              <div class="flex h-full min-h-0 flex-col electron:overflow-hidden electron:bg-surface electron:elevation-prominent windows:rounded-tl-lg"
                                   data-fixture-id="settings-current-browser-canvas"></div>
                            </div>
                          </div>
                        </div>
                      </div>
                    </div>
                  </div>
                </main>
              </div>
            </div>
            <div class="relative isolate flex max-h-full min-h-0 w-full flex-1">
              <aside class="app-shell-left-panel">
                <button data-settings-panel-slug="browser-use"></button>
              </aside>
              <div>
                <main data-app-shell-main-surface="default">
                  <div class="relative isolate flex min-h-0 flex-1 overflow-hidden">
                    <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width>
                      <div data-app-shell-thread-edge-divider>
                        <div class="relative flex min-h-0 flex-1">
                          <div class="h-full min-h-0 min-w-0 flex-1">
                            <div class="h-full min-w-0 overflow-visible">
                              <div class="flex h-full min-h-0 flex-col electron:overflow-hidden electron:bg-surface electron:elevation-prominent windows:rounded-tl-lg"
                                   data-fixture-id="settings-current-content-canvas">
                                <section data-fixture-id="settings-current-card"></section>
                              </div>
                            </div>
                          </div>
                        </div>
                      </div>
                    </div>
                  </div>
                </main>
              </div>
            </div>
            <div class="relative isolate flex max-h-full min-h-0 w-full flex-1">
              <aside class="app-shell-left-panel"><button data-settings-panel-slug="general"></button></aside>
              <main data-app-shell-main-surface="browser">
                <div class="relative isolate flex min-h-0 flex-1 overflow-hidden">
                  <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width>
                    <div data-app-shell-thread-edge-divider><div class="relative flex min-h-0 flex-1">
                      <div class="h-full min-h-0 min-w-0 flex-1"><div class="h-full min-w-0 overflow-visible">
                        <div class="flex h-full min-h-0 flex-col electron:overflow-hidden electron:bg-token-main-surface-primary electron:elevation-prominent windows:rounded-tl-lg"
                             data-fixture-id="settings-browser-canvas"></div>
                      </div></div>
                    </div></div>
                  </div>
                </div>
              </main>
            </div>
            <div class="relative isolate flex max-h-full min-h-0 w-full flex-1">
              <aside class="app-shell-left-panel"></aside>
              <main data-app-shell-main-surface="default">
                <div class="relative isolate flex min-h-0 flex-1 overflow-hidden">
                  <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width>
                    <div data-app-shell-thread-edge-divider><div class="relative flex min-h-0 flex-1">
                      <div class="h-full min-h-0 min-w-0 flex-1"><div class="h-full min-w-0 overflow-visible">
                        <div class="flex h-full min-h-0 flex-col electron:overflow-hidden electron:bg-token-main-surface-primary electron:elevation-prominent windows:rounded-tl-lg"
                             data-fixture-id="settings-canvas-without-data-anchor"></div>
                      </div></div>
                    </div></div>
                  </div>
                </div>
              </main>
            </div>
            <div class="relative isolate flex max-h-full min-h-0 w-full flex-1">
              <aside class="app-shell-left-panel"></aside>
              <main data-app-shell-main-surface="default">
                <div class="relative isolate flex min-h-0 flex-1 overflow-hidden">
                  <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width>
                    <div data-app-shell-thread-edge-divider><div class="relative flex min-h-0 flex-1">
                      <div class="h-full min-h-0 min-w-0 flex-1"><div class="h-full min-w-0 overflow-visible">
                        <div class="flex h-full min-h-0 flex-col electron:overflow-hidden electron:bg-surface electron:elevation-prominent windows:rounded-tl-lg"
                             data-fixture-id="settings-current-canvas-without-data-anchor"></div>
                      </div></div>
                    </div></div>
                  </div>
                </div>
              </main>
            </div>

            <aside class="app-shell-left-panel">
              <button data-settings-panel-slug="keyboard-shortcuts" aria-current="page"></button>
            </aside>
            <main>
              <div class="sticky z-30 bg-token-main-surface-primary"
                   data-native-sticky data-fixture-id="keyboard-search-sticky">
                <input type="text" data-fixture-id="keyboard-search-input">
              </div>
              <div class="sticky z-30 bg-token-main-surface-primary"
                   data-native-sticky data-fixture-id="keyboard-sticky-non-text-input">
                <input type="search">
              </div>
              <section data-fixture-id="keyboard-shortcut-row"></section>
              <div data-codex-composer-root>
                <div data-above-composer-portal><div data-in-progress-fixed-content>
                  <div class="absolute inset-x-0 bottom-1 flex min-h-7 items-center justify-center gap-2 pb-1">
                    <button data-fixture-id="changed-files-summary-button"></button>
                    <div class="pointer-events-none absolute inset-x-0 -bottom-1 h-7 bg-gradient-to-t from-token-main-surface-primary to-transparent"
                         data-native-fade data-fixture-id="changed-files-route-fade"></div>
                  </div>
                </div></div>
                <div data-fixture-id="composer-surface-chrome-route"></div>
              </div>
            </main>
          </body>
        </html>
        """;

    private const string DowngradeFixture =
        $$"""
        <html class="electron-dark">
          <head>{{NativeStyles}}</head>
          <body>
            <aside data-app-shell-focus-area="left-panel"
                   data-fixture-id="downgrade-glass-surface"></aside>
            <main>
              <div data-app-shell-main-content-top-fade
                   data-native-fade
                   data-fixture-id="downgrade-advanced-fade"></div>
            </main>
          </body>
        </html>
        """;
}
