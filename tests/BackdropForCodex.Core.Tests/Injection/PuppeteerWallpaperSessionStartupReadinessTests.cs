using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Tests.Infrastructure;
using PuppeteerSharp;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

[CollectionDefinition("Puppeteer Edge integration", DisableParallelization = true)]
public sealed class PuppeteerEdgeIntegrationGroup
{
}

[Collection("Puppeteer Edge integration")]
public sealed class PuppeteerWallpaperSessionStartupReadinessTests
{
    private const string OptInVariable = "BACKDROP_FOR_CODEX_RUN_STARTUP_RACE_TESTS";

    [IntegrationFact(OptInVariable)]
    [Trait("Category", "Integration")]
    public async Task ApplyAsync_WaitsForDelayedMainAndRetriesTransientPreparation_WhenOptedIn()
    {
        var edgePath = FindEdge();
        var port = ReserveLoopbackPort();
        var testDirectory = Path.Combine(
            Path.GetTempPath(),
            "BackdropForCodex.StartupReadiness",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDirectory);
        var pagePath = Path.Combine(testDirectory, "index.html");
        var mediaPath = Path.Combine(testDirectory, "wallpaper.png");
        await File.WriteAllTextAsync(
            pagePath,
            """
            <!doctype html>
            <html class="electron-dark">
              <head>
                <meta charset="utf-8">
                <title>Codex</title>
                <style>
                  #initial-main-content-frame {
                    border-top: 0.5px solid rgb(90 91 92);
                  }
                  #initial-main-content-top-fade {
                    width: 64px;
                    height: 16px;
                    background-image: linear-gradient(
                      to bottom,
                      rgb(24 24 24),
                      rgba(24, 24, 24, 0));
                  }
                </style>
                <script>
                  addEventListener("DOMContentLoaded", () => {
                    // Shell readiness and a slow first media decode must not consume one deadline.
                    const addImageListener = HTMLImageElement.prototype.addEventListener;
                    HTMLImageElement.prototype.addEventListener = function(type, listener, options) {
                      if (type === "load" && this.dataset.codexWallpaperOwner) {
                        return addImageListener.call(this, type,
                          event => setTimeout(() => listener.call(this, event), 6500), options);
                      }
                      return addImageListener.call(this, type, listener, options);
                    };
                    // 26.1209 can expose its debug target long before the workspace mounts.
                    const mountDelay = 14039;
                    const rejectWallpaperInputsUntil = performance.now() + mountDelay + 1500;
                    new MutationObserver(() => {
                      if (performance.now() >= rejectWallpaperInputsUntil) return;
                      document.querySelectorAll(
                        'input[type="file"][data-codex-wallpaper-owner]'
                      ).forEach(node => node.remove());
                    }).observe(document.documentElement, { childList: true, subtree: true });
                    setTimeout(() => {
                      const main = document.createElement("main");
                      main.className = "_mainSurface_26_727_1";
                      main.dataset.appShellMainSurface = "default";
                      main.textContent = "ready";
                      const applicationHeader = document.createElement("header");
                      applicationHeader.className = "_applicationMenuBar_26_727_1";
                      applicationHeader.dataset.appShellApplicationMenuBar = "true";
                      applicationHeader.dataset.appShellHeaderEdgeScroll = "false";
                      const viewport = document.createElement("div");
                      viewport.className = "_mainContentLayout_26_727_1";
                      viewport.dataset.appShellMainContentLayout = "default";
                      viewport.dataset.appShellRightPanelFullWidth = "false";
                      const frame = document.createElement("div");
                      frame.id = "initial-main-content-frame";
                      frame.className = "_threadEdgeDivider_26_727_1";
                      frame.dataset.appShellThreadEdgeDivider = "true";
                      const topFade = document.createElement("div");
                      topFade.id = "initial-main-content-top-fade";
                      topFade.className = "_mainContentTopFade_26_727_1";
                      topFade.dataset.appShellMainContentTopFade = "visible";
                      frame.append(topFade);
                      viewport.append(frame);
                      main.append(applicationHeader, viewport);
                      document.querySelector(".startup-loader").replaceWith(main);
                    }, mountDelay);
                  });
                </script>
              </head>
              <body>
                <div id="root">
                  <div class="startup-loader"><div data-startup-surface></div></div>
                  <div data-home-ambient-suggestions></div>
                </div>
              </body>
            </html>
            """);
        await WriteTestPngAsync(mediaPath);

        Process? edge = null;
        await using var session = new PuppeteerWallpaperSession();
        try
        {
            edge = Process.Start(CreateEdgeStartInfo(edgePath, port, testDirectory, pagePath));
            Assert.NotNull(edge);

            var endpoint = await WaitForEndpointAsync(
                port,
                pagePath,
                TimeSpan.FromSeconds(8),
                new Version(26, 721, 4000, 0));
            var options = new WallpaperInjectionOptions(
                generation: 1,
                localMediaPath: mediaPath,
                expectedContentLength: new FileInfo(mediaPath).Length,
                WallpaperMediaKind.Image);

            await session.ApplyAsync(endpoint, options);

            Assert.True(session.IsActive);
            Assert.Equal(
                PresentationContractCatalog.CodexShellId,
                session.PresentationContract.ActiveContractId);
            Assert.Equal(
                ContractMatchState.Matched,
                session.PresentationContract.MatchState);
            Assert.Equal(new Version(26, 721, 4000, 0), endpoint.Identity.PackageVersion);
            Assert.True(session.Capabilities.Glass.IsAvailable);
            Assert.True(session.Capabilities.Advanced.IsAvailable);

            await AssertConversationTitleChangesPreserveWallpaperAsync(endpoint);
            Assert.True(session.IsActive);

            var evidenceScenarios = await ReadPresentationEvidenceScenariosAsync(endpoint);

            Assert.Equal(
                [
                    true, false, // root/main/aside only
                    true, true,  // typed main + reviewed header
                    true, true,  // typed main + reviewed main viewport
                    true, true,  // both reviewed shell anchors
                ],
                evidenceScenarios);

            var conversation = await AddConversationAndReadRenderingAsync(endpoint);

            AssertReadableConversationSurface(conversation.AnnotatedAssistant);
            AssertReadableConversationSurface(conversation.ChatGptAssistant);
            AssertReadableConversationSurface(conversation.RebuiltAnnotatedAssistant);
            Assert.NotEqual("rgba(0, 0, 0, 0)", conversation.UserBackground);
            Assert.NotEqual("rgba(0, 0, 0, 0)", conversation.ActivityBackground);
            Assert.NotEqual("0px", conversation.UserBorderWidth);
            Assert.Equal("rgba(0, 0, 0, 0)", conversation.NearMissBackground);
            Assert.Equal("0px", conversation.NearMissBorderWidth);
            Assert.Equal("none", conversation.NearMissBackdropFilter);
            Assert.Equal(
                ["codex", "chatgpt", "codex-rebuilt"],
                conversation.SpaReplacements.Select(replacement => replacement.Name));
            Assert.All(
                conversation.SpaReplacements,
                replacement =>
                {
                    Assert.Equal(1, replacement.Generation);
                    Assert.Equal(1, replacement.OwnedStyleCount);
                    Assert.True(replacement.StyleElementPreserved);
                    Assert.True(replacement.VisualSentinelMatches);
                });

            var browserPortal = await AddBrowserPortalHostsAndReadRenderingAsync(endpoint);

            Assert.Equal("0", browserPortal.WallpaperRootZIndex);
            Assert.Equal("1", browserPortal.AppRootZIndex);
            AssertForegroundBrowserPortal(browserPortal.Modern);
            AssertForegroundBrowserPortal(browserPortal.Legacy);
            Assert.Equal("2", browserPortal.Hidden.HostZIndex);
            Assert.Equal("fixed", browserPortal.Hidden.HostPosition);
            Assert.Equal("none", browserPortal.Hidden.HostPointerEvents);
            Assert.Equal("hidden", browserPortal.Hidden.HostVisibility);
            Assert.Equal("rgb(52, 53, 54)", browserPortal.Hidden.ContentBackground);
            Assert.Equal("auto", browserPortal.Hidden.ContentPointerEvents);
            Assert.False(browserPortal.Hidden.ContentIsTopmost);
            Assert.True(browserPortal.Hidden.RootProbeIsTopmost);
            Assert.Equal(1, browserPortal.Hidden.Generation);
            Assert.Equal(1, browserPortal.Hidden.OwnedStyleCount);
            Assert.True(browserPortal.Hidden.StyleElementPreserved);

            var shellSurfaces = await AddShellSurfacesAndReadRenderingAsync(endpoint);
            var launcher = shellSurfaces.EmptyLauncher;
            Assert.Equal(1, launcher.Generation);
            Assert.Equal(1, launcher.OwnedStyleCount);
            Assert.Equal(1, launcher.EmptyStateMatchCount);
            Assert.NotEqual("rgba(0, 0, 0, 0)", launcher.ShellBackground);
            Assert.NotEqual("rgb(24, 24, 24)", launcher.ShellBackground);
            Assert.Contains("blur(", launcher.ShellBackdropFilter, StringComparison.Ordinal);
            Assert.Equal("rgb(24, 24, 24)", launcher.PrimarySiblingBackground);
            Assert.Equal("none", launcher.PrimarySiblingBackdropFilter);
            Assert.Equal("rgba(0, 0, 0, 0)", launcher.TabsBackground);
            Assert.Equal("rgba(0, 0, 0, 0)", launcher.ToolbarBackground);
            Assert.Equal("rgba(0, 0, 0, 0)", launcher.ZeroSizeStickyBackground);
            Assert.Equal("rgba(0, 0, 0, 0)", launcher.ScrollBackground);
            Assert.Equal("rgba(0, 0, 0, 0)", launcher.CenterStickyBackground);
            Assert.All(
                launcher.ChromeBackdropFilters,
                backdropFilter => Assert.Equal("none", backdropFilter));
            Assert.Equal(5, launcher.ActionCardBackgrounds.Length);
            Assert.All(
                launcher.ActionCardBackgrounds,
                background => Assert.Equal("rgb(41, 42, 43)", background));

            var populatedPanel = shellSurfaces.PopulatedPanel;
            Assert.Equal(1, populatedPanel.Generation);
            Assert.Equal(1, populatedPanel.OwnedStyleCount);
            Assert.Equal(0, populatedPanel.EmptyStateMatchCount);
            Assert.Equal(1, populatedPanel.RightControllerCount);
            Assert.NotEqual("rgba(0, 0, 0, 0)", populatedPanel.ShellBackground);
            Assert.Contains("blur(", populatedPanel.ShellBackdropFilter, StringComparison.Ordinal);
            Assert.Equal("rgba(0, 0, 0, 0)", populatedPanel.TabsBackground);
            Assert.Equal("rgba(0, 0, 0, 0)", populatedPanel.ToolbarBackground);
            Assert.Equal("rgba(0, 0, 0, 0)", populatedPanel.FileLayoutBackground);
            Assert.Equal("rgb(24, 24, 24)", populatedPanel.EditorBackground);
            Assert.Equal("auto", populatedPanel.CloseButtonPointerEvents);

            var headers = shellSurfaces.Headers;
            Assert.Equal("rgb(61, 62, 63)", headers.GenericBackground);
            Assert.Equal("blur(3px)", headers.GenericBackdropFilter);
            AssertGlassSurface(
                headers.ApplicationMenuBackground,
                headers.ApplicationMenuBackdropFilter);
            Assert.Equal("rgba(0, 0, 0, 0)", headers.EdgeBackground);
            Assert.Equal("none", headers.EdgeBackdropFilter);
            Assert.Equal("rgba(0, 0, 0, 0)", headers.ContextBackground);
            Assert.Equal("none", headers.ContextBackdropFilter);
            Assert.Equal("rgba(0, 0, 0, 0)", headers.ContextBorderColor);
            Assert.Equal("rgb(52, 53, 54)", headers.RightSlotBackground);
            Assert.Equal("rgb(71, 72, 73)", headers.CloseButtonBackground);
            Assert.Equal("auto", headers.CloseButtonPointerEvents);

            var mainContent = shellSurfaces.MainContent;
            Assert.Equal("none", mainContent.ColdStartVisibleBackgroundImage);
            Assert.Equal("none", mainContent.VisibleBackgroundImage);
            Assert.Equal("none", mainContent.FullBleedBackgroundImage);
            Assert.Equal("none", mainContent.HiddenBackgroundImage);
            Assert.Equal("none", mainContent.RebuiltBackgroundImage);
            Assert.Contains(
                "linear-gradient(",
                mainContent.UnrelatedGradientBackgroundImage,
                StringComparison.Ordinal);
            Assert.Equal("0.5px", mainContent.FrameBorderTopWidthDeclaration);
            Assert.NotEqual("0px", mainContent.FrameComputedBorderTopWidth);
            Assert.True(shellSurfaces.StyleElementPreserved);

            await AssertRouteAndChangedFilesSurfacesAsync(endpoint);
        }
        finally
        {
            await session.StopAsync();
            if (edge is { HasExited: false })
            {
                edge.Kill(entireProcessTree: true);
                await edge.WaitForExitAsync();
            }

            edge?.Dispose();
            if (Directory.Exists(testDirectory))
            {
                await DeleteDirectoryWithRetryAsync(testDirectory);
            }
        }
    }

    [IntegrationFact(OptInVariable)]
    [Trait("Category", "Integration")]
    public async Task ApplyAsync_SameEvidenceSelectsSameContractAcrossPackageVersions_WhenOptedIn()
    {
        var edgePath = FindEdge();
        var port = ReserveLoopbackPort();
        var testDirectory = Path.Combine(
            Path.GetTempPath(),
            "BackdropForCodex.VersionIndependentContracts",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDirectory);
        var pagePath = Path.Combine(testDirectory, "index.html");
        var mediaPath = Path.Combine(testDirectory, "wallpaper.png");
        await File.WriteAllTextAsync(
            pagePath,
            """
            <!doctype html>
            <html class="electron-dark">
              <head>
                <meta charset="utf-8">
                <title>Codex</title>
              </head>
              <body>
                <div id="root">
                  <main data-app-shell-main-surface>
                    <header data-app-shell-application-menu-bar
                            data-app-shell-header-edge-scroll="false"></header>
                    <div data-app-shell-main-content-layout="default"
                         data-app-shell-right-panel-full-width="false"></div>
                  </main>
                </div>
              </body>
            </html>
            """);
        await WriteTestPngAsync(mediaPath);

        Process? edge = null;
        await using var knownSession = new PuppeteerWallpaperSession();
        await using var futureSession = new PuppeteerWallpaperSession();
        try
        {
            edge = Process.Start(CreateEdgeStartInfo(edgePath, port, testDirectory, pagePath));
            Assert.NotNull(edge);

            var knownEndpoint = await WaitForEndpointAsync(
                port,
                pagePath,
                TimeSpan.FromSeconds(8),
                new Version(26, 721, 3996, 0));
            var knownOptions = new WallpaperInjectionOptions(
                generation: 1,
                localMediaPath: mediaPath,
                expectedContentLength: new FileInfo(mediaPath).Length,
                WallpaperMediaKind.Image);
            await knownSession.ApplyAsync(knownEndpoint, knownOptions);
            var knownContract = knownSession.PresentationContract;
            var knownCapabilities = knownSession.Capabilities;
            await knownSession.StopAsync();

            var futureEndpoint = await WaitForEndpointAsync(
                port,
                pagePath,
                TimeSpan.FromSeconds(8),
                new Version(999, 4, 5, 6));
            var futureOptions = new WallpaperInjectionOptions(
                generation: 2,
                localMediaPath: mediaPath,
                expectedContentLength: new FileInfo(mediaPath).Length,
                WallpaperMediaKind.Image);
            await futureSession.ApplyAsync(futureEndpoint, futureOptions);

            Assert.NotEqual(
                knownEndpoint.Identity.PackageVersion,
                futureEndpoint.Identity.PackageVersion);
            Assert.Equal(knownContract, futureSession.PresentationContract);
            Assert.Equal(knownCapabilities, futureSession.Capabilities);
            Assert.Equal(
                PresentationContractCatalog.CodexShellId,
                futureSession.PresentationContract.ActiveContractId);
        }
        finally
        {
            await knownSession.StopAsync();
            await futureSession.StopAsync();
            if (edge is { HasExited: false })
            {
                edge.Kill(entireProcessTree: true);
                await edge.WaitForExitAsync();
            }

            edge?.Dispose();
            if (Directory.Exists(testDirectory))
            {
                await DeleteDirectoryWithRetryAsync(testDirectory);
            }
        }
    }

    [IntegrationFact(OptInVariable)]
    [Trait("Category", "Integration")]
    public async Task ApplyAsync_UsesSingleAdaptiveAssistantGlassForWideMarkdownTable_WhenOptedIn()
    {
        var edgePath = FindEdge();
        var port = ReserveLoopbackPort();
        var testDirectory = Path.Combine(
            Path.GetTempPath(),
            "BackdropForCodex.MarkdownTableGlass",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDirectory);
        var pagePath = Path.Combine(testDirectory, "index.html");
        var mediaPath = Path.Combine(testDirectory, "wallpaper.png");
        await File.WriteAllTextAsync(
            pagePath,
            """
            <!doctype html>
            <html class="electron-dark">
              <head>
                <meta charset="utf-8">
                <title>Codex</title>
                <style>
                  * {
                    box-sizing: border-box;
                  }
                  html,
                  body {
                    width: 100%;
                    height: 100%;
                    margin: 0;
                  }
                  main {
                    min-height: 100%;
                    padding: 40px;
                    container-type: inline-size;
                    --padding-toolbar: 16px;
                    --thread-content-margin: 24px;
                    --thread-content-max-width: 40rem;
                    --thread-wide-block-inline-shift: 0px;
                    --spacing: 4px;
                    --markdown-wide-block-max-width: 43.1875rem;
                  }
                  #assistant-glass,
                  #assistant-regular-glass {
                    width: 736px;
                    margin-inline: auto;
                  }
                  [class^="_TableContainer_"],
                  [class*=" _TableContainer_"] {
                    width: calc(100% + (var(--thread-content-margin, 24px) * 2));
                    margin-inline: calc(var(--thread-content-margin, 24px) * -1);
                  }
                  [data-wide-block] {
                    --wide-block-container-max-width: max(
                      100%,
                      calc(
                        100cqi - (var(--padding-toolbar) * 2) -
                        (var(--thread-content-margin, 24px) * 2) -
                        (var(--spacing) * 18) -
                        (var(--thread-wide-block-inline-shift, 0px) * 2)
                      )
                    );
                    --wide-block-default-max-width: min(
                      calc(var(--markdown-wide-block-max-width) + 8rem),
                      var(--wide-block-container-max-width)
                    );
                    --wide-block-width: var(--wide-block-default-max-width);
                    width: calc(
                      var(--wide-block-width) +
                      (var(--thread-content-margin, 24px) * 2)
                    );
                    max-width: none;
                    margin-left: calc(
                      ((100% - var(--wide-block-width)) / 2) -
                      var(--thread-content-margin, 24px)
                    );
                  }
                  [class^="_TableScroller_"],
                  [class*=" _TableScroller_"] {
                    overflow-x: auto;
                  }
                  [data-wide-block] > [class^="_TableScroller_"],
                  [data-wide-block] > [class*=" _TableScroller_"] {
                    display: flex;
                    justify-content: safe center;
                  }
                  [class^="_TableWrapper_"],
                  [class*=" _TableWrapper_"] {
                    width: fit-content;
                    margin-inline: var(--thread-content-margin, 24px);
                  }
                  table[class^="_Table_"],
                  table[class*=" _Table_"] {
                    width: fit-content;
                    min-width: min(
                      calc(100cqw - (var(--padding-toolbar) * 2)),
                      calc(
                        var(--thread-content-max-width, 40rem) -
                        (var(--padding-toolbar) * 2)
                      )
                    );
                    table-layout: auto;
                    border-collapse: collapse;
                  }
                  th,
                  td {
                    padding: 8px 12px;
                    border: 1px solid rgb(106 106 112);
                    background: rgb(32 33 38);
                    white-space: nowrap;
                  }
                </style>
              </head>
              <body>
                <div id="root">
                  <main role="main"
                        data-app-shell-main-surface="default"
                        style="--color-token-main-surface-primary: rgb(24 24 24)">
                    <header data-app-shell-application-menu-bar="true"
                            data-app-shell-header-edge-scroll="false"></header>
                    <div data-app-shell-main-content-layout="default"
                         data-app-shell-right-panel-full-width="false"></div>
                    <div data-content-search-unit-key="assistant-current">
                      <div id="assistant-glass" class="group flex min-w-0 flex-col">
                        <div class="_MarkdownRoot_n6hyy_1"
                             data-selected-text-overlay-target=""
                             data-markdown-text-style="assistant-message">
                          <p>Wide Markdown table:</p>
                          <div class="_TableContainer_n6hyy_77"
                               data-markdown-table="true"
                               data-wide-block="">
                            <div class="_TableScroller_n6hyy_713">
                              <div class="_TableWrapper_n6hyy_733">
                                <table class="_Table_n6hyy_77">
                                  <thead>
                                    <tr>
                                      <th>Provider</th>
                                      <th>Current plan</th>
                                      <th>Best for</th>
                                      <th>Important caveats</th>
                                    </tr>
                                  </thead>
                                  <tbody>
                                    <tr>
                                      <td>Example cloud</td>
                                      <td>Four cores and sixteen gigabytes</td>
                                      <td>Low-cost validation and automation</td>
                                      <td>Verify disk allocation and refund terms before purchase</td>
                                    </tr>
                                  </tbody>
                                </table>
                              </div>
                            </div>
                          </div>
                        </div>
                      </div>
                    </div>
                    <div data-content-search-unit-key="assistant-current-regular">
                      <div id="assistant-regular-glass" class="group flex min-w-0 flex-col">
                        <div class="_MarkdownRoot_n6hyy_2"
                             data-selected-text-overlay-target=""
                             data-markdown-text-style="assistant-message">
                          <p>Regular assistant response without a table.</p>
                        </div>
                      </div>
                    </div>
                  </main>
                </div>
              </body>
            </html>
            """);
        await WriteTestPngAsync(mediaPath);

        Process? edge = null;
        IBrowser? browser = null;
        await using var session = new PuppeteerWallpaperSession();
        try
        {
            edge = Process.Start(CreateEdgeStartInfo(edgePath, port, testDirectory, pagePath));
            Assert.NotNull(edge);

            var endpoint = await WaitForEndpointAsync(port, pagePath, TimeSpan.FromSeconds(8));
            var options = new WallpaperInjectionOptions(
                generation: 1,
                localMediaPath: mediaPath,
                expectedContentLength: new FileInfo(mediaPath).Length,
                WallpaperMediaKind.Image);

            await session.ApplyAsync(endpoint, options);
            Assert.True(session.IsActive);
            Assert.True(session.Capabilities.Advanced.IsAvailable);

            browser = await Puppeteer.ConnectAsync(new ConnectOptions
            {
                BrowserWSEndpoint = endpoint.BrowserWebSocketUri.AbsoluteUri,
                DefaultViewport = null,
                ProtocolTimeout = 5_000,
                AcceptInsecureCerts = false,
                NetworkEnabled = false,
            });
            var reviewedTarget = Assert.Single(endpoint.InjectableTargets);
            var pages = await browser.PagesAsync(includeAll: true);
            var page = Assert.Single(
                pages,
                candidate =>
                    !candidate.IsClosed &&
                    Uri.TryCreate(candidate.Url, UriKind.Absolute, out var candidateUri) &&
                    VerifiedCodexPageSelector.IsSameReviewedDocument(
                        candidateUri,
                        reviewedTarget.Url));
            var probeScript =
                $$"""
                (() => {
                  const glass = document.querySelector("#assistant-glass");
                  const regularGlass = document.querySelector("#assistant-regular-glass");
                  const scroller = document.querySelector(
                    '[class^="_TableScroller_"], [class*=" _TableScroller_"]'
                  );
                  const table = document.querySelector(
                    'table[class^="_Table_"], table[class*=" _Table_"]'
                  );
                  const rowCell = table?.querySelector("tbody td");
                  if (!glass || !regularGlass || !scroller || !table || !rowCell) {
                    throw new Error("Missing Markdown table glass fixture nodes.");
                  }

                  const glassRect = glass.getBoundingClientRect();
                  const scrollerRect = scroller.getBoundingClientRect();
                  const tableRect = table.getBoundingClientRect();
                  const rowCellRect = rowCell.getBoundingClientRect();
                  const glassStyle = getComputedStyle(glass);
                  const regularGlassStyle = getComputedStyle(regularGlass);
                  const pseudoStyle = getComputedStyle(glass, "::before");
                  const transparent = value =>
                    value === "rgba(0, 0, 0, 0)" || value === "transparent";
                  const pseudoWidth = Number.parseFloat(pseudoStyle.width);
                  const pseudoLeft = Number.parseFloat(pseudoStyle.left);
                  const pseudoRight = Number.parseFloat(pseudoStyle.right);
                  const pseudoTransform = pseudoStyle.transform === "none"
                    ? null
                    : new DOMMatrixReadOnly(pseudoStyle.transform);
                  const pseudoTransformX = pseudoTransform?.m41 ?? 0;
                  const parentBorderLeft = Number.parseFloat(
                    glassStyle.borderLeftWidth
                  );
                  const parentBorderRight = Number.parseFloat(
                    glassStyle.borderRightWidth
                  );
                  const pseudoUsesLeftAnchor = Number.isFinite(pseudoLeft);
                  const pseudoUsesRightAnchor = Number.isFinite(pseudoRight);
                  const pseudoGeometryIsMeasurable =
                    pseudoStyle.position === "absolute" &&
                    Number.isFinite(pseudoTransformX) &&
                    Number.isFinite(parentBorderLeft) &&
                    Number.isFinite(parentBorderRight) &&
                    (pseudoUsesLeftAnchor || pseudoUsesRightAnchor);
                  const filterOwnsGlass = style =>
                    style.backdropFilter.includes("blur(") ||
                    String(style.webkitBackdropFilter ?? "none").includes("blur(");
                  const pseudoOwnsGlass =
                    pseudoStyle.content !== "none" &&
                    pseudoStyle.content !== "normal" &&
                    Number.isFinite(pseudoWidth) &&
                    pseudoWidth > 0 &&
                    !transparent(pseudoStyle.backgroundColor) &&
                    filterOwnsGlass(pseudoStyle) &&
                    pseudoGeometryIsMeasurable;
                  const parentOwnsGlass =
                    !transparent(glassStyle.backgroundColor) ||
                    filterOwnsGlass(glassStyle) ||
                    glassStyle.boxShadow !== "none";
                  const regularAssistantOwnsGlass =
                    !transparent(regularGlassStyle.backgroundColor) &&
                    filterOwnsGlass(regularGlassStyle) &&
                    regularGlassStyle.boxShadow !== "none";
                  const effectiveGlassLeft = pseudoOwnsGlass
                    ? pseudoUsesLeftAnchor
                      ? glassRect.left + parentBorderLeft + pseudoLeft + pseudoTransformX
                      : glassRect.right - parentBorderRight - pseudoRight -
                        pseudoWidth + pseudoTransformX
                    : glassRect.left;
                  const effectiveGlassRight = pseudoOwnsGlass
                    ? effectiveGlassLeft + pseudoWidth
                    : glassRect.right;
                  const probeY = (rowCellRect.top + rowCellRect.bottom) / 2;
                  const rightProbeX = effectiveGlassRight + 2;
                  const rightHit = document.elementFromPoint(rightProbeX, probeY);
                  const initialScrollLeft = scroller.scrollLeft;
                  scroller.scrollLeft = scroller.scrollWidth;
                  let terminalScrollLeft = scroller.scrollLeft;
                  if (Math.abs(terminalScrollLeft - initialScrollLeft) <= 1) {
                    scroller.scrollLeft = -scroller.scrollWidth;
                    terminalScrollLeft = scroller.scrollLeft;
                  }
                  scroller.scrollLeft = initialScrollLeft;
                  const tableOwns = hit => Boolean(
                    hit && (hit === table || table.contains(hit))
                  );
                  const describe = hit => hit
                    ? `${hit.tagName}.${Array.from(hit.classList).join(".")}`
                    : "<none>";

                  return {
                    ownedStylePresent: Boolean(document.querySelector(
                      "#{{InjectionScriptBuilder.StyleElementId}}"
                    )),
                    regularAssistantOwnsGlass,
                    regularAssistantBackground: regularGlassStyle.backgroundColor,
                    regularAssistantBackdropFilter: regularGlassStyle.backdropFilter,
                    regularAssistantWebkitBackdropFilter:
                      String(regularGlassStyle.webkitBackdropFilter ?? "none"),
                    regularAssistantBoxShadow: regularGlassStyle.boxShadow,
                    parentBackground: glassStyle.backgroundColor,
                    parentBackdropFilter: glassStyle.backdropFilter,
                    parentWebkitBackdropFilter:
                      String(glassStyle.webkitBackdropFilter ?? "none"),
                    parentBoxShadow: glassStyle.boxShadow,
                    pseudoContent: pseudoStyle.content,
                    pseudoBackground: pseudoStyle.backgroundColor,
                    pseudoBackdropFilter: pseudoStyle.backdropFilter,
                    pseudoWebkitBackdropFilter:
                      String(pseudoStyle.webkitBackdropFilter ?? "none"),
                    pseudoBoxShadow: pseudoStyle.boxShadow,
                    pseudoPosition: pseudoStyle.position,
                    pseudoPointerEvents: pseudoStyle.pointerEvents,
                    pseudoZIndex: pseudoStyle.zIndex,
                    pseudoLeft: Number.isFinite(pseudoLeft) ? pseudoLeft : 0,
                    pseudoRight: Number.isFinite(pseudoRight) ? pseudoRight : 0,
                    pseudoTransformX:
                      Number.isFinite(pseudoTransformX) ? pseudoTransformX : 0,
                    pseudoWidth: Number.isFinite(pseudoWidth) ? pseudoWidth : 0,
                    parentOwnsGlass,
                    pseudoOwnsGlass,
                    glassLeft: glassRect.left,
                    glassRight: glassRect.right,
                    effectiveGlassLeft,
                    effectiveGlassRight,
                    effectiveGlassSource: pseudoOwnsGlass
                      ? "assistant::before"
                      : "assistant-border-box",
                    scrollerLeft: scrollerRect.left,
                    scrollerRight: scrollerRect.right,
                    tableLeft: tableRect.left,
                    tableRight: tableRect.right,
                    rightProbeX,
                    rightProbeHit: describe(rightHit),
                    scrollerMatchesEffectiveGlass:
                      Math.abs(scrollerRect.left - effectiveGlassLeft) <= 0.5 &&
                      Math.abs(scrollerRect.right - effectiveGlassRight) <= 0.5,
                    scrollerCount: document.querySelectorAll(
                      '[class^="_TableScroller_"], [class*=" _TableScroller_"]'
                    ).length,
                    scrollerClientWidth: scroller.clientWidth,
                    scrollerScrollWidth: scroller.scrollWidth,
                    terminalScrollLeft,
                    scrollerHasHorizontalOverflow:
                      scroller.scrollWidth > scroller.clientWidth + 1,
                    horizontalScrollReachable:
                      Math.abs(terminalScrollLeft - initialScrollLeft) > 1,
                    documentHasHorizontalOverflow:
                      document.documentElement.scrollWidth >
                      document.documentElement.clientWidth + 0.5,
                    rightProbeHitsTable: tableOwns(rightHit)
                  };
                })()
                """;

            string[] writingDirections = ["ltr", "rtl"];
            int[] viewportWidths = [900, 960, 1280];
            foreach (var writingDirection in writingDirections)
            {
                await page.EvaluateExpressionAsync<string>(
                    $"document.documentElement.dir = '{writingDirection}'");
                foreach (var viewportWidth in viewportWidths)
                {
                    await page.SetViewportAsync(new ViewPortOptions
                    {
                        Width = viewportWidth,
                        Height = 720,
                    });
                    await page.EvaluateExpressionAsync<bool>(
                        "new Promise(resolve => requestAnimationFrame(() => " +
                        "requestAnimationFrame(() => resolve(true))))");

                    var rendering =
                        await page.EvaluateExpressionAsync<MarkdownTableGlassRendering>(probeScript);
                    var expectedScrollerWidth = viewportWidth switch
                    {
                        900 => 750d,
                        960 => 776d,
                        1280 => 867d,
                        _ => throw new InvalidOperationException(
                            $"No expected Markdown table width for viewport {viewportWidth}."),
                    };

                    Assert.True(rendering.OwnedStylePresent);
                    Assert.True(
                        rendering.RegularAssistantOwnsGlass,
                        "Current regular assistant message must retain one visible glass surface; " +
                        $"background={rendering.RegularAssistantBackground}, " +
                        $"filter={rendering.RegularAssistantBackdropFilter}, " +
                        $"webkit-filter={rendering.RegularAssistantWebkitBackdropFilter}, " +
                        $"shadow={rendering.RegularAssistantBoxShadow}.");
                    Assert.True(
                        rendering.ParentOwnsGlass || rendering.PseudoOwnsGlass,
                        "The assistant fixture has no rendered glass owner.");
                    Assert.False(
                        rendering.ParentOwnsGlass && rendering.PseudoOwnsGlass,
                        "Assistant and assistant::before must not render two overlapping glass layers.");
                    Assert.True(
                        rendering.ScrollerMatchesEffectiveGlass && !rendering.RightProbeHitsTable,
                        $"Wide Markdown table is visibly painted beyond effective assistant glass. " +
                        $"direction={writingDirection}, viewport={viewportWidth}, " +
                        $"glass=[{rendering.GlassLeft:F2}, {rendering.GlassRight:F2}], " +
                        $"effective-glass={rendering.EffectiveGlassSource}:" +
                        $"[{rendering.EffectiveGlassLeft:F2}, {rendering.EffectiveGlassRight:F2}], " +
                        $"scroller=[{rendering.ScrollerLeft:F2}, {rendering.ScrollerRight:F2}], " +
                        $"table=[{rendering.TableLeft:F2}, {rendering.TableRight:F2}], " +
                        $"scroller-matches={rendering.ScrollerMatchesEffectiveGlass}, " +
                        $"outside-probe={rendering.RightProbeX:F2}:{rendering.RightProbeHit}, " +
                        $"outside-probe-hits-table={rendering.RightProbeHitsTable}, " +
                        $"parent-background={rendering.ParentBackground}, " +
                        $"parent-filter={rendering.ParentBackdropFilter}, " +
                        $"parent-shadow={rendering.ParentBoxShadow}, " +
                        $"pseudo-content={rendering.PseudoContent}, " +
                        $"pseudo-background={rendering.PseudoBackground}, " +
                        $"pseudo-left={rendering.PseudoLeft:F2}, " +
                        $"pseudo-right={rendering.PseudoRight:F2}, " +
                        $"pseudo-transform-x={rendering.PseudoTransformX:F2}, " +
                        $"pseudo-width={rendering.PseudoWidth:F2}.");
                    Assert.InRange(
                        rendering.ScrollerRight - rendering.ScrollerLeft,
                        expectedScrollerWidth - 0.5,
                        expectedScrollerWidth + 0.5);
                    Assert.Equal(1, rendering.ScrollerCount);
                    Assert.True(
                        rendering.ScrollerHasHorizontalOverflow &&
                        rendering.HorizontalScrollReachable,
                        $"Native Markdown table scroller must remain horizontally usable; " +
                        $"direction={writingDirection}, viewport={viewportWidth}, " +
                        $"client-width={rendering.ScrollerClientWidth:F2}, " +
                        $"scroll-width={rendering.ScrollerScrollWidth:F2}, " +
                        $"terminal-scroll-left={rendering.TerminalScrollLeft:F2}.");
                    Assert.False(
                        rendering.DocumentHasHorizontalOverflow,
                        $"Adaptive table glass must not create document-level horizontal overflow; " +
                        $"direction={writingDirection}, viewport={viewportWidth}.");
                    Assert.False(
                        rendering.ParentOwnsGlass,
                        $"Assistant background must be transparent when ::before owns adaptive glass; " +
                        $"background={rendering.ParentBackground}, " +
                        $"backdrop-filter={rendering.ParentBackdropFilter}, " +
                        $"webkit-backdrop-filter={rendering.ParentWebkitBackdropFilter}, " +
                        $"box-shadow={rendering.ParentBoxShadow}.");
                    Assert.True(
                        rendering.PseudoOwnsGlass,
                        $"assistant::before must own the adaptive nontransparent glass; " +
                        $"content={rendering.PseudoContent}, " +
                        $"background={rendering.PseudoBackground}, " +
                        $"backdrop-filter={rendering.PseudoBackdropFilter}, " +
                        $"width={rendering.PseudoWidth:F2}.");
                    Assert.Equal("absolute", rendering.PseudoPosition);
                    Assert.Equal("none", rendering.PseudoPointerEvents);
                    Assert.Equal("-1", rendering.PseudoZIndex);
                    Assert.NotEqual("none", rendering.PseudoBoxShadow);
                }
            }
        }
        finally
        {
            browser?.Disconnect();
            await session.StopAsync();
            if (edge is { HasExited: false })
            {
                edge.Kill(entireProcessTree: true);
                await edge.WaitForExitAsync();
            }

            edge?.Dispose();
            if (Directory.Exists(testDirectory))
            {
                await DeleteDirectoryWithRetryAsync(testDirectory);
            }
        }
    }

    [IntegrationFact(OptInVariable)]
    [Trait("Category", "Integration")]
    public async Task ApplyAsync_LightThemeGlassSurfacesMeetWcagContrast_WhenOptedIn()
    {
        var edgePath = FindEdge();
        var port = ReserveLoopbackPort();
        var testDirectory = Path.Combine(
            Path.GetTempPath(),
            "BackdropForCodex.LightThemeContrast",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDirectory);
        var pagePath = Path.Combine(testDirectory, "index.html");
        var mediaPath = Path.Combine(testDirectory, "black-wallpaper.png");
        await File.WriteAllTextAsync(
            pagePath,
            """
            <!doctype html>
            <html class="electron-light"
                  data-codex-window-type="electron"
                  data-codex-window-chrome="application-menu"
                  style="--color-token-main-surface-primary: rgb(246 240 232)">
              <head>
                <meta charset="utf-8">
                <title>Codex</title>
                <style>
                  :root {
                    color: rgb(26 26 31);
                    color-scheme: light;
                  }
                  html, body {
                    width: 100%;
                    height: 100%;
                    margin: 0;
                    background: transparent;
                  }
                  #root {
                    min-height: 100%;
                  }
                  .contrast-surface {
                    position: fixed;
                    width: 200px;
                    height: 112px;
                  }
                  #contrast-sidebar {
                    top: 24px;
                    left: 24px;
                  }
                  #contrast-header {
                    top: 24px;
                    left: 248px;
                  }
                  #settings-layout {
                    position: fixed;
                    top: 160px;
                    left: 24px;
                    width: 200px;
                    height: 112px;
                  }
                  #settings-navigation {
                    display: none;
                  }
                  #settings-layout > main,
                  #settings-content-boundary,
                  #settings-content-viewport,
                  #settings-content-frame,
                  #settings-flex-boundary,
                  #settings-size-boundary,
                  #settings-visible-boundary,
                  #settings-canvas {
                    width: 100%;
                    height: 100%;
                  }
                  #settings-canvas {
                    position: relative;
                  }
                  #contrast-activity {
                    top: 160px;
                    left: 248px;
                  }
                  .contrast-pair {
                    position: absolute;
                    top: 36px;
                    left: 52px;
                    display: flex;
                    gap: 24px;
                  }
                  .contrast-foreground,
                  .contrast-background {
                    width: 24px;
                    height: 24px;
                  }
                  .contrast-foreground {
                    background: currentColor;
                  }
                  .contrast-background {
                    background: transparent;
                  }
                </style>
              </head>
              <body>
                <div id="root">
                  <aside id="contrast-sidebar" class="contrast-surface">
                    <div class="contrast-pair">
                      <div class="contrast-foreground"></div>
                      <div class="contrast-background"></div>
                    </div>
                  </aside>
                  <div class="relative flex flex-col">
                    <div id="contrast-header"
                         class="_ApplicationMenuTopBar_26_727_1 contrast-surface">
                      <div role="menubar" data-orientation="horizontal"></div>
                      <div class="contrast-pair">
                        <div class="contrast-foreground"></div>
                        <div class="contrast-background"></div>
                      </div>
                    </div>
                  </div>
                  <main class="_mainSurface_26_727_1"
                        role="main"
                        data-app-shell-main-surface="default">
                    <header class="_applicationMenuBar_26_727_1"
                            data-app-shell-application-menu-bar="true"
                            data-app-shell-header-edge-scroll="false"></header>
                    <div class="_mainContentLayout_26_727_1"
                         data-app-shell-main-content-layout="default"
                         data-app-shell-right-panel-full-width="false"></div>
                    <div id="settings-layout"
                         class="relative isolate flex max-h-full min-h-0 w-full flex-1">
                      <aside id="settings-navigation" class="app-shell-left-panel">
                        <button data-settings-panel-slug="general"></button>
                      </aside>
                      <main id="settings-outer-main"
                            class="_mainSurface_26_727_2"
                            data-app-shell-main-surface="default">
                        <div id="settings-content-boundary"
                             class="relative isolate flex min-h-0 flex-1 overflow-hidden">
                          <div id="settings-content-viewport"
                               class="_mainContentLayout_26_727_2"
                               data-app-shell-main-content-layout="default"
                               data-app-shell-right-panel-full-width="false">
                            <div id="settings-content-frame"
                                 class="_threadEdgeDivider_26_727_1"
                                 data-app-shell-thread-edge-divider="true">
                              <div id="settings-flex-boundary"
                                   class="relative flex min-h-0 flex-1">
                                <div id="settings-size-boundary"
                                     class="h-full min-h-0 min-w-0 flex-1">
                                  <div id="settings-visible-boundary"
                                       class="h-full min-w-0 overflow-visible">
                                    <div id="settings-canvas"
                                         class="flex h-full min-h-0 flex-col electron:overflow-hidden electron:bg-token-main-surface-primary electron:elevation-prominent windows:rounded-tl-lg">
                                      <div class="contrast-pair">
                                        <div class="contrast-foreground"></div>
                                        <div class="contrast-background"></div>
                                      </div>
                                    </div>
                                  </div>
                                </div>
                              </div>
                            </div>
                          </div>
                        </div>
                      </main>
                    </div>
                    <div id="contrast-activity"
                         class="contrast-surface"
                         data-local-conversation-item-target-ids="activity">
                      <div class="contrast-pair">
                        <div class="contrast-foreground"></div>
                        <div class="contrast-background"></div>
                      </div>
                    </div>
                  </main>
                </div>
              </body>
            </html>
            """);
        await WriteTestPngAsync(mediaPath);

        Process? edge = null;
        IBrowser? browser = null;
        await using var session = new PuppeteerWallpaperSession();
        try
        {
            edge = Process.Start(CreateEdgeStartInfo(edgePath, port, testDirectory, pagePath));
            Assert.NotNull(edge);

            var endpoint = await WaitForEndpointAsync(port, pagePath, TimeSpan.FromSeconds(8));
            browser = await Puppeteer.ConnectAsync(new ConnectOptions
            {
                BrowserWSEndpoint = endpoint.BrowserWebSocketUri.AbsoluteUri,
                DefaultViewport = null,
                ProtocolTimeout = 5_000,
                AcceptInsecureCerts = false,
                NetworkEnabled = false,
            });
            var reviewedTarget = Assert.Single(endpoint.InjectableTargets);
            var pages = await browser.PagesAsync(includeAll: true);
            var page = Assert.Single(
                pages,
                candidate =>
                    !candidate.IsClosed &&
                    Uri.TryCreate(candidate.Url, UriKind.Absolute, out var candidateUri) &&
                    VerifiedCodexPageSelector.IsSameReviewedDocument(
                        candidateUri,
                        reviewedTarget.Url));
            await page.SetViewportAsync(new ViewPortOptions
            {
                Width = 960,
                Height = 600,
                DeviceScaleFactor = 1,
            });

            var baseline = await CaptureFinalRasterContrastAsync(
                page,
                "pre-injection:.electron-light");
            AssertReadableContrastSamples(baseline);
            Assert.False(await page.EvaluateExpressionAsync<bool>(
                $"Boolean(document.querySelector('#{InjectionScriptBuilder.RootElementId}'))"));

            var options = new WallpaperInjectionOptions(
                generation: 1,
                localMediaPath: mediaPath,
                expectedContentLength: new FileInfo(mediaPath).Length,
                WallpaperMediaKind.Image,
                objectFit: WallpaperObjectFit.Cover,
                mediaOpacity: 1,
                glass: new GlassEffectOptions(opacity: 0.60),
                composition: new WallpaperCompositionOptions(
                    darkOverlay: 0,
                    lightOverlay: 0));

            await session.ApplyAsync(endpoint, options);

            Assert.Equal(
                PresentationContractCatalog.CodexShellId,
                session.PresentationContract.ActiveContractId);
            Assert.Equal(
                ContractMatchState.Matched,
                session.PresentationContract.MatchState);
            Assert.True(session.Capabilities.Glass.IsAvailable);
            Assert.True(session.Capabilities.Advanced.IsAvailable);

            async Task<RasterContrastSample[]> CaptureThemeAsync(
                string marker,
                string? className,
                string? dataTheme,
                bool isLight,
                string? surfaceToken)
            {
                await SetRootThemeAsync(
                    page,
                    className,
                    dataTheme,
                    isLight,
                    surfaceToken);
                var samples = await CaptureFinalRasterContrastAsync(page, marker);
                AssertReadableContrastSamples(samples);
                Assert.Equal(
                    1,
                    await page.EvaluateExpressionAsync<long>(
                        $"Number(document.querySelector('#{InjectionScriptBuilder.RootElementId}')?.dataset.codexWallpaperGeneration ?? 0)"));
                return samples;
            }

            var lightClass = await CaptureThemeAsync(
                ".light",
                "light",
                dataTheme: null,
                isLight: true,
                surfaceToken: "rgb(246 240 232)");
            AssertSurfaceRaster(
                lightClass,
                glassRgb: [148, 144, 139],
                activityRgb: [143, 139, 135]);

            var electronLight = await CaptureThemeAsync(
                ".electron-light",
                "electron-light",
                dataTheme: null,
                isLight: true,
                surfaceToken: "rgb(246 240 232)");
            AssertSurfaceRaster(
                electronLight,
                glassRgb: [148, 144, 139],
                activityRgb: [143, 139, 135]);

            var dataThemeLight = await CaptureThemeAsync(
                "[data-theme=light]",
                className: null,
                dataTheme: "light",
                isLight: true,
                surfaceToken: "rgb(246 240 232)");
            AssertSurfaceRaster(
                dataThemeLight,
                glassRgb: [148, 144, 139],
                activityRgb: [143, 139, 135]);

            var electronDark = await CaptureThemeAsync(
                ".electron-dark",
                "electron-dark",
                dataTheme: null,
                isLight: false,
                surfaceToken: "rgb(24 24 24)");
            AssertSurfaceRaster(
                electronDark,
                glassRgb: [10, 11, 14],
                activityRgb: [9, 10, 14]);

            var lightAfterDark = await CaptureThemeAsync(
                ".light-after-dark",
                "light",
                dataTheme: null,
                isLight: true,
                surfaceToken: "rgb(246 240 232)");
            AssertSurfaceRaster(
                lightAfterDark,
                glassRgb: [148, 144, 139],
                activityRgb: [143, 139, 135]);

            var missingToken = await CaptureThemeAsync(
                ".electron-light:missing-token",
                "electron-light",
                dataTheme: null,
                isLight: true,
                surfaceToken: null);
            AssertSurfaceRaster(
                missingToken,
                glassRgb: [153, 153, 153],
                activityRgb: [148, 148, 148]);
        }
        finally
        {
            browser?.Disconnect();
            await session.StopAsync();
            if (edge is { HasExited: false })
            {
                edge.Kill(entireProcessTree: true);
                await edge.WaitForExitAsync();
            }

            edge?.Dispose();
            if (Directory.Exists(testDirectory))
            {
                await DeleteDirectoryWithRetryAsync(testDirectory);
            }
        }
    }

    [IntegrationFact(OptInVariable)]
    [Trait("Category", "Integration")]
    public async Task ApplyAsync_ReportsSuccessOnlyAfterCspRestrictedLoopbackImageLoads_WhenOptedIn()
    {
        var edgePath = FindEdge();
        var port = ReserveLoopbackPort();
        var testDirectory = Path.Combine(
            Path.GetTempPath(),
            "BackdropForCodex.StartupReadiness",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDirectory);
        var pagePath = Path.Combine(testDirectory, "index.html");
        var mediaPath = Path.Combine(testDirectory, "wallpaper.png");
        var replacementMediaPath = Path.Combine(testDirectory, "wallpaper-replacement.png");
        await File.WriteAllTextAsync(
            pagePath,
            """
            <!doctype html>
            <html class="electron-dark">
              <head>
                <meta charset="utf-8">
                <meta http-equiv="Content-Security-Policy"
                      content="default-src 'none'; img-src 'self' app: blob: data: https:; media-src 'self' app: blob: data:; style-src 'self' 'unsafe-inline'">
                <title>Codex</title>
                <style>
                  button {
                    transition: none !important;
                  }
                  #home-unrelated-button {
                    background-color: rgb(7 61 109);
                    -webkit-backdrop-filter: none;
                    backdrop-filter: none;
                  }
                  #home-list-button {
                    background-color: rgb(139 83 17);
                    -webkit-backdrop-filter: none;
                    backdrop-filter: none;
                  }
                </style>
              </head>
              <body>
                <div id="root">
                  <aside><nav>sidebar</nav></aside>
                  <main class="_mainSurface_26_727_1"
                        role="main"
                        data-app-shell-main-surface="default"
                        style="--color-token-main-surface-primary: rgb(24 24 24)">
                    <header class="_applicationMenuBar_26_727_1"
                            data-app-shell-application-menu-bar="true"
                            data-app-shell-header-edge-scroll="false"></header>
                    <div class="_mainContentLayout_26_727_1"
                         data-app-shell-main-content-layout="default"
                         data-app-shell-right-panel-full-width="false"></div>
                    <div data-response-annotation-conversation="conversation"
                         data-response-annotation-target="message">assistant</div>
                    <div data-user-message-bubble="true">user</div>
                    <div data-local-conversation-item-target-ids="activity">activity</div>
                    <div data-home-ambient-suggestions></div>
                    <section class="group/home-suggestions">
                      <span id="home-card-focus-sentinel" tabindex="0">focus sentinel</span>
                      <button id="home-card"
                              type="button"
                              aria-labelledby="home-card-label">
                        <span id="home-card-label">target</span>
                      </button>
                      <button id="home-disabled-card"
                              type="button"
                              aria-labelledby="home-disabled-card-label"
                              disabled>
                        <span id="home-disabled-card-label">disabled</span>
                      </button>
                      <div data-expanded-home-suggestion-list>
                        <button id="home-list-button" type="button">list item</button>
                      </div>
                    </section>
                    <button id="home-unrelated-button"
                            type="button"
                            aria-labelledby="home-unrelated-button-label">
                      <span id="home-unrelated-button-label">unrelated</span>
                    </button>
                  </main>
                </div>
              </body>
            </html>
            """);
        await WriteTestPngAsync(mediaPath);
        await WriteTestPngAsync(replacementMediaPath);

        Process? edge = null;
        try
        {
            edge = Process.Start(CreateEdgeStartInfo(edgePath, port, testDirectory, pagePath));
            Assert.NotNull(edge);

            var endpoint = await WaitForEndpointAsync(port, pagePath, TimeSpan.FromSeconds(8));
            var sourceProvider = new LocalFileWallpaperSourceProvider();
            await using var mediaLease = await sourceProvider.AcquireDirectMediaLeaseAsync(
                    CreateLocalMediaReference(mediaPath));
            await using var session = new PuppeteerWallpaperSession();
            var glass = new GlassEffectOptions(
                opacity: 0.78,
                blurPixels: 18,
                saturation: 1.2);
            var options = new WallpaperInjectionOptions(
                generation: 1,
                localMediaPath: mediaLease.ResolvedPath,
                expectedContentLength: mediaLease.Metadata.ContentLength,
                WallpaperMediaKind.Image,
                glass: glass);

            await session.ApplyAsync(endpoint, options);
            Assert.Equal(
                PresentationContractCatalog.CodexShellId,
                session.PresentationContract.ActiveContractId);

            var rendered = await ReadOwnedImageFromIndependentConnectionAsync(
                endpoint,
                TimeSpan.FromSeconds(5),
                inspectHomeSuggestions: true);
            Assert.True(
                rendered.NaturalWidth > 0,
                "ApplyAsync returned successfully even though the owned image did not load.");
            Assert.StartsWith("blob:", rendered.MediaSource, StringComparison.Ordinal);
            Assert.Equal("rgba(0, 0, 0, 0)", rendered.AppBackground);
            Assert.Equal("rgba(0, 0, 0, 0)", rendered.MainBackground);
            Assert.NotEqual("rgba(0, 0, 0, 0)", rendered.AsideBackground);
            Assert.Equal("rgba(0, 0, 0, 0)", rendered.NestedNavigationBackground);
            Assert.NotEqual("rgba(0, 0, 0, 0)", rendered.AssistantBubbleBackground);
            Assert.NotEqual("rgba(0, 0, 0, 0)", rendered.UserBubbleBackground);
            Assert.NotEqual("rgba(0, 0, 0, 0)", rendered.ActivityBackground);
            Assert.NotNull(rendered.HomeSuggestions);
            var homeSuggestions = rendered.HomeSuggestions!;
            AssertRgba([24, 24, 24, 199], homeSuggestions.DarkBase);
            AssertRgba([24, 24, 24, 219], homeSuggestions.DarkHover);
            AssertRgba([24, 24, 24, 219], homeSuggestions.DarkFocus);
            AssertRgba([24, 24, 24, 199], homeSuggestions.DisabledHover);
            AssertRgba([255, 255, 255, 199], homeSuggestions.LightBase);
            AssertRgba([255, 255, 255, 219], homeSuggestions.LightHover);
            AssertRgba([7, 61, 109, 255], homeSuggestions.Unrelated);
            AssertRgba([139, 83, 17, 255], homeSuggestions.List);
            Assert.True(homeSuggestions.FocusVisible);
            Assert.Contains(
                "blur(18px)",
                homeSuggestions.TargetBackdropFilter,
                StringComparison.Ordinal);
            Assert.Contains(
                "saturate(1.2)",
                homeSuggestions.TargetBackdropFilter,
                StringComparison.Ordinal);
            Assert.Contains(
                "blur(18px)",
                homeSuggestions.DisabledBackdropFilter,
                StringComparison.Ordinal);
            Assert.Contains(
                "saturate(1.2)",
                homeSuggestions.DisabledBackdropFilter,
                StringComparison.Ordinal);
            Assert.Equal("none", homeSuggestions.UnrelatedBackdropFilter);
            Assert.Equal("none", homeSuggestions.ListBackdropFilter);

            await using var replacementMediaLease = await sourceProvider.AcquireDirectMediaLeaseAsync(
                    CreateLocalMediaReference(replacementMediaPath));
            var replacementOptions = new WallpaperInjectionOptions(
                generation: 2,
                localMediaPath: replacementMediaLease.ResolvedPath,
                expectedContentLength: replacementMediaLease.Metadata.ContentLength,
                WallpaperMediaKind.Image,
                glass: glass);

            await session.ApplyAsync(endpoint, replacementOptions);

            var replacement = await ReadOwnedImageFromIndependentConnectionAsync(
                endpoint,
                TimeSpan.FromSeconds(5));
            Assert.Equal(2, replacement.Generation);
            Assert.StartsWith("blob:", replacement.MediaSource, StringComparison.Ordinal);
            Assert.NotEqual(rendered.MediaSource, replacement.MediaSource);
            Assert.NotEqual("rgba(0, 0, 0, 0)", replacement.AssistantBubbleBackground);
            Assert.NotEqual("rgba(0, 0, 0, 0)", replacement.UserBubbleBackground);
            Assert.NotEqual("rgba(0, 0, 0, 0)", replacement.ActivityBackground);
        }
        finally
        {
            if (edge is { HasExited: false })
            {
                edge.Kill(entireProcessTree: true);
                await edge.WaitForExitAsync();
            }

            edge?.Dispose();
            if (Directory.Exists(testDirectory))
            {
                await DeleteDirectoryWithRetryAsync(testDirectory);
            }
        }
    }

    private static Task<bool> SetRootThemeAsync(
        IPage page,
        string? className,
        string? dataTheme,
        bool isLight,
        string? surfaceToken)
    {
        var serializedClassName = JsonSerializer.Serialize(className);
        var serializedDataTheme = JsonSerializer.Serialize(dataTheme);
        var serializedSurfaceToken = JsonSerializer.Serialize(surfaceToken);
        var serializedForeground = JsonSerializer.Serialize(
            isLight ? "rgb(26 26 31)" : "rgb(245 245 245)");
        var serializedColorScheme = JsonSerializer.Serialize(isLight ? "light" : "dark");
        return page.EvaluateExpressionAsync<bool>(
            $$"""
            (() => {
              const root = document.documentElement;
              root.classList.remove(
                "light",
                "electron-light",
                "dark",
                "electron-dark"
              );
              root.removeAttribute("data-theme");
              const className = {{serializedClassName}};
              const dataTheme = {{serializedDataTheme}};
              const surfaceToken = {{serializedSurfaceToken}};
              if (className) root.classList.add(className);
              if (dataTheme) root.dataset.theme = dataTheme;
              root.style.color = {{serializedForeground}};
              root.style.colorScheme = {{serializedColorScheme}};
              if (surfaceToken) {
                root.style.setProperty(
                  "--color-token-main-surface-primary",
                  surfaceToken
                );
              } else {
                root.style.removeProperty("--color-token-main-surface-primary");
              }
              return true;
            })()
            """);
    }

    private static async Task<RasterContrastSample[]> CaptureFinalRasterContrastAsync(
        IPage page,
        string marker)
    {
        await page.EvaluateExpressionAsync<bool>(
            """
            new Promise(resolve => requestAnimationFrame(
              () => requestAnimationFrame(() => resolve(true))))
            """);
        var screenshot = await page.ScreenshotBase64Async(new ScreenshotOptions
        {
            Type = ScreenshotType.Png,
            CaptureBeyondViewport = false,
        });
        var imageSource = JsonSerializer.Serialize($"data:image/png;base64,{screenshot}");
        var serializedMarker = JsonSerializer.Serialize(marker);
        return await page.EvaluateExpressionAsync<RasterContrastSample[]>(
            $$"""
            (async () => {
              const image = new Image();
              image.src = {{imageSource}};
              await image.decode();
              const canvas = document.createElement("canvas");
              canvas.width = image.naturalWidth;
              canvas.height = image.naturalHeight;
              const context = canvas.getContext("2d", { willReadFrequently: true });
              if (!context) throw new Error("Screenshot canvas context is unavailable.");
              context.drawImage(image, 0, 0);
              const sample = (surface, selector) => {
                const element = document.querySelector(
                  `#${surface} ${selector}`
                );
                if (!element) {
                  throw new Error(
                    `Missing contrast fixture: ${surface} ${selector}`
                  );
                }
                const bounds = element.getBoundingClientRect();
                const x = Math.floor(bounds.left + bounds.width / 2);
                const y = Math.floor(bounds.top + bounds.height / 2);
                return Array.from(context.getImageData(x, y, 1, 1).data)
                  .slice(0, 3);
              };
              return [
                ["contrast-sidebar", "sidebar"],
                ["contrast-header", "header"],
                ["settings-canvas", "settings"],
                ["contrast-activity", "activity"]
              ].map(([id, surface]) => ({
                marker: {{serializedMarker}},
                surface,
                foreground: sample(id, ".contrast-foreground"),
                background: sample(id, ".contrast-background")
              }));
            })()
            """);
    }

    private static void AssertReadableContrastSamples(RasterContrastSample[] samples)
    {
        Assert.Equal(4, samples.Length);
        Assert.All(samples, AssertWcagNormalTextContrast);
    }

    private static void AssertSurfaceRaster(
        RasterContrastSample[] samples,
        int[] glassRgb,
        int[] activityRgb)
    {
        foreach (var sample in samples)
        {
            var expected = string.Equals(
                sample.Surface,
                "activity",
                StringComparison.Ordinal)
                ? activityRgb
                : glassRgb;
            Assert.Equal(3, sample.Background.Length);
            Assert.True(
                sample.Background
                    .Select((channel, index) => Math.Abs(channel - expected[index]))
                    .All(delta => delta <= 2),
                $"marker={sample.Marker}; surface={sample.Surface}; " +
                $"expected-background=rgb({string.Join(' ', expected)}); " +
                $"actual-background=rgb({string.Join(' ', sample.Background)}); " +
                $"foreground=rgb({string.Join(' ', sample.Foreground)}); " +
                $"ratio={CalculateWcagContrast(sample.Foreground, sample.Background):F2}; " +
                "rgb-tolerance=2");
        }
    }

    private static void AssertWcagNormalTextContrast(RasterContrastSample sample)
    {
        var ratio = CalculateWcagContrast(sample.Foreground, sample.Background);
        Assert.True(
            ratio >= 4.5,
            $"marker={sample.Marker}; surface={sample.Surface}; " +
            $"foreground=rgb({string.Join(' ', sample.Foreground)}); " +
            $"background=rgb({string.Join(' ', sample.Background)}); " +
            $"ratio={ratio:F2}; required=4.50");
    }

    private static double CalculateWcagContrast(int[] foreground, int[] background)
    {
        static double Luminance(int[] rgb)
        {
            static double Linearize(int channel)
            {
                var value = channel / 255d;
                return value <= 0.04045
                    ? value / 12.92
                    : Math.Pow((value + 0.055) / 1.055, 2.4);
            }

            return
                (0.2126 * Linearize(rgb[0])) +
                (0.7152 * Linearize(rgb[1])) +
                (0.0722 * Linearize(rgb[2]));
        }

        var foregroundLuminance = Luminance(foreground);
        var backgroundLuminance = Luminance(background);
        return (Math.Max(foregroundLuminance, backgroundLuminance) + 0.05) /
            (Math.Min(foregroundLuminance, backgroundLuminance) + 0.05);
    }

    private static MediaReference CreateLocalMediaReference(string mediaPath) => new()
    {
        MediaId = Guid.CreateVersion7(),
        SourceKind = MediaSourceKind.LocalFile,
        SourceIdentifier = mediaPath,
        LastKnownKind = MediaKind.Image,
    };

    private static string FindEdge()
    {
        var candidates = new[]
        {
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Microsoft",
                "Edge",
                "Application",
                "msedge.exe"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Microsoft",
                "Edge",
                "Application",
                "msedge.exe"),
        };

        return Assert.Single(candidates, File.Exists);
    }

    private static async Task<RenderedWallpaperState> ReadOwnedImageFromIndependentConnectionAsync(
        VerifiedCdpEndpoint endpoint,
        TimeSpan timeout,
        bool inspectHomeSuggestions = false)
    {
        var browser = await Puppeteer.ConnectAsync(new ConnectOptions
        {
            BrowserWSEndpoint = endpoint.BrowserWebSocketUri.AbsoluteUri,
            DefaultViewport = null,
            ProtocolTimeout = 5_000,
            AcceptInsecureCerts = false,
            NetworkEnabled = false,
        });
        try
        {
            var reviewedTarget = Assert.Single(endpoint.InjectableTargets);
            var pages = await browser.PagesAsync(includeAll: true);
            var page = Assert.Single(
                pages,
                candidate =>
                    !candidate.IsClosed &&
                    Uri.TryCreate(candidate.Url, UriKind.Absolute, out var candidateUri) &&
                    VerifiedCodexPageSelector.IsSameReviewedDocument(
                        candidateUri,
                        reviewedTarget.Url));
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < timeout)
            {
                var complete = await page.EvaluateExpressionAsync<bool>(
                    $"Boolean(document.querySelector('#{InjectionScriptBuilder.RootElementId} > img')?.complete)");
                if (complete)
                {
                    var rendered = await page.EvaluateExpressionAsync<RenderedWallpaperState>(
                        $$"""
                        (() => {
                          const background = selector => {
                            const element = document.querySelector(selector);
                            return element ? getComputedStyle(element).backgroundColor : null;
                          };
                          return {
                            naturalWidth: document.querySelector(
                              '#{{InjectionScriptBuilder.RootElementId}} > img')?.naturalWidth ?? 0,
                            generation: Number(document.querySelector(
                              '#{{InjectionScriptBuilder.RootElementId}}')?.dataset
                                .codexWallpaperGeneration ?? 0),
                            mediaSource: document.querySelector(
                              '#{{InjectionScriptBuilder.RootElementId}} > img')?.currentSrc ?? '',
                            appBackground: background('body > #root'),
                            mainBackground: background('main'),
                            asideBackground: background('aside'),
                            nestedNavigationBackground: background('aside nav'),
                            assistantBubbleBackground: background(
                              '[data-response-annotation-conversation][data-response-annotation-target]'),
                            userBubbleBackground: background('[data-user-message-bubble="true"]'),
                            activityBackground: background('[data-local-conversation-item-target-ids]')
                          };
                        })()
                        """);
                    if (!inspectHomeSuggestions)
                    {
                        return rendered;
                    }

                    var homeSuggestions = await ReadHomeSuggestionRenderingAsync(page);
                    return rendered with { HomeSuggestions = homeSuggestions };
                }

                await Task.Delay(50);
            }

            throw new TimeoutException("The owned image never reached a completed load state.");
        }
        finally
        {
            browser.Disconnect();
        }
    }

    private static async Task<ConversationRendering> AddConversationAndReadRenderingAsync(
        VerifiedCdpEndpoint endpoint)
    {
        var browser = await Puppeteer.ConnectAsync(new ConnectOptions
        {
            BrowserWSEndpoint = endpoint.BrowserWebSocketUri.AbsoluteUri,
            DefaultViewport = null,
            ProtocolTimeout = 5_000,
            AcceptInsecureCerts = false,
            NetworkEnabled = false,
        });
        try
        {
            var reviewedTarget = Assert.Single(endpoint.InjectableTargets);
            var pages = await browser.PagesAsync(includeAll: true);
            var page = Assert.Single(
                pages,
                candidate =>
                    !candidate.IsClosed &&
                    Uri.TryCreate(candidate.Url, UriKind.Absolute, out var candidateUri) &&
                    VerifiedCodexPageSelector.IsSameReviewedDocument(
                        candidateUri,
                        reviewedTarget.Url));

            return await page.EvaluateExpressionAsync<ConversationRendering>(
                $$"""
                (async () => {
                  const main = document.querySelector("main");
                  if (!main) throw new Error("Missing fixture main element.");
                  const ownedStyle = document.querySelector(
                    "#{{InjectionScriptBuilder.StyleElementId}}"
                  );
                  if (!ownedStyle) throw new Error("Missing owned wallpaper style.");

                  const fixtureHost = document.createElement("section");
                  fixtureHost.id = "conversation-swap-fixture";
                  main.append(fixtureHost);
                  const paint = () => new Promise(resolve => requestAnimationFrame(
                    () => requestAnimationFrame(resolve)
                  ));
                  const style = element => getComputedStyle(element);
                  const generation = () => Number(document.querySelector(
                    "#{{InjectionScriptBuilder.RootElementId}}"
                  )?.dataset.codexWallpaperGeneration ?? 0);
                  const ownedStyleCount = () => document.querySelectorAll(
                    "#{{InjectionScriptBuilder.StyleElementId}}"
                  ).length;
                  const createAssistant = annotated => {
                    const unit = document.createElement("div");
                    unit.dataset.contentSearchUnitKey = annotated
                      ? "codex-assistant"
                      : "chatgpt-assistant";
                    const assistant = document.createElement("div");
                    assistant.className = "group flex min-w-0 flex-col";
                    if (annotated) {
                      assistant.dataset.responseAnnotationConversation = "conversation";
                      assistant.dataset.responseAnnotationTarget = "message";
                    }
                    const heading = document.createElement("h4");
                    heading.className = "sr-only select-none";
                    heading.textContent = "ChatGPT said:";
                    const selectedTextTarget = document.createElement("div");
                    selectedTextTarget.dataset.selectedTextOverlayTarget = "";
                    selectedTextTarget.textContent = "assistant";
                    assistant.append(selectedTextTarget);
                    unit.append(heading, assistant);
                    assistant.fixtureRoot = unit;
                    return assistant;
                  };
                  const createNearMiss = () => {
                    const nearMiss = document.createElement("div");
                    nearMiss.className = "group flex min-w-0 flex-col";
                    const heading = document.createElement("h4");
                    heading.className = "sr-only";
                    heading.textContent = "Unrelated selected text:";
                    const selectedTextTarget = document.createElement("div");
                    selectedTextTarget.dataset.selectedTextOverlayTarget = "";
                    selectedTextTarget.textContent = "unrelated";
                    nearMiss.append(heading, selectedTextTarget);
                    return nearMiss;
                  };
                  const readSurface = element => {
                    const computed = style(element);
                    return {
                      background: computed.backgroundColor,
                      borderWidth: computed.borderTopWidth,
                      backdropFilter: computed.backdropFilter,
                      paddingTop: computed.paddingTop,
                      paddingLeft: computed.paddingLeft
                    };
                  };
                  const readReplacement = (name, element) => {
                    const rendered = readSurface(element);
                    return {
                      name,
                      generation: generation(),
                      ownedStyleCount: ownedStyleCount(),
                      styleElementPreserved:
                        document.querySelector(
                          "#{{InjectionScriptBuilder.StyleElementId}}"
                        ) === ownedStyle,
                      visualSentinelMatches:
                        rendered.background !== "rgba(0, 0, 0, 0)" &&
                        rendered.borderWidth !== "0px" &&
                        rendered.backdropFilter.includes("blur(") &&
                        rendered.paddingTop === "12px" &&
                        rendered.paddingLeft === "16px"
                    };
                  };
                  const spaReplacements = [];

                  const annotatedAssistant = createAssistant(true);
                  fixtureHost.replaceChildren(annotatedAssistant.fixtureRoot);
                  await paint();
                  const annotatedRendering = readSurface(annotatedAssistant);
                  spaReplacements.push(
                    readReplacement("codex", annotatedAssistant)
                  );

                  const chatGptAssistant = createAssistant(false);
                  const user = document.createElement("div");
                  user.dataset.userMessageBubble = "true";
                  const activity = document.createElement("div");
                  activity.dataset.localConversationItemTargetIds = "activity";
                  const nearMiss = createNearMiss();
                  fixtureHost.replaceChildren(
                    chatGptAssistant.fixtureRoot,
                    user,
                    activity,
                    nearMiss
                  );
                  await paint();
                  const chatGptRendering = readSurface(chatGptAssistant);
                  const userBackground = style(user).backgroundColor;
                  const activityBackground = style(activity).backgroundColor;
                  const userBorderWidth = style(user).borderTopWidth;
                  const nearMissBackground = style(nearMiss).backgroundColor;
                  const nearMissBorderWidth = style(nearMiss).borderTopWidth;
                  const nearMissBackdropFilter =
                    style(nearMiss).backdropFilter;
                  spaReplacements.push(
                    readReplacement("chatgpt", chatGptAssistant)
                  );

                  const rebuiltAnnotatedAssistant = createAssistant(true);
                  fixtureHost.replaceChildren(
                    rebuiltAnnotatedAssistant.fixtureRoot
                  );
                  await paint();
                  const rebuiltAnnotatedRendering =
                    readSurface(rebuiltAnnotatedAssistant);
                  spaReplacements.push(
                    readReplacement("codex-rebuilt", rebuiltAnnotatedAssistant)
                  );

                  fixtureHost.remove();
                  return {
                    annotatedAssistant: annotatedRendering,
                    chatGptAssistant: chatGptRendering,
                    rebuiltAnnotatedAssistant: rebuiltAnnotatedRendering,
                    userBackground,
                    activityBackground,
                    userBorderWidth,
                    nearMissBackground,
                    nearMissBorderWidth,
                    nearMissBackdropFilter,
                    spaReplacements
                  };
                })()
                """);
        }
        finally
        {
            browser.Disconnect();
        }
    }

    private static async Task<BrowserPortalRendering>
        AddBrowserPortalHostsAndReadRenderingAsync(VerifiedCdpEndpoint endpoint)
    {
        var browser = await Puppeteer.ConnectAsync(new ConnectOptions
        {
            BrowserWSEndpoint = endpoint.BrowserWebSocketUri.AbsoluteUri,
            DefaultViewport = null,
            ProtocolTimeout = 5_000,
            AcceptInsecureCerts = false,
            NetworkEnabled = false,
        });
        try
        {
            var reviewedTarget = Assert.Single(endpoint.InjectableTargets);
            var pages = await browser.PagesAsync(includeAll: true);
            var page = Assert.Single(
                pages,
                candidate =>
                    !candidate.IsClosed &&
                    Uri.TryCreate(candidate.Url, UriKind.Absolute, out var candidateUri) &&
                    VerifiedCodexPageSelector.IsSameReviewedDocument(
                        candidateUri,
                        reviewedTarget.Url));

            return await page.EvaluateExpressionAsync<BrowserPortalRendering>(
                $$"""
                (async () => {
                  const appRoot = document.querySelector("body > #root");
                  const wallpaperRoot = document.querySelector(
                    "#{{InjectionScriptBuilder.RootElementId}}"
                  );
                  const ownedStyle = document.querySelector(
                    "#{{InjectionScriptBuilder.StyleElementId}}"
                  );
                  if (!appRoot || !wallpaperRoot || !ownedStyle) {
                    throw new Error("Missing browser stacking fixture anchors.");
                  }

                  const probe = document.createElement("div");
                  probe.id = "browser-root-stacking-probe";
                  Object.assign(probe.style, {
                    position: "fixed",
                    left: "8px",
                    top: "8px",
                    width: "32px",
                    height: "32px",
                    zIndex: "2147483647",
                    backgroundColor: "rgb(71 72 73)"
                  });
                  appRoot.append(probe);

                  const paint = () => new Promise(resolve => requestAnimationFrame(
                    () => requestAnimationFrame(resolve)
                  ));
                  const generation = () => Number(document.querySelector(
                    "#{{InjectionScriptBuilder.RootElementId}}"
                  )?.dataset.codexWallpaperGeneration ?? 0);
                  const ownedStyleCount = () => document.querySelectorAll(
                    "#{{InjectionScriptBuilder.StyleElementId}}"
                  ).length;
                  const createHost = kind => {
                    const host = document.createElement("div");
                    host.dataset.browserStackingFixture = kind;
                    if (kind === "legacy") {
                      host.dataset.browserSidebarWebview = "true";
                      host.dataset.appShellFocusArea = "browser";
                    } else {
                      host.dataset.browserSidebarWebviewHostRoot = "true";
                    }
                    Object.assign(host.style, {
                      position: "fixed",
                      left: "8px",
                      top: "8px",
                      width: "32px",
                      height: "32px"
                    });
                    if (kind === "hidden") {
                      host.style.pointerEvents = "none";
                      host.style.visibility = "hidden";
                    }
                    const content = document.createElement("div");
                    content.dataset.browserNativeContent = kind;
                    Object.assign(content.style, {
                      position: "absolute",
                      inset: "0",
                      backgroundColor: "rgb(52 53 54)",
                      pointerEvents: "auto"
                    });
                    host.append(content);
                    return { host, content };
                  };
                  const read = (host, content) => {
                    const hostStyle = getComputedStyle(host);
                    const contentStyle = getComputedStyle(content);
                    const topmost = document.elementFromPoint(24, 24);
                    return {
                      generation: generation(),
                      ownedStyleCount: ownedStyleCount(),
                      styleElementPreserved:
                        document.querySelector(
                          "#{{InjectionScriptBuilder.StyleElementId}}"
                        ) === ownedStyle,
                      hostZIndex: hostStyle.zIndex,
                      hostPosition: hostStyle.position,
                      hostPointerEvents: hostStyle.pointerEvents,
                      hostVisibility: hostStyle.visibility,
                      contentBackground: contentStyle.backgroundColor,
                      contentPointerEvents: contentStyle.pointerEvents,
                      contentIsTopmost: topmost === content,
                      rootProbeIsTopmost: topmost === probe
                    };
                  };
                  const mountAndRead = async kind => {
                    const fixture = createHost(kind);
                    document.body.append(fixture.host);
                    await paint();
                    const snapshot = read(fixture.host, fixture.content);
                    fixture.host.remove();
                    await paint();
                    return snapshot;
                  };

                  const modern = await mountAndRead("modern");
                  const legacy = await mountAndRead("legacy");
                  const hidden = await mountAndRead("hidden");
                  const result = {
                    wallpaperRootZIndex: getComputedStyle(wallpaperRoot).zIndex,
                    appRootZIndex: getComputedStyle(appRoot).zIndex,
                    modern,
                    legacy,
                    hidden
                  };
                  probe.remove();
                  return result;
                })()
                """);
        }
        finally
        {
            browser.Disconnect();
        }
    }

    private static async Task AssertConversationTitleChangesPreserveWallpaperAsync(
        VerifiedCdpEndpoint endpoint)
    {
        var browser = await Puppeteer.ConnectAsync(new ConnectOptions
        {
            BrowserWSEndpoint = endpoint.BrowserWebSocketUri.AbsoluteUri,
            DefaultViewport = null,
            ProtocolTimeout = 5_000,
            AcceptInsecureCerts = false,
            NetworkEnabled = false,
        });
        try
        {
            var reviewedTarget = Assert.Single(endpoint.InjectableTargets);
            var pages = await browser.PagesAsync(includeAll: true);
            var page = Assert.Single(
                pages,
                candidate =>
                    !candidate.IsClosed &&
                    Uri.TryCreate(candidate.Url, UriKind.Absolute, out var candidateUri) &&
                    VerifiedCodexPageSelector.IsSameReviewedDocument(
                        candidateUri,
                        reviewedTarget.Url));
            await using var root = await page.QuerySelectorAsync(
                $"#{InjectionScriptBuilder.RootElementId}");
            Assert.NotNull(root);

            // Keep a retained route mounted for more than three production heartbeats.
            // A hidden second shell must not permanently downgrade the active one.
            await page.EvaluateExpressionAsync("""
                (() => {
                  const retained = document.createElement("div");
                  retained.id = "retained-shell-fixture";
                  retained.style.display = "none";
                  const main = document.createElement("main");
                  main.dataset.appShellMainSurface = "default";
                  const viewport = document.createElement("div");
                  viewport.dataset.appShellMainContentLayout = "default";
                  viewport.dataset.appShellRightPanelFullWidth = "false";
                  main.append(viewport);
                  retained.append(main);
                  document.querySelector("#root").append(retained);
                })()
                """);

            foreach (var title in new[] { "整理项目笔记", "Review the release plan", "", "Codex" })
            {
                var previousHeartbeat = await page.EvaluateFunctionAsync<double>(
                    """
                    (title, stateProperty) => {
                      document.title = title;
                      return globalThis[stateProperty].lastHeartbeat;
                    }
                    """,
                    title,
                    InjectionScriptBuilder.StateProperty);
                await using var heartbeat = await page.WaitForFunctionAsync(
                    """
                    (stateProperty, previousHeartbeat) => {
                      const state = globalThis[stateProperty];
                      return state?.mediaReady && state.root.isConnected &&
                        state.lastHeartbeat > previousHeartbeat;
                    }
                    """,
                    new WaitForFunctionOptions { Timeout = 8_000 },
                    InjectionScriptBuilder.StateProperty,
                    previousHeartbeat);
                Assert.True(await root.EvaluateFunctionAsync<bool>(
                    "root => root.isConnected"));
            }

            Assert.True(await page.EvaluateFunctionAsync<bool>(
                """
                stateProperty => {
                  const state = globalThis[stateProperty];
                  return state.glassEnabled && state.advancedSurfacesEnabled &&
                    state.root.dataset.codexWallpaperContrastFallback !== "true";
                }
                """,
                InjectionScriptBuilder.StateProperty));
            await page.EvaluateExpressionAsync("document.querySelector('#retained-shell-fixture').remove()");
        }
        finally
        {
            browser.Disconnect();
        }
    }

    private static async Task<bool[]> ReadPresentationEvidenceScenariosAsync(
        VerifiedCdpEndpoint endpoint)
    {
        var browser = await Puppeteer.ConnectAsync(new ConnectOptions
        {
            BrowserWSEndpoint = endpoint.BrowserWebSocketUri.AbsoluteUri,
            DefaultViewport = null,
            ProtocolTimeout = 5_000,
            AcceptInsecureCerts = false,
            NetworkEnabled = false,
        });
        try
        {
            var reviewedTarget = Assert.Single(endpoint.InjectableTargets);
            var pages = await browser.PagesAsync(includeAll: true);
            var page = Assert.Single(
                pages,
                candidate =>
                    !candidate.IsClosed &&
                    Uri.TryCreate(candidate.Url, UriKind.Absolute, out var candidateUri) &&
                    VerifiedCodexPageSelector.IsSameReviewedDocument(
                        candidateUri,
                        reviewedTarget.Url));
            var probe = PresentationEvidenceScriptBuilder.Build();

            return await page.EvaluateExpressionAsync<bool[]>(
                $$"""
                (() => {
                  const root = document.querySelector("#root");
                  const main = root?.querySelector(
                    "main[data-app-shell-main-surface]"
                  );
                  const header = main?.querySelector(
                    "header[data-app-shell-application-menu-bar]" +
                    "[data-app-shell-header-edge-scroll]"
                  );
                  const viewport =
                    main?.querySelector(
                      "[data-app-shell-main-content-layout]" +
                      "[data-app-shell-right-panel-full-width]"
                    );
                  if (!root || !header || !main || !viewport) {
                    throw new Error("Missing presentation evidence fixture anchors.");
                  }

                  const aside = document.createElement("aside");
                  root.append(aside);
                  const read = () => {
                    const evidence = JSON.parse({{probe}});
                    return [evidence.globalStructure, evidence.shellStructure];
                  };
                  const results = [];

                  header.removeAttribute("data-app-shell-application-menu-bar");
                  header.removeAttribute("data-app-shell-header-edge-scroll");
                  viewport.removeAttribute("data-app-shell-main-content-layout");
                  viewport.removeAttribute("data-app-shell-right-panel-full-width");
                  results.push(...read());

                  header.dataset.appShellApplicationMenuBar = "true";
                  header.dataset.appShellHeaderEdgeScroll = "false";
                  results.push(...read());

                  header.removeAttribute("data-app-shell-application-menu-bar");
                  header.removeAttribute("data-app-shell-header-edge-scroll");
                  viewport.dataset.appShellMainContentLayout = "default";
                  viewport.dataset.appShellRightPanelFullWidth = "false";
                  results.push(...read());

                  header.dataset.appShellApplicationMenuBar = "true";
                  header.dataset.appShellHeaderEdgeScroll = "false";
                  results.push(...read());
                  aside.remove();
                  return results;
                })()
                """);
        }
        finally
        {
            browser.Disconnect();
        }
    }

    private static async Task<ShellSurfaceTransitionRendering>
        AddShellSurfacesAndReadRenderingAsync(VerifiedCdpEndpoint endpoint)
    {
        var browser = await Puppeteer.ConnectAsync(new ConnectOptions
        {
            BrowserWSEndpoint = endpoint.BrowserWebSocketUri.AbsoluteUri,
            DefaultViewport = null,
            ProtocolTimeout = 5_000,
            AcceptInsecureCerts = false,
            NetworkEnabled = false,
        });
        try
        {
            var reviewedTarget = Assert.Single(endpoint.InjectableTargets);
            var pages = await browser.PagesAsync(includeAll: true);
            var page = Assert.Single(
                pages,
                candidate =>
                    !candidate.IsClosed &&
                    Uri.TryCreate(candidate.Url, UriKind.Absolute, out var candidateUri) &&
                    VerifiedCodexPageSelector.IsSameReviewedDocument(
                        candidateUri,
                        reviewedTarget.Url));

            return await page.EvaluateExpressionAsync<ShellSurfaceTransitionRendering>(
                $$"""
                (async () => {
                  const host = document.querySelector("#root");
                  if (!host) throw new Error("Missing fixture root element.");

                  const nativeStyles = document.createElement("style");
                  nativeStyles.textContent = `
                    .bg-token-main-surface-primary {
                      background-color: rgb(24 24 24);
                    }
                    .launcher-action-card {
                      background-color: rgb(41 42 43);
                    }
                    #application-menu-top-bar,
                    #edge-header,
                    #header-context {
                      background-color: rgb(24 24 24);
                      -webkit-backdrop-filter: blur(2px);
                      backdrop-filter: blur(2px);
                    }
                    #generic-header-near-miss {
                      background-color: rgb(61 62 63);
                      -webkit-backdrop-filter: blur(3px);
                      backdrop-filter: blur(3px);
                    }
                    #header-context {
                      border: 1px solid rgb(90 91 92);
                    }
                    #right-header-slot {
                      background-color: rgb(52 53 54);
                    }
                    #right-header-close-button,
                    #right-tab-close-button {
                      background-color: rgb(71 72 73);
                      pointer-events: auto;
                    }
                    #main-content-frame {
                      border-top: 0.5px solid rgb(90 91 92);
                    }
                    #main-content-top-fade,
                    #unrelated-main-gradient {
                      width: 64px;
                      height: 16px;
                      background-image: linear-gradient(
                        to bottom,
                        rgb(24 24 24),
                        rgba(24, 24, 24, 0));
                    }
                  `;
                  document.head.append(nativeStyles);

                  const main = document.querySelector(
                    "main[data-app-shell-main-surface]"
                  );
                  if (!main) throw new Error("Missing fixture main element.");
                  document.documentElement.dataset.codexWindowType = "electron";
                  document.documentElement.dataset.codexWindowChrome = "application-menu";
                  const appShellFrame = document.createElement("div");
                  appShellFrame.className = "relative flex flex-col";
                  const applicationMenuTopBar = document.createElement("div");
                  applicationMenuTopBar.id = "application-menu-top-bar";
                  applicationMenuTopBar.className = "_ApplicationMenuTopBar_26_727_global_1";
                  const applicationMenuLeadingControls = document.createElement("div");
                  const applicationMenuBar = document.createElement("div");
                  applicationMenuBar.setAttribute("role", "menubar");
                  applicationMenuBar.dataset.orientation = "horizontal";
                  applicationMenuTopBar.append(
                    applicationMenuLeadingControls,
                    applicationMenuBar
                  );
                  appShellFrame.append(applicationMenuTopBar);
                  host.prepend(appShellFrame);
                  const edgeHeader = main.querySelector(
                    "header[data-app-shell-application-menu-bar]" +
                    "[data-app-shell-header-edge-scroll]"
                  );
                  if (!edgeHeader) {
                    throw new Error("Missing fixture application header.");
                  }
                  edgeHeader.id = "edge-header";
                  const headerContext = document.createElement("div");
                  headerContext.id = "header-context";
                  headerContext.dataset.testid = "app-shell-header-context-menu-surface";
                  const headerMenuButton = document.createElement("button");
                  headerMenuButton.textContent = "Plan";
                  headerContext.append(headerMenuButton);
                  const rightHeaderSlot = document.createElement("div");
                  rightHeaderSlot.id = "right-header-slot";
                  const rightHeaderCloseButton = document.createElement("button");
                  rightHeaderCloseButton.id = "right-header-close-button";
                  rightHeaderCloseButton.textContent = "Close";
                  rightHeaderSlot.append(rightHeaderCloseButton);
                  edgeHeader.append(headerContext, rightHeaderSlot);

                  const genericHeader = document.createElement("header");
                  genericHeader.id = "generic-header-near-miss";
                  genericHeader.className = "_genericHeader_26_727_1";
                  const mainViewport = main.querySelector(
                    "[data-app-shell-main-content-layout]" +
                    "[data-app-shell-right-panel-full-width]"
                  );
                  if (!mainViewport) {
                    throw new Error("Missing fixture main viewport.");
                  }
                  const mainContentFrame = document.createElement("div");
                  mainContentFrame.id = "main-content-frame";
                  mainContentFrame.className = "_threadEdgeDivider_26_727_2";
                  mainContentFrame.dataset.appShellThreadEdgeDivider = "true";
                  const mainContentTopFade = document.createElement("div");
                  mainContentTopFade.id = "main-content-top-fade";
                  mainContentTopFade.className = "_mainContentTopFade_26_727_2";
                  mainContentTopFade.dataset.appShellMainContentTopFade = "visible";
                  const unrelatedMainGradient = document.createElement("div");
                  unrelatedMainGradient.id = "unrelated-main-gradient";
                  unrelatedMainGradient.className =
                    "bg-gradient-to-b from-token-main-surface-primary";
                  mainContentFrame.append(mainContentTopFade, unrelatedMainGradient);
                  mainViewport.append(mainContentFrame);

                  const rightAside = document.createElement("aside");
                  rightAside.dataset.appShellFocusArea = "right-panel";
                  const positioner = document.createElement("div");
                  const primarySibling = document.createElement("div");
                  primarySibling.id = "launcher-primary-sibling";
                  primarySibling.className = "bg-token-main-surface-primary";
                  const shell = document.createElement("div");
                  shell.id = "launcher-shell";
                  shell.className = "bg-token-main-surface-primary";
                  const shellLayout = document.createElement("div");
                  const tabs = document.createElement("div");
                  tabs.id = "launcher-tabs";
                  tabs.className = "bg-token-main-surface-primary";
                  tabs.dataset.appShellTabs = "true";
                  const toolbar = document.createElement("div");
                  toolbar.id = "launcher-toolbar";
                  toolbar.className = "bg-token-main-surface-primary";
                  const tabStrip = document.createElement("div");
                  tabStrip.dataset.appShellTabStripController = "right";
                  const closeButton = document.createElement("button");
                  closeButton.id = "right-tab-close-button";
                  closeButton.dataset.appShellTabCloseButton = "true";
                  closeButton.textContent = "Close tab";
                  tabStrip.append(closeButton);
                  const zeroSizeSticky = document.createElement("div");
                  zeroSizeSticky.id = "launcher-zero-size-sticky";
                  zeroSizeSticky.className = "bg-token-main-surface-primary";
                  toolbar.append(tabStrip, zeroSizeSticky);

                  const launcherContent = document.createElement("div");
                  launcherContent.id = "launcher-content";
                  const scrollContent = document.createElement("div");
                  scrollContent.id = "launcher-scroll-content";
                  scrollContent.className = "bg-token-main-surface-primary";
                  const centerLayout = document.createElement("div");
                  const centerSticky = document.createElement("div");
                  centerSticky.id = "launcher-center-sticky";
                  centerSticky.className = "bg-token-main-surface-primary";
                  for (const name of ["Review", "Terminal", "Browser", "Files", "Tasks"]) {
                    const card = document.createElement("button");
                    card.className = "launcher-action-card";
                    card.textContent = name;
                    centerSticky.append(card);
                  }
                  centerLayout.append(centerSticky);
                  scrollContent.append(centerLayout);
                  launcherContent.append(scrollContent);
                  tabs.append(toolbar, launcherContent);
                  shellLayout.append(tabs);
                  shell.append(shellLayout);
                  positioner.append(primarySibling, shell);
                  rightAside.append(positioner);
                  host.append(genericHeader, rightAside);

                  const style = element => getComputedStyle(element);
                  const background = element => style(element).backgroundColor;
                  const filter = element => style(element).backdropFilter;
                  const generation = () => Number(document.querySelector(
                    "#{{InjectionScriptBuilder.RootElementId}}"
                  )?.dataset.codexWallpaperGeneration ?? 0);
                  const ownedStyleCount = () => document.querySelectorAll(
                    "#{{InjectionScriptBuilder.StyleElementId}}"
                  ).length;
                  const emptyStateMatchCount = () => document.querySelectorAll(
                    'aside[data-app-shell-focus-area="right-panel"] ' +
                    '[data-app-shell-tabs="true"]' +
                    ':not(:has([data-app-shell-tab-panel-controller]))'
                  ).length;
                  const ownedStyle = document.querySelector(
                    "#{{InjectionScriptBuilder.StyleElementId}}"
                  );

                  await new Promise(resolve => requestAnimationFrame(resolve));
                  const emptyLauncher = {
                    generation: generation(),
                    ownedStyleCount: ownedStyleCount(),
                    emptyStateMatchCount: emptyStateMatchCount(),
                    shellBackground: background(shell),
                    shellBackdropFilter: filter(shell),
                    primarySiblingBackground: background(primarySibling),
                    primarySiblingBackdropFilter: filter(primarySibling),
                    tabsBackground: background(tabs),
                    toolbarBackground: background(toolbar),
                    zeroSizeStickyBackground: background(zeroSizeSticky),
                    scrollBackground: background(scrollContent),
                    centerStickyBackground: background(centerSticky),
                    chromeBackdropFilters: [
                      tabs,
                      toolbar,
                      zeroSizeSticky,
                      scrollContent,
                      centerSticky
                    ].map(filter),
                    actionCardBackgrounds: Array.from(
                      centerSticky.querySelectorAll(".launcher-action-card"),
                      background)
                  };
                  const headers = {
                    genericBackground: background(genericHeader),
                    genericBackdropFilter: filter(genericHeader),
                    applicationMenuBackground: background(applicationMenuTopBar),
                    applicationMenuBackdropFilter: filter(applicationMenuTopBar),
                    edgeBackground: background(edgeHeader),
                    edgeBackdropFilter: filter(edgeHeader),
                    contextBackground: background(headerContext),
                    contextBackdropFilter: filter(headerContext),
                    contextBorderColor: style(headerContext).borderTopColor,
                    rightSlotBackground: background(rightHeaderSlot),
                    closeButtonBackground: background(rightHeaderCloseButton),
                    closeButtonPointerEvents: style(rightHeaderCloseButton).pointerEvents
                  };
                  const coldStartTopFade = document.querySelector(
                    "#initial-main-content-top-fade"
                  );
                  if (!coldStartTopFade) {
                    throw new Error("Missing cold-start top fade fixture.");
                  }
                  const coldStartVisibleBackgroundImage =
                    style(coldStartTopFade).backgroundImage;
                  const visibleBackgroundImage =
                    style(mainContentTopFade).backgroundImage;
                  mainContentTopFade.dataset.appShellMainContentTopFade = "full-bleed";
                  await new Promise(resolve => requestAnimationFrame(resolve));
                  const fullBleedBackgroundImage =
                    style(mainContentTopFade).backgroundImage;
                  mainContentTopFade.dataset.appShellMainContentTopFade = "hidden";
                  await new Promise(resolve => requestAnimationFrame(resolve));
                  const hiddenBackgroundImage =
                    style(mainContentTopFade).backgroundImage;
                  const rebuiltTopFade = mainContentTopFade.cloneNode(true);
                  rebuiltTopFade.dataset.appShellMainContentTopFade = "visible";
                  mainContentTopFade.replaceWith(rebuiltTopFade);
                  await new Promise(resolve => requestAnimationFrame(resolve));
                  const rebuiltBackgroundImage =
                    style(rebuiltTopFade).backgroundImage;
                  const mainContent = {
                    coldStartVisibleBackgroundImage,
                    visibleBackgroundImage,
                    fullBleedBackgroundImage,
                    hiddenBackgroundImage,
                    rebuiltBackgroundImage,
                    unrelatedGradientBackgroundImage:
                      style(unrelatedMainGradient).backgroundImage,
                    frameBorderTopWidthDeclaration: Array.from(nativeStyles.sheet.cssRules)
                      .find(rule => rule.selectorText === "#main-content-frame")
                      ?.style.borderTopWidth ?? "",
                    frameComputedBorderTopWidth:
                      style(mainContentFrame).borderTopWidth
                  };

                  launcherContent.remove();
                  const tabpanel = document.createElement("div");
                  tabpanel.setAttribute("role", "tabpanel");
                  tabpanel.dataset.appShellTabPanelController = "right";
                  const fileLayout = document.createElement("div");
                  fileLayout.id = "right-file-layout";
                  fileLayout.className = "bg-token-main-surface-primary";
                  const editor = document.createElement("div");
                  editor.id = "right-editor";
                  editor.className = "monaco-editor bg-token-main-surface-primary";
                  fileLayout.append(editor);
                  tabpanel.append(fileLayout);
                  tabs.append(tabpanel);

                  await new Promise(resolve => requestAnimationFrame(
                    () => requestAnimationFrame(resolve)
                  ));
                  const populatedPanel = {
                    generation: generation(),
                    ownedStyleCount: ownedStyleCount(),
                    emptyStateMatchCount: emptyStateMatchCount(),
                    rightControllerCount: document.querySelectorAll(
                      '[data-app-shell-tab-panel-controller="right"]'
                    ).length,
                    shellBackground: background(shell),
                    shellBackdropFilter: filter(shell),
                    tabsBackground: background(tabs),
                    toolbarBackground: background(toolbar),
                    fileLayoutBackground: background(fileLayout),
                    editorBackground: background(editor),
                    closeButtonPointerEvents: style(closeButton).pointerEvents
                  };

                  return {
                    emptyLauncher,
                    populatedPanel,
                    headers,
                    mainContent,
                    styleElementPreserved:
                      ownedStyle !== null &&
                      document.querySelector(
                        "#{{InjectionScriptBuilder.StyleElementId}}"
                      ) === ownedStyle
                  };
                })()
                """);
        }
        finally
        {
            browser.Disconnect();
        }
    }

    private static async Task AssertRouteAndChangedFilesSurfacesAsync(
        VerifiedCdpEndpoint endpoint)
    {
        var browser = await Puppeteer.ConnectAsync(new ConnectOptions
        {
            BrowserWSEndpoint = endpoint.BrowserWebSocketUri.AbsoluteUri,
            DefaultViewport = null,
            ProtocolTimeout = 5_000,
            AcceptInsecureCerts = false,
            NetworkEnabled = false,
        });
        try
        {
            var reviewedTarget = Assert.Single(endpoint.InjectableTargets);
            var pages = await browser.PagesAsync(includeAll: true);
            var page = Assert.Single(
                pages,
                candidate =>
                    !candidate.IsClosed &&
                    Uri.TryCreate(candidate.Url, UriKind.Absolute, out var candidateUri) &&
                    VerifiedCodexPageSelector.IsSameReviewedDocument(
                        candidateUri,
                        reviewedTarget.Url));

            var initial = await page.EvaluateExpressionAsync<RouteFixtureRendering>(
                $$"""
                (async () => {
                  const main = document.querySelector("main");
                  if (!main) throw new Error("Missing fixture main element.");
                  const ownedStyle = document.querySelector(
                    "#{{InjectionScriptBuilder.StyleElementId}}"
                  );
                  if (!ownedStyle) throw new Error("Missing owned wallpaper style.");

                  const nativeStyles = document.createElement("style");
                  nativeStyles.id = "route-surface-native-styles";
                  nativeStyles.textContent = `
                    .bg-token-main-surface-primary,
                    [class~="electron:bg-token-main-surface-primary"] {
                      background-color: rgb(24 24 24);
                      -webkit-backdrop-filter: none;
                      backdrop-filter: none;
                    }
                    [data-protected-route-surface] {
                      background-color: rgb(41 42 43);
                      -webkit-backdrop-filter: none;
                      backdrop-filter: none;
                    }
                    [data-route-sticky] {
                      position: sticky;
                    }
                    [data-route-sticky]::after {
                      content: "";
                      position: absolute;
                      top: 100%;
                      right: 0;
                      left: 0;
                      height: 32px;
                      background-image: linear-gradient(
                        to bottom,
                        rgb(24 24 24),
                        rgba(24, 24, 24, 0));
                    }
                    [data-native-changed-files-fade] {
                      background-image: linear-gradient(
                        to top,
                        rgb(24 24 24),
                        rgba(24, 24, 24, 0));
                    }
                    #pull-request-detail-shell {
                      border-left: 1px solid rgb(90 91 92);
                    }
                    #settings-canvas {
                      display: flex;
                      flex-direction: column;
                      overflow-y: auto;
                      border-radius: 17px;
                      box-shadow: rgb(1 2 3) 0 0 0 3px;
                    }
                  `;
                  document.head.append(nativeStyles);

                  const fixtureHost = document.createElement("div");
                  fixtureHost.id = "route-surface-fixture-host";
                  main.append(fixtureHost);

                  const create = (tag, id, className = "") => {
                    const node = document.createElement(tag);
                    if (id) node.id = id;
                    if (className) node.className = className;
                    return node;
                  };
                  const createProtectedSurface = (id, extraClass = "") => {
                    const surface = create(
                      "div",
                      id,
                      `bg-token-main-surface-primary ${extraClass}`.trim()
                    );
                    surface.dataset.protectedRouteSurface = "true";
                    return surface;
                  };
                  const createSticky = (id, searchId) => {
                    const sticky = create(
                      "div",
                      id,
                      "sticky z-30 bg-token-main-surface-primary"
                    );
                    sticky.dataset.routeSticky = "true";
                    sticky.append(create("input", searchId));
                    return sticky;
                  };

                  const createPlugins = () => {
                    const route = create("div", "plugins-route");
                    route.append(
                      createSticky("plugins-sticky", "plugins-page-search"),
                      createProtectedSurface("plugins-card", "plugin-card")
                    );
                    return route;
                  };
                  const createScheduled = () => {
                    const route = create("div", "scheduled-route");
                    route.append(
                      createSticky("scheduled-sticky", "scheduled-page-search"),
                      createProtectedSurface("scheduled-row", "scheduled-task-row")
                    );
                    return route;
                  };
                  const createSites = () => {
                    const route = create(
                      "div",
                      "sites-route",
                      "flex h-full min-h-0 flex-col bg-token-main-surface-primary"
                    );
                    route.append(
                      createSticky("sites-sticky", "appgen-site-search"),
                      createProtectedSurface("sites-card", "site-card")
                    );
                    return route;
                  };
                  const createPullRequests = () => {
                    const layout = create(
                      "div",
                      "pull-request-layout",
                      "relative isolate flex min-h-0 flex-1 overflow-hidden"
                    );
                    const viewport = create(
                      "div",
                      "pull-request-viewport",
                      "_mainContentLayout_26_727_3"
                    );
                    viewport.dataset.appShellMainContentLayout = "default";
                    viewport.dataset.appShellRightPanelFullWidth = "false";
                    const route = create(
                      "div",
                      "pull-request-route",
                      "flex h-full min-h-0 w-full flex-col " +
                        "bg-token-main-surface-primary"
                    );
                    route.append(
                      createSticky(
                        "pull-request-sticky",
                        "pull-request-inbox-search"
                      ),
                      createProtectedSurface("pull-request-card", "review-card")
                    );
                    viewport.append(route);
                    const aside = create("aside", "pull-request-detail-aside");
                    aside.dataset.appShellFocusArea = "right-panel";
                    const shellFrame = create(
                      "div",
                      "pull-request-detail-shell-frame",
                      "absolute inset-0 min-h-0 min-w-0 overflow-hidden"
                    );
                    const detailShell = create(
                      "div",
                      "pull-request-detail-shell",
                      "absolute top-0 bottom-0 left-0 min-w-0 " +
                        "bg-token-main-surface-primary border-l " +
                        "border-token-border-default"
                    );
                    const portalBoundary = create(
                      "div",
                      "pull-request-detail-portal-boundary",
                      "h-full min-h-0 min-w-0 overflow-hidden"
                    );
                    const portalHeight = create(
                      "div",
                      "pull-request-detail-portal-height",
                      "h-full"
                    );
                    const detailSection = create(
                      "section",
                      "pull-request-detail-section",
                      "h-full min-h-0 min-w-0 bg-token-main-surface-primary"
                    );
                    const detailRoot = create(
                      "div",
                      "pull-request-detail-root",
                      "@container/app-shell-detail-panel flex h-full min-h-0 " +
                        "flex-col bg-token-main-surface-primary"
                    );
                    detailRoot.append(
                      createProtectedSurface("pull-request-diff", "diff-view"),
                      createProtectedSurface("pull-request-editor", "monaco-editor")
                    );
                    detailSection.append(detailRoot);
                    portalHeight.append(detailSection);
                    portalBoundary.append(portalHeight);
                    detailShell.append(portalBoundary);
                    shellFrame.append(detailShell);
                    aside.append(shellFrame);
                    layout.append(viewport, aside);
                    return layout;
                  };
                  const createSettings = () => {
                    const layout = create(
                      "div",
                      "settings-layout",
                      "relative isolate flex max-h-full min-h-0 w-full flex-1"
                    );
                    const navigation = create(
                      "aside",
                      "settings-navigation",
                      "app-shell-left-panel"
                    );
                    const generalNavigationItem = create(
                      "button",
                      "settings-general"
                    );
                    generalNavigationItem.dataset.settingsPanelSlug = "general";
                    const keyboardNavigationItem = create(
                      "button",
                      "settings-keyboard-shortcuts"
                    );
                    keyboardNavigationItem.dataset.settingsPanelSlug =
                      "keyboard-shortcuts";
                    keyboardNavigationItem.setAttribute("aria-current", "page");
                    navigation.append(
                      generalNavigationItem,
                      keyboardNavigationItem
                    );
                    const outerMain = create(
                      "main",
                      "settings-outer-main",
                      "_mainSurface_26_727_3"
                    );
                    outerMain.dataset.appShellMainSurface = "default";
                    const contentBoundary = create(
                      "div",
                      "settings-content-boundary",
                      "relative isolate flex min-h-0 flex-1 overflow-hidden"
                    );
                    const viewport = create(
                      "div",
                      "settings-content-viewport",
                      "_mainContentLayout_26_727_4"
                    );
                    viewport.dataset.appShellMainContentLayout = "default";
                    viewport.dataset.appShellRightPanelFullWidth = "false";
                    const frame = create(
                      "div",
                      "settings-content-frame",
                      "_threadEdgeDivider_26_727_3"
                    );
                    frame.dataset.appShellThreadEdgeDivider = "true";
                    const flexBoundary = create(
                      "div",
                      "settings-flex-boundary",
                      "relative flex min-h-0 flex-1"
                    );
                    const sizeBoundary = create(
                      "div",
                      "settings-size-boundary",
                      "h-full min-h-0 min-w-0 flex-1"
                    );
                    const visibleBoundary = create(
                      "div",
                      "settings-visible-boundary",
                      "h-full min-w-0 overflow-visible"
                    );
                    const canvas = create(
                      "div",
                      "settings-canvas",
                      "flex h-full min-h-0 flex-col electron:overflow-hidden electron:bg-token-main-surface-primary electron:elevation-prominent windows:rounded-tl-lg"
                    );
                    const keyboardSticky = create(
                      "div",
                      "keyboard-sticky",
                      "sticky z-30 bg-token-main-surface-primary"
                    );
                    keyboardSticky.dataset.routeSticky = "true";
                    const keyboardSearch = create(
                      "input",
                      "keyboard-search",
                      "bg-token-main-surface-primary"
                    );
                    keyboardSearch.setAttribute("type", "text");
                    keyboardSearch.dataset.protectedRouteSurface = "true";
                    keyboardSticky.append(keyboardSearch);
                    const keyboardShortcutRow = createProtectedSurface(
                      "keyboard-shortcut-row",
                      "keyboard-shortcut-row"
                    );
                    const keyboardNearMissSticky = createSticky(
                      "keyboard-near-miss-sticky",
                      "keyboard-near-miss-search"
                    );
                    canvas.append(
                      keyboardSticky,
                      keyboardShortcutRow,
                      keyboardNearMissSticky,
                      createProtectedSurface("settings-card", "settings-card")
                    );
                    visibleBoundary.append(canvas);
                    sizeBoundary.append(visibleBoundary);
                    flexBoundary.append(sizeBoundary);
                    frame.append(flexBoundary);
                    viewport.append(frame);
                    contentBoundary.append(viewport);
                    outerMain.append(contentBoundary);
                    layout.append(navigation, outerMain);
                    return layout;
                  };
                  const createChangedFiles = () => {
                    const composer = create(
                      "div",
                      "changed-files-composer-root"
                    );
                    composer.dataset.codexComposerRoot = "true";
                    const portal = create("div", "changed-files-portal");
                    portal.dataset.aboveComposerPortal = "true";
                    const fixedContent = create(
                      "div",
                      "changed-files-fixed-content"
                    );
                    fixedContent.dataset.inProgressFixedContent = "true";
                    const row = create(
                      "div",
                      "changed-files-row",
                      "absolute inset-x-0 bottom-1 flex min-h-7 items-center " +
                        "justify-center gap-2 pb-1"
                    );
                    const fade = create(
                      "div",
                      "changed-files-fade",
                      "pointer-events-none absolute inset-x-0 -bottom-1 h-7 " +
                        "bg-gradient-to-t from-token-main-surface-primary " +
                        "to-transparent"
                    );
                    fade.dataset.nativeChangedFilesFade = "true";
                    row.append(
                      fade,
                      createProtectedSurface(
                        "changed-files-summary",
                        "changed-files-summary"
                      )
                    );
                    fixedContent.append(row);
                    portal.append(fixedContent);
                    composer.append(
                      portal,
                      createProtectedSurface(
                        "composer-surface",
                        "composer-surface"
                      )
                    );
                    return composer;
                  };

                  const factories = [
                    ["plugins", createPlugins],
                    ["scheduled", createScheduled],
                    ["sites", createSites],
                    ["pull-requests", createPullRequests],
                    ["settings", createSettings],
                    ["changed-files", createChangedFiles]
                  ];
                  const styleNode = () => document.querySelector(
                    "#{{InjectionScriptBuilder.StyleElementId}}"
                  );
                  const generation = () => Number(document.querySelector(
                    "#{{InjectionScriptBuilder.RootElementId}}"
                  )?.dataset.codexWallpaperGeneration ?? 0);
                  const ownedStyleCount = () => document.querySelectorAll(
                    "#{{InjectionScriptBuilder.StyleElementId}}"
                  ).length;
                  const paint = () => new Promise(resolve => requestAnimationFrame(
                    () => requestAnimationFrame(resolve)
                  ));
                  const style = element => getComputedStyle(element);
                  const required = id => {
                    const element = document.getElementById(id);
                    if (!element) throw new Error(`Missing route fixture: ${id}`);
                    return element;
                  };
                  const background = id => style(required(id)).backgroundColor;
                  const filter = id => style(required(id)).backdropFilter;
                  const afterBackgroundImage = id =>
                    getComputedStyle(required(id), "::after").backgroundImage;
                  const isGlass = id =>
                    background(id) === "rgba(16, 18, 24, 0.36)" &&
                    filter(id).includes("blur(") &&
                    filter(id).includes("saturate(");
                  const isTransparent = id =>
                    background(id) === "rgba(0, 0, 0, 0)";
                  const hasNoBackdrop = id => filter(id) === "none";
                  const hasGlassGradient = id => {
                    const image = afterBackgroundImage(id);
                    return image.includes("linear-gradient(") &&
                      image.includes("rgba(16, 18, 24, 0.36)") &&
                      image.includes("rgba(0, 0, 0, 0)");
                  };
                  const routeVisualMatches = name => {
                    switch (name) {
                      case "plugins":
                        return isTransparent("plugins-sticky") &&
                          hasNoBackdrop("plugins-sticky") &&
                          afterBackgroundImage("plugins-sticky") === "none";
                      case "scheduled":
                        return isTransparent("scheduled-sticky") &&
                          hasNoBackdrop("scheduled-sticky") &&
                          afterBackgroundImage("scheduled-sticky") === "none";
                      case "sites":
                        return isGlass("sites-route") &&
                          isTransparent("sites-sticky") &&
                          afterBackgroundImage("sites-sticky") === "none";
                      case "pull-requests":
                        return isGlass("pull-request-route") &&
                          isGlass("pull-request-detail-shell") &&
                          isTransparent("pull-request-sticky") &&
                          afterBackgroundImage("pull-request-sticky") === "none" &&
                          isTransparent("pull-request-detail-section") &&
                          isTransparent("pull-request-detail-root");
                      case "settings":
                        return isGlass("settings-canvas") &&
                          isTransparent("keyboard-sticky") &&
                          hasNoBackdrop("keyboard-sticky") &&
                          afterBackgroundImage("keyboard-sticky") === "none" &&
                          background("keyboard-search") === "rgb(41, 42, 43)" &&
                          background("keyboard-shortcut-row") ===
                            "rgb(41, 42, 43)" &&
                          background("keyboard-near-miss-sticky") ===
                            "rgb(24, 24, 24)" &&
                          hasNoBackdrop("keyboard-near-miss-sticky") &&
                          afterBackgroundImage("keyboard-near-miss-sticky")
                            .includes("linear-gradient(");
                      case "changed-files":
                        return style(required("changed-files-fade"))
                          .backgroundImage === "none" &&
                          background("composer-surface") === "rgb(41, 42, 43)";
                      default:
                        return false;
                    }
                  };
                  const spaReplacements = [];
                  for (const [name, factory] of factories) {
                    fixtureHost.replaceChildren(factory());
                    await paint();
                    spaReplacements.push({
                      name,
                      generation: generation(),
                      ownedStyleCount: ownedStyleCount(),
                      styleElementPreserved: styleNode() === ownedStyle,
                      visualSentinelMatches: routeVisualMatches(name)
                    });
                  }

                  fixtureHost.replaceChildren(...factories.map(([, factory]) => factory()));
                  await paint();

                  const read = () => {
                    const state = globalThis[
                      {{JsonSerializer.Serialize(InjectionScriptBuilder.StateProperty)}}
                    ];
                    return {
                      generation: generation(),
                      ownedStyleCount: ownedStyleCount(),
                      styleElementPreserved: styleNode() === ownedStyle,
                      glassEnabled: Boolean(state?.glassEnabled),
                      advancedSurfacesEnabled:
                        Boolean(state?.advancedSurfacesEnabled),
                      pluginStickyBackground: background("plugins-sticky"),
                      pluginStickyBackdropFilter: filter("plugins-sticky"),
                      pluginStickyAfterBackgroundImage:
                        afterBackgroundImage("plugins-sticky"),
                      scheduledStickyBackground: background("scheduled-sticky"),
                      scheduledStickyBackdropFilter: filter("scheduled-sticky"),
                      scheduledStickyAfterBackgroundImage:
                        afterBackgroundImage("scheduled-sticky"),
                      sitesRootBackground: background("sites-route"),
                      sitesRootBackdropFilter: filter("sites-route"),
                      sitesStickyBackground: background("sites-sticky"),
                      sitesStickyAfterBackgroundImage:
                        afterBackgroundImage("sites-sticky"),
                      pullRequestRootBackground: background("pull-request-route"),
                      pullRequestRootBackdropFilter: filter("pull-request-route"),
                      pullRequestStickyBackground:
                        background("pull-request-sticky"),
                      pullRequestStickyAfterBackgroundImage:
                        afterBackgroundImage("pull-request-sticky"),
                      pullRequestDetailShellBackground:
                        background("pull-request-detail-shell"),
                      pullRequestDetailShellBackdropFilter:
                        filter("pull-request-detail-shell"),
                      pullRequestDetailSectionBackground:
                        background("pull-request-detail-section"),
                      pullRequestDetailSectionBackdropFilter:
                        filter("pull-request-detail-section"),
                      pullRequestDetailRootBackground:
                        background("pull-request-detail-root"),
                      pullRequestDetailRootBackdropFilter:
                        filter("pull-request-detail-root"),
                      pullRequestDetailBorderLeftWidth:
                        style(required("pull-request-detail-shell")).borderLeftWidth,
                      pullRequestDetailBorderLeftStyle:
                        style(required("pull-request-detail-shell")).borderLeftStyle,
                      pullRequestDetailBorderLeftColor:
                        style(required("pull-request-detail-shell")).borderLeftColor,
                      settingsCanvasBackground: background("settings-canvas"),
                      settingsCanvasBackdropFilter: filter("settings-canvas"),
                      settingsCanvasBorderRadius:
                        style(required("settings-canvas")).borderRadius,
                      settingsCanvasBoxShadow:
                        style(required("settings-canvas")).boxShadow,
                      settingsCanvasOverflowY:
                        style(required("settings-canvas")).overflowY,
                      settingsCanvasDisplay:
                        style(required("settings-canvas")).display,
                      settingsCanvasFlexDirection:
                        style(required("settings-canvas")).flexDirection,
                      keyboardStickyBackground: background("keyboard-sticky"),
                      keyboardStickyBackdropFilter: filter("keyboard-sticky"),
                      keyboardStickyAfterBackgroundImage:
                        afterBackgroundImage("keyboard-sticky"),
                      keyboardSearchBackground: background("keyboard-search"),
                      keyboardShortcutRowBackground:
                        background("keyboard-shortcut-row"),
                      keyboardNearMissStickyBackground:
                        background("keyboard-near-miss-sticky"),
                      keyboardNearMissStickyBackdropFilter:
                        filter("keyboard-near-miss-sticky"),
                      keyboardNearMissStickyAfterBackgroundImage:
                        afterBackgroundImage("keyboard-near-miss-sticky"),
                      protectedSurfaceBackgrounds: Array.from(
                        fixtureHost.querySelectorAll(
                          "[data-protected-route-surface]"
                        ),
                        element => style(element).backgroundColor
                      ),
                      changedFilesFadeBackgroundImage:
                        style(required("changed-files-fade")).backgroundImage,
                      composerBackground: background("composer-surface")
                    };
                  };

                  globalThis.__backdropRouteSurfaceTest = {
                    fixtureHost,
                    nativeStyles,
                    ownedStyle,
                    read
                  };
                  return {
                    snapshot: read(),
                    spaReplacements
                  };
                })()
                """);

            Assert.Equal(
                [
                    "plugins",
                    "scheduled",
                    "sites",
                    "pull-requests",
                    "settings",
                    "changed-files",
                ],
                initial.SpaReplacements.Select(replacement => replacement.Name));
            Assert.All(
                initial.SpaReplacements,
                replacement =>
                {
                    Assert.Equal(1, replacement.Generation);
                    Assert.Equal(1, replacement.OwnedStyleCount);
                    Assert.True(replacement.StyleElementPreserved);
                    Assert.True(replacement.VisualSentinelMatches);
                });

            var initialSnapshot = initial.Snapshot;
            Assert.Equal(1, initialSnapshot.Generation);
            Assert.Equal(1, initialSnapshot.OwnedStyleCount);
            Assert.True(initialSnapshot.StyleElementPreserved);
            Assert.True(initialSnapshot.GlassEnabled);
            Assert.True(initialSnapshot.AdvancedSurfacesEnabled);
            Assert.Equal(
                "rgba(0, 0, 0, 0)",
                initialSnapshot.PluginStickyBackground);
            Assert.Equal("none", initialSnapshot.PluginStickyBackdropFilter);
            Assert.Equal(
                "none",
                initialSnapshot.PluginStickyAfterBackgroundImage);
            Assert.Equal(
                "rgba(0, 0, 0, 0)",
                initialSnapshot.ScheduledStickyBackground);
            Assert.Equal("none", initialSnapshot.ScheduledStickyBackdropFilter);
            Assert.Equal(
                "none",
                initialSnapshot.ScheduledStickyAfterBackgroundImage);
            AssertGlassSurface(
                initialSnapshot.SitesRootBackground,
                initialSnapshot.SitesRootBackdropFilter);
            Assert.Equal("rgba(0, 0, 0, 0)", initialSnapshot.SitesStickyBackground);
            Assert.Equal("none", initialSnapshot.SitesStickyAfterBackgroundImage);
            AssertGlassSurface(
                initialSnapshot.PullRequestRootBackground,
                initialSnapshot.PullRequestRootBackdropFilter);
            Assert.Equal(
                "rgba(0, 0, 0, 0)",
                initialSnapshot.PullRequestStickyBackground);
            Assert.Equal(
                "none",
                initialSnapshot.PullRequestStickyAfterBackgroundImage);
            AssertGlassSurface(
                initialSnapshot.PullRequestDetailShellBackground,
                initialSnapshot.PullRequestDetailShellBackdropFilter);
            Assert.Equal(
                "rgba(0, 0, 0, 0)",
                initialSnapshot.PullRequestDetailSectionBackground);
            Assert.Equal(
                "none",
                initialSnapshot.PullRequestDetailSectionBackdropFilter);
            Assert.Equal(
                "rgba(0, 0, 0, 0)",
                initialSnapshot.PullRequestDetailRootBackground);
            Assert.Equal(
                "none",
                initialSnapshot.PullRequestDetailRootBackdropFilter);
            AssertPullRequestDivider(initialSnapshot);
            AssertGlassSurface(
                initialSnapshot.SettingsCanvasBackground,
                initialSnapshot.SettingsCanvasBackdropFilter);
            AssertSettingsCanvasProperties(initialSnapshot);
            Assert.Equal(
                "rgba(0, 0, 0, 0)",
                initialSnapshot.KeyboardStickyBackground);
            Assert.Equal("none", initialSnapshot.KeyboardStickyBackdropFilter);
            Assert.Equal(
                "none",
                initialSnapshot.KeyboardStickyAfterBackgroundImage);
            Assert.Equal(
                "rgb(41, 42, 43)",
                initialSnapshot.KeyboardSearchBackground);
            Assert.Equal(
                "rgb(41, 42, 43)",
                initialSnapshot.KeyboardShortcutRowBackground);
            AssertNativeRouteSurface(
                initialSnapshot.KeyboardNearMissStickyBackground,
                initialSnapshot.KeyboardNearMissStickyBackdropFilter);
            AssertNativePseudoGradient(
                initialSnapshot.KeyboardNearMissStickyAfterBackgroundImage);
            Assert.Equal(
                "none",
                initialSnapshot.ChangedFilesFadeBackgroundImage);
            Assert.Equal("rgb(41, 42, 43)", initialSnapshot.ComposerBackground);
            Assert.Equal(11, initialSnapshot.ProtectedSurfaceBackgrounds.Length);
            Assert.All(
                initialSnapshot.ProtectedSurfaceBackgrounds,
                background => Assert.Equal("rgb(41, 42, 43)", background));

            var declared = PresentationContractCatalog.CreateFullySupportedCapabilities();
            var degraded = declared.DowngradeWith(
                new CompatibilityCapabilities(
                    declared.Global,
                    declared.Regions,
                    CompatibilityCapability.Disabled(
                        CompatibilityCapabilityReasonCode.StructuralProbeFailed),
                    declared.Audio,
                    declared.Advanced));
            var downgradeApplied = await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(1, degraded));
            Assert.True(downgradeApplied);

            var downgraded = await page.EvaluateExpressionAsync<
                RouteFixtureDowngradeRendering>(
                $$"""
                (() => {
                  const fixture = globalThis.__backdropRouteSurfaceTest;
                  if (!fixture) throw new Error("Missing route surface test state.");
                  const style = document.querySelector(
                    "#{{InjectionScriptBuilder.StyleElementId}}"
                  );
                  const css = style?.textContent ?? "";
                  return {
                    snapshot: fixture.read(),
                    glassStartMarkerPresent:
                      css.includes("codex-wallpaper-glass:start"),
                    glassEndMarkerPresent:
                      css.includes("codex-wallpaper-glass:end"),
                    advancedStartMarkerPresent:
                      css.includes("codex-wallpaper-advanced:start"),
                    advancedEndMarkerPresent:
                      css.includes("codex-wallpaper-advanced:end")
                  };
                })()
                """);

            var downgradedSnapshot = downgraded.Snapshot;
            Assert.Equal(1, downgradedSnapshot.Generation);
            Assert.Equal(1, downgradedSnapshot.OwnedStyleCount);
            Assert.True(downgradedSnapshot.StyleElementPreserved);
            Assert.False(downgradedSnapshot.GlassEnabled);
            Assert.True(downgradedSnapshot.AdvancedSurfacesEnabled);
            Assert.False(downgraded.GlassStartMarkerPresent);
            Assert.False(downgraded.GlassEndMarkerPresent);
            Assert.True(downgraded.AdvancedStartMarkerPresent);
            Assert.True(downgraded.AdvancedEndMarkerPresent);

            AssertNativeRouteSurface(
                downgradedSnapshot.PluginStickyBackground,
                downgradedSnapshot.PluginStickyBackdropFilter);
            AssertNativePseudoGradient(
                downgradedSnapshot.PluginStickyAfterBackgroundImage);
            AssertNativeRouteSurface(
                downgradedSnapshot.ScheduledStickyBackground,
                downgradedSnapshot.ScheduledStickyBackdropFilter);
            AssertNativePseudoGradient(
                downgradedSnapshot.ScheduledStickyAfterBackgroundImage);
            AssertNativeRouteSurface(
                downgradedSnapshot.SitesRootBackground,
                downgradedSnapshot.SitesRootBackdropFilter);
            Assert.Equal("rgb(24, 24, 24)", downgradedSnapshot.SitesStickyBackground);
            AssertNativePseudoGradient(
                downgradedSnapshot.SitesStickyAfterBackgroundImage);
            AssertNativeRouteSurface(
                downgradedSnapshot.PullRequestRootBackground,
                downgradedSnapshot.PullRequestRootBackdropFilter);
            Assert.Equal(
                "rgb(24, 24, 24)",
                downgradedSnapshot.PullRequestStickyBackground);
            AssertNativePseudoGradient(
                downgradedSnapshot.PullRequestStickyAfterBackgroundImage);
            AssertNativeRouteSurface(
                downgradedSnapshot.PullRequestDetailShellBackground,
                downgradedSnapshot.PullRequestDetailShellBackdropFilter);
            AssertNativeRouteSurface(
                downgradedSnapshot.PullRequestDetailSectionBackground,
                downgradedSnapshot.PullRequestDetailSectionBackdropFilter);
            AssertNativeRouteSurface(
                downgradedSnapshot.PullRequestDetailRootBackground,
                downgradedSnapshot.PullRequestDetailRootBackdropFilter);
            AssertPullRequestDivider(downgradedSnapshot);
            AssertNativeRouteSurface(
                downgradedSnapshot.SettingsCanvasBackground,
                downgradedSnapshot.SettingsCanvasBackdropFilter);
            AssertSettingsCanvasProperties(downgradedSnapshot);
            AssertNativeRouteSurface(
                downgradedSnapshot.KeyboardStickyBackground,
                downgradedSnapshot.KeyboardStickyBackdropFilter);
            AssertNativePseudoGradient(
                downgradedSnapshot.KeyboardStickyAfterBackgroundImage);
            Assert.Equal(
                "rgb(41, 42, 43)",
                downgradedSnapshot.KeyboardSearchBackground);
            Assert.Equal(
                "rgb(41, 42, 43)",
                downgradedSnapshot.KeyboardShortcutRowBackground);
            AssertNativeRouteSurface(
                downgradedSnapshot.KeyboardNearMissStickyBackground,
                downgradedSnapshot.KeyboardNearMissStickyBackdropFilter);
            AssertNativePseudoGradient(
                downgradedSnapshot.KeyboardNearMissStickyAfterBackgroundImage);
            Assert.Equal(
                "none",
                downgradedSnapshot.ChangedFilesFadeBackgroundImage);
            Assert.Equal("rgb(41, 42, 43)", downgradedSnapshot.ComposerBackground);
            Assert.All(
                downgradedSnapshot.ProtectedSurfaceBackgrounds,
                background => Assert.Equal("rgb(41, 42, 43)", background));

            Assert.NotEqual(
                initialSnapshot.PluginStickyAfterBackgroundImage,
                downgradedSnapshot.PluginStickyAfterBackgroundImage);
            Assert.NotEqual(
                initialSnapshot.ScheduledStickyAfterBackgroundImage,
                downgradedSnapshot.ScheduledStickyAfterBackgroundImage);

            await page.EvaluateExpressionAsync<bool>(
                """
                (() => {
                  const fixture = globalThis.__backdropRouteSurfaceTest;
                  fixture?.fixtureHost?.remove();
                  fixture?.nativeStyles?.remove();
                  delete globalThis.__backdropRouteSurfaceTest;
                  return true;
                })()
                """);
        }
        finally
        {
            browser.Disconnect();
        }
    }

    private static void AssertReadableConversationSurface(
        ConversationSurfaceRendering rendering)
    {
        Assert.NotEqual("rgba(0, 0, 0, 0)", rendering.Background);
        Assert.NotEqual("0px", rendering.BorderWidth);
        Assert.Contains("blur(", rendering.BackdropFilter, StringComparison.Ordinal);
        Assert.Equal("12px", rendering.PaddingTop);
        Assert.Equal("16px", rendering.PaddingLeft);
    }

    private static void AssertForegroundBrowserPortal(BrowserPortalSnapshot snapshot)
    {
        Assert.Equal("2", snapshot.HostZIndex);
        Assert.Equal("fixed", snapshot.HostPosition);
        Assert.Equal("auto", snapshot.HostPointerEvents);
        Assert.Equal("visible", snapshot.HostVisibility);
        Assert.Equal("rgb(52, 53, 54)", snapshot.ContentBackground);
        Assert.Equal("auto", snapshot.ContentPointerEvents);
        Assert.True(snapshot.ContentIsTopmost);
        Assert.False(snapshot.RootProbeIsTopmost);
        Assert.Equal(1, snapshot.Generation);
        Assert.Equal(1, snapshot.OwnedStyleCount);
        Assert.True(snapshot.StyleElementPreserved);
    }

    private static void AssertGlassSurface(string background, string backdropFilter)
    {
        Assert.Equal("rgba(16, 18, 24, 0.36)", background);
        Assert.Contains("blur(", backdropFilter, StringComparison.Ordinal);
        Assert.Contains("saturate(", backdropFilter, StringComparison.Ordinal);
    }

    private static void AssertNativeRouteSurface(
        string background,
        string backdropFilter)
    {
        Assert.Equal("rgb(24, 24, 24)", background);
        Assert.Equal("none", backdropFilter);
    }

    private static void AssertNativePseudoGradient(string backgroundImage)
    {
        Assert.Contains("linear-gradient(", backgroundImage, StringComparison.Ordinal);
        Assert.Contains("rgb(24, 24, 24)", backgroundImage, StringComparison.Ordinal);
    }

    private static void AssertGlassPseudoGradient(string backgroundImage)
    {
        Assert.Contains("linear-gradient(", backgroundImage, StringComparison.Ordinal);
        Assert.Contains(
            "rgba(16, 18, 24, 0.36)",
            backgroundImage,
            StringComparison.Ordinal);
        Assert.Contains(
            "rgba(0, 0, 0, 0)",
            backgroundImage,
            StringComparison.Ordinal);
    }

    private static void AssertPullRequestDivider(RouteSurfaceSnapshot snapshot)
    {
        Assert.Equal("1px", snapshot.PullRequestDetailBorderLeftWidth);
        Assert.Equal("solid", snapshot.PullRequestDetailBorderLeftStyle);
        Assert.DoesNotContain(
            "rgba(0, 0, 0, 0)",
            snapshot.PullRequestDetailBorderLeftColor,
            StringComparison.Ordinal);
        Assert.NotEqual("transparent", snapshot.PullRequestDetailBorderLeftColor);
    }

    private static void AssertSettingsCanvasProperties(RouteSurfaceSnapshot snapshot)
    {
        Assert.Equal("17px", snapshot.SettingsCanvasBorderRadius);
        Assert.Contains(
            "rgb(1, 2, 3)",
            snapshot.SettingsCanvasBoxShadow,
            StringComparison.Ordinal);
        Assert.Contains(
            "0px 0px 0px 3px",
            snapshot.SettingsCanvasBoxShadow,
            StringComparison.Ordinal);
        Assert.Equal("auto", snapshot.SettingsCanvasOverflowY);
        Assert.Equal("flex", snapshot.SettingsCanvasDisplay);
        Assert.Equal("column", snapshot.SettingsCanvasFlexDirection);
    }

    private static async Task<HomeSuggestionRendering> ReadHomeSuggestionRenderingAsync(
        IPage page)
    {
        const string targetSelector = "#home-card";
        const string disabledSelector = "#home-disabled-card";
        const string unrelatedSelector = "#home-unrelated-button";
        const string listSelector = "#home-list-button";

        var darkBase = await ReadNormalizedBackgroundAsync(page, targetSelector);
        var unrelated = await ReadNormalizedBackgroundAsync(page, unrelatedSelector);
        var list = await ReadNormalizedBackgroundAsync(page, listSelector);
        var targetBackdropFilter = await ReadBackdropFilterAsync(page, targetSelector);
        var unrelatedBackdropFilter = await ReadBackdropFilterAsync(page, unrelatedSelector);
        var listBackdropFilter = await ReadBackdropFilterAsync(page, listSelector);

        await page.HoverAsync(targetSelector);
        var darkHover = await ReadNormalizedBackgroundAsync(page, targetSelector);

        await page.HoverAsync(disabledSelector);
        var disabledHover = await ReadNormalizedBackgroundAsync(page, disabledSelector);
        var disabledBackdropFilter = await ReadBackdropFilterAsync(page, disabledSelector);

        await page.HoverAsync(unrelatedSelector);
        await page.FocusAsync("#home-card-focus-sentinel");
        await page.Keyboard.PressAsync("Tab");
        var focusVisible = await page.EvaluateExpressionAsync<bool>(
            """
            document.activeElement?.id === "home-card" &&
              document.activeElement.matches(":focus-visible")
            """);
        var darkFocus = await ReadNormalizedBackgroundAsync(page, targetSelector);

        await page.HoverAsync(unrelatedSelector);
        await page.EvaluateExpressionAsync<bool>(
            """
            (() => {
              document.activeElement?.blur();
              document.querySelector('[role="main"]').style.setProperty(
                "--color-token-main-surface-primary",
                "rgb(255 255 255)");
              return true;
            })()
            """);
        var lightBase = await ReadNormalizedBackgroundAsync(page, targetSelector);

        await page.HoverAsync(targetSelector);
        var lightHover = await ReadNormalizedBackgroundAsync(page, targetSelector);

        return new HomeSuggestionRendering(
            darkBase,
            darkHover,
            darkFocus,
            lightBase,
            lightHover,
            disabledHover,
            unrelated,
            list,
            focusVisible,
            targetBackdropFilter,
            disabledBackdropFilter,
            unrelatedBackdropFilter,
            listBackdropFilter);
    }

    private static Task<int[]> ReadNormalizedBackgroundAsync(IPage page, string selector)
    {
        var serializedSelector = JsonSerializer.Serialize(selector);
        return page.EvaluateExpressionAsync<int[]>(
            $$"""
            (() => {
              const element = document.querySelector({{serializedSelector}});
              if (!element) {
                throw new Error(`Missing fixture element: ${{serializedSelector}}`);
              }
              const canvas = new OffscreenCanvas(1, 1);
              const context = canvas.getContext("2d", { willReadFrequently: true });
              if (!context) {
                throw new Error("OffscreenCanvas 2D context is unavailable.");
              }
              context.clearRect(0, 0, 1, 1);
              context.fillStyle = "rgba(0, 0, 0, 0)";
              context.fillStyle = getComputedStyle(element).backgroundColor;
              context.fillRect(0, 0, 1, 1);
              return Array.from(context.getImageData(0, 0, 1, 1).data);
            })()
            """);
    }

    private static Task<string> ReadBackdropFilterAsync(IPage page, string selector)
    {
        var serializedSelector = JsonSerializer.Serialize(selector);
        return page.EvaluateExpressionAsync<string>(
            $$"""
            (() => {
              const element = document.querySelector({{serializedSelector}});
              if (!element) {
                throw new Error(`Missing fixture element: ${{serializedSelector}}`);
              }
              return getComputedStyle(element).backdropFilter;
            })()
            """);
    }

    private static void AssertRgba(
        int[] expected,
        int[] actual,
        int tolerance = 1)
    {
        Assert.Equal(4, expected.Length);
        Assert.Equal(expected.Length, actual.Length);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.InRange(
                actual[index],
                expected[index] - tolerance,
                expected[index] + tolerance);
        }
    }

    private sealed record RenderedWallpaperState(
        int NaturalWidth,
        long Generation,
        string MediaSource,
        string? AppBackground,
        string? MainBackground,
        string? AsideBackground,
        string? NestedNavigationBackground,
        string? AssistantBubbleBackground,
        string? UserBubbleBackground,
        string? ActivityBackground)
    {
        public HomeSuggestionRendering? HomeSuggestions { get; init; }
    }

    private sealed record HomeSuggestionRendering(
        int[] DarkBase,
        int[] DarkHover,
        int[] DarkFocus,
        int[] LightBase,
        int[] LightHover,
        int[] DisabledHover,
        int[] Unrelated,
        int[] List,
        bool FocusVisible,
        string TargetBackdropFilter,
        string DisabledBackdropFilter,
        string UnrelatedBackdropFilter,
        string ListBackdropFilter);

    private sealed record RasterContrastSample(
        string Marker,
        string Surface,
        int[] Foreground,
        int[] Background);

    private sealed record ConversationSurfaceRendering(
        string Background,
        string BorderWidth,
        string BackdropFilter,
        string PaddingTop,
        string PaddingLeft);

    private sealed record ConversationRendering(
        ConversationSurfaceRendering AnnotatedAssistant,
        ConversationSurfaceRendering ChatGptAssistant,
        ConversationSurfaceRendering RebuiltAnnotatedAssistant,
        string UserBackground,
        string ActivityBackground,
        string UserBorderWidth,
        string NearMissBackground,
        string NearMissBorderWidth,
        string NearMissBackdropFilter,
        SpaReplacementRendering[] SpaReplacements);

    private sealed record MarkdownTableGlassRendering(
        bool OwnedStylePresent,
        bool RegularAssistantOwnsGlass,
        string RegularAssistantBackground,
        string RegularAssistantBackdropFilter,
        string RegularAssistantWebkitBackdropFilter,
        string RegularAssistantBoxShadow,
        string ParentBackground,
        string ParentBackdropFilter,
        string ParentWebkitBackdropFilter,
        string ParentBoxShadow,
        string PseudoContent,
        string PseudoBackground,
        string PseudoBackdropFilter,
        string PseudoWebkitBackdropFilter,
        string PseudoBoxShadow,
        string PseudoPosition,
        string PseudoPointerEvents,
        string PseudoZIndex,
        double PseudoLeft,
        double PseudoRight,
        double PseudoTransformX,
        double PseudoWidth,
        bool ParentOwnsGlass,
        bool PseudoOwnsGlass,
        double GlassLeft,
        double GlassRight,
        double EffectiveGlassLeft,
        double EffectiveGlassRight,
        string EffectiveGlassSource,
        double ScrollerLeft,
        double ScrollerRight,
        double TableLeft,
        double TableRight,
        double RightProbeX,
        string RightProbeHit,
        bool ScrollerMatchesEffectiveGlass,
        int ScrollerCount,
        double ScrollerClientWidth,
        double ScrollerScrollWidth,
        double TerminalScrollLeft,
        bool ScrollerHasHorizontalOverflow,
        bool HorizontalScrollReachable,
        bool DocumentHasHorizontalOverflow,
        bool RightProbeHitsTable);

    private sealed record BrowserPortalRendering(
        string WallpaperRootZIndex,
        string AppRootZIndex,
        BrowserPortalSnapshot Modern,
        BrowserPortalSnapshot Legacy,
        BrowserPortalSnapshot Hidden);

    private sealed record BrowserPortalSnapshot(
        long Generation,
        int OwnedStyleCount,
        bool StyleElementPreserved,
        string HostZIndex,
        string HostPosition,
        string HostPointerEvents,
        string HostVisibility,
        string ContentBackground,
        string ContentPointerEvents,
        bool ContentIsTopmost,
        bool RootProbeIsTopmost);

    private sealed record ShellSurfaceTransitionRendering(
        EmptyLauncherRendering EmptyLauncher,
        PopulatedRightPanelRendering PopulatedPanel,
        HeaderSurfaceRendering Headers,
        MainContentTopFadeRendering MainContent,
        bool StyleElementPreserved);

    private sealed record EmptyLauncherRendering(
        long Generation,
        int OwnedStyleCount,
        int EmptyStateMatchCount,
        string ShellBackground,
        string ShellBackdropFilter,
        string PrimarySiblingBackground,
        string PrimarySiblingBackdropFilter,
        string TabsBackground,
        string ToolbarBackground,
        string ZeroSizeStickyBackground,
        string ScrollBackground,
        string CenterStickyBackground,
        string[] ChromeBackdropFilters,
        string[] ActionCardBackgrounds);

    private sealed record PopulatedRightPanelRendering(
        long Generation,
        int OwnedStyleCount,
        int EmptyStateMatchCount,
        int RightControllerCount,
        string ShellBackground,
        string ShellBackdropFilter,
        string TabsBackground,
        string ToolbarBackground,
        string FileLayoutBackground,
        string EditorBackground,
        string CloseButtonPointerEvents);

    private sealed record HeaderSurfaceRendering(
        string GenericBackground,
        string GenericBackdropFilter,
        string ApplicationMenuBackground,
        string ApplicationMenuBackdropFilter,
        string EdgeBackground,
        string EdgeBackdropFilter,
        string ContextBackground,
        string ContextBackdropFilter,
        string ContextBorderColor,
        string RightSlotBackground,
        string CloseButtonBackground,
        string CloseButtonPointerEvents);

    private sealed record MainContentTopFadeRendering(
        string ColdStartVisibleBackgroundImage,
        string VisibleBackgroundImage,
        string FullBleedBackgroundImage,
        string HiddenBackgroundImage,
        string RebuiltBackgroundImage,
        string UnrelatedGradientBackgroundImage,
        string FrameBorderTopWidthDeclaration,
        string FrameComputedBorderTopWidth);

    private sealed record RouteFixtureRendering(
        RouteSurfaceSnapshot Snapshot,
        SpaReplacementRendering[] SpaReplacements);

    private sealed record RouteFixtureDowngradeRendering(
        RouteSurfaceSnapshot Snapshot,
        bool GlassStartMarkerPresent,
        bool GlassEndMarkerPresent,
        bool AdvancedStartMarkerPresent,
        bool AdvancedEndMarkerPresent);

    private sealed record SpaReplacementRendering(
        string Name,
        long Generation,
        int OwnedStyleCount,
        bool StyleElementPreserved,
        bool VisualSentinelMatches);

    private sealed record RouteSurfaceSnapshot(
        long Generation,
        int OwnedStyleCount,
        bool StyleElementPreserved,
        bool GlassEnabled,
        bool AdvancedSurfacesEnabled,
        string PluginStickyBackground,
        string PluginStickyBackdropFilter,
        string PluginStickyAfterBackgroundImage,
        string ScheduledStickyBackground,
        string ScheduledStickyBackdropFilter,
        string ScheduledStickyAfterBackgroundImage,
        string SitesRootBackground,
        string SitesRootBackdropFilter,
        string SitesStickyBackground,
        string SitesStickyAfterBackgroundImage,
        string PullRequestRootBackground,
        string PullRequestRootBackdropFilter,
        string PullRequestStickyBackground,
        string PullRequestStickyAfterBackgroundImage,
        string PullRequestDetailShellBackground,
        string PullRequestDetailShellBackdropFilter,
        string PullRequestDetailSectionBackground,
        string PullRequestDetailSectionBackdropFilter,
        string PullRequestDetailRootBackground,
        string PullRequestDetailRootBackdropFilter,
        string PullRequestDetailBorderLeftWidth,
        string PullRequestDetailBorderLeftStyle,
        string PullRequestDetailBorderLeftColor,
        string SettingsCanvasBackground,
        string SettingsCanvasBackdropFilter,
        string SettingsCanvasBorderRadius,
        string SettingsCanvasBoxShadow,
        string SettingsCanvasOverflowY,
        string SettingsCanvasDisplay,
        string SettingsCanvasFlexDirection,
        string KeyboardStickyBackground,
        string KeyboardStickyBackdropFilter,
        string KeyboardStickyAfterBackgroundImage,
        string KeyboardSearchBackground,
        string KeyboardShortcutRowBackground,
        string KeyboardNearMissStickyBackground,
        string KeyboardNearMissStickyBackdropFilter,
        string KeyboardNearMissStickyAfterBackgroundImage,
        string[] ProtectedSurfaceBackgrounds,
        string ChangedFilesFadeBackgroundImage,
        string ComposerBackground);

    private static int ReserveLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task DeleteDirectoryWithRetryAsync(string directory)
    {
        const int maximumAttempts = 100;
        for (var attempt = 1; attempt <= maximumAttempts; attempt++)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch (IOException) when (attempt < maximumAttempts)
            {
                await Task.Delay(
                    TimeSpan.FromMilliseconds(100),
                    CancellationToken.None);
            }
            catch (UnauthorizedAccessException) when (attempt < maximumAttempts)
            {
                await Task.Delay(
                    TimeSpan.FromMilliseconds(100),
                    CancellationToken.None);
            }
        }
    }

    private static Task WriteTestPngAsync(string mediaPath) => File.WriteAllBytesAsync(
        mediaPath,
        Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));

    private static ProcessStartInfo CreateEdgeStartInfo(
        string edgePath,
        int port,
        string userDataDirectory,
        string pagePath)
    {
        var startInfo = new ProcessStartInfo(edgePath)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        startInfo.ArgumentList.Add("--headless=new");
        startInfo.ArgumentList.Add("--disable-gpu");
        startInfo.ArgumentList.Add("--disable-extensions");
        startInfo.ArgumentList.Add("--no-first-run");
        startInfo.ArgumentList.Add("--no-default-browser-check");
        startInfo.ArgumentList.Add("--edge-skip-compat-layer-relaunch");
        startInfo.ArgumentList.Add("--remote-debugging-address=127.0.0.1");
        startInfo.ArgumentList.Add($"--remote-debugging-port={port}");
        startInfo.ArgumentList.Add($"--user-data-dir={userDataDirectory}");
        startInfo.ArgumentList.Add(new Uri(pagePath).AbsoluteUri);
        return startInfo;
    }

    private static async Task<VerifiedCdpEndpoint> WaitForEndpointAsync(
        int port,
        string pagePath,
        TimeSpan timeout,
        Version? packageVersion = null)
    {
        using var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
        })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
            Timeout = TimeSpan.FromSeconds(1),
        };
        using var timeoutCancellation = new CancellationTokenSource(timeout);

        while (true)
        {
            timeoutCancellation.Token.ThrowIfCancellationRequested();
            try
            {
                var browser = await client.GetFromJsonAsync<CdpBrowserVersion>(
                    "json/version",
                    timeoutCancellation.Token);
                var targets = await client.GetFromJsonAsync<CdpTargetDescriptor[]>(
                    "json/list",
                    timeoutCancellation.Token);
                var expectedUrl = new Uri(pagePath);
                var target = targets?.SingleOrDefault(item =>
                    string.Equals(item.Title, "Codex", StringComparison.Ordinal) &&
                    Uri.TryCreate(item.Url, UriKind.Absolute, out var targetUri) &&
                    Uri.Compare(
                        targetUri,
                        expectedUrl,
                        UriComponents.SchemeAndServer | UriComponents.Path,
                        UriFormat.SafeUnescaped,
                        StringComparison.OrdinalIgnoreCase) == 0);
                if (browser is not null &&
                    target is not null &&
                    Uri.TryCreate(
                        browser.WebSocketDebuggerUrl,
                        UriKind.Absolute,
                        out var browserWebSocketUri))
                {
                    var candidate = new CdpEndpointCandidate(
                        ProcessId: 1,
                        ExecutableName: "msedge.exe",
                        PackageFamilyName: "test",
                        PackageFullName: "test",
                        StartTimeUtc: DateTimeOffset.UtcNow,
                        SessionId: 1,
                        BaseUri: client.BaseAddress);
                    return new VerifiedCdpEndpoint(
                        candidate,
                        browser,
                        browserWebSocketUri,
                        [new ClassifiedCdpTarget(target, CdpTargetClassification.CodexPage)],
                        BackdropForCodex.Core.Tests.Codex.CodexSecurityValidatorTests
                            .GetIdentity(
                                packageVersion ?? new Version(26, 721, 3996, 0)));
                }
            }
            catch (HttpRequestException)
            {
            }
            catch (TaskCanceledException) when (!timeoutCancellation.IsCancellationRequested)
            {
            }

            await Task.Delay(50, timeoutCancellation.Token);
        }
    }
}
