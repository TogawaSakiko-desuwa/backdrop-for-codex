using BackdropForCodex.Core.Codex;
using System.Text.Json;

namespace BackdropForCodex.Core.Injection;

/// <summary>
/// Builds the single version-independent, read-only probe used by presentation contracts.
/// The returned payload contains only booleans and never page, package, or machine identity.
/// </summary>
internal static class PresentationEvidenceScriptBuilder
{
    private const string AppRootSelector = "body > #root";
    private const string MainSelector = "main";
    private const string ShellMainSelector =
        "main[data-app-shell-main-surface]";
    private const string ShellHeaderSelector =
        "header[data-app-shell-application-menu-bar][data-app-shell-header-edge-scroll]";
    private const string Backing =
        "[data-app-shell-surface-backing=true][aria-hidden=true]:not([role],[tabindex],[contenteditable])";
    private const string WrappedBacking =
        ":is(div,section):not([role],[hidden],[inert],[aria-hidden=true],[tabindex],[contenteditable]) > " +
        Backing + ":only-child";
    internal const string SharedPageBackingSelector = "> " + Backing + ", > " + WrappedBacking;

    // The probe and base wallpaper must recognize the same viewport. These markers
    // can change independently across layouts, but together still count as one signal.
    internal const string MainViewportSelector =
        ":is([data-app-shell-main-content-layout], [data-app-shell-main-pane=true], " +
        "[data-app-shell-right-panel-full-width], [data-app-shell-workspace-layout])";

    // Keep the region probe, structural CSS and measured canvas on the
    // same side of retained routes, tool panes and embedded documents.
    internal const string ExcludedAreasSelector =
        "aside, dialog, [role=dialog], [role=tabpanel], [data-mcp-extension-surface], " +
        "[data-app-shell-focus-area=right-panel], [data-app-shell-active-page=false], " +
        "[hidden], [inert], [aria-hidden=true]";

    // The three signals describe a single composer, not three independent
    // matches anywhere on the page. A wrapper or any one name may change.
    internal const string ThreadComposerSelector =
        "[data-thread-scroll-footer=true] [data-codex-composer-root], " +
        "[data-thread-scroll-footer=true] [data-thread-composer-backdrop], " +
        "[data-thread-composer-backdrop] [data-codex-composer-root]";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    // Sample only the visible, reviewed work surface. Neither route nor message data
    // leaves the page. Inactive panes and embedded views cannot supply a region signal.
    private static readonly string RegionProbe = $$"""
        const surface = shellStructure ? shellCandidates[0].candidate : null;
        // A union of long selectors makes Blink check each alternative against
        // every node in a retained transcript. Locate the rare anchors first.
        const containsVisible = (anchor, test) => {
          for (const signal of surface.querySelectorAll(anchor)) {
            if ((!test || signal.matches(test)) &&
                signal.closest(probe.mainSelector) === surface &&
                !signal.closest('{{ExcludedAreasSelector}}') &&
                isDisplayed(signal) && getComputedStyle(signal).visibility === "visible") return true;
          }
          return false;
        };
        const workPage = Boolean(surface &&
          (surface.matches('main[data-app-shell-main-surface="default"]') ||
            (!surface.hasAttribute("data-app-shell-main-surface") &&
             containsVisible('[data-app-shell-focus-area="main"] [data-app-shell-active-page="true"]'))) &&
          !containsVisible('[data-settings-panel]'));
        const homeSurface = workPage && (
          containsVisible('[data-home-ambient-suggestions]') ||
          containsVisible('section.group\\/home-suggestions') ||
          containsVisible('[data-home-feed-composer]', '[data-home-feed-viewport] *') ||
          containsVisible('[data-home-suggestion-group]', '[data-home-below-composer] *'));
        const composer = '{{ThreadComposerSelector}}';
        const conversationSurface = workPage && (
          containsVisible('[data-codex-composer-root]', composer) ||
          containsVisible('[data-thread-composer-backdrop]', composer) ||
          containsVisible('[data-thread-scroll-footer="true"]',
            '.thread-scroll-container > *, .thread-scroll-container > .pointer-events-none.absolute.inset-x-0.bottom-0 > *'));
        """;

    // The read-only host probe and the renderer-side paint check must agree
    // on which (if any) main owns the workspace. DOM references stay local.
    internal static string ShellSelection { get; } = BuildShellSelection();

    private static string BuildShellSelection()
    {
        var payload = JsonSerializer.Serialize(
            new ProbeDefinition(
                AppRootSelector,
                MainSelector,
                ShellMainSelector,
                ShellHeaderSelector,
                MainViewportSelector),
            SerializerOptions);

        return $$"""
              const probe = Object.freeze({{payload}});
              const root = document.documentElement;
              const body = document.body;
              const appRoot = document.querySelector(probe.appRootSelector);
              const mains = appRoot
                ? Array.from(appRoot.querySelectorAll(probe.mainSelector))
                : [];
              const main = mains[0] || null;
              const globalStructure = Boolean(
                root && body && appRoot && main && appRoot.contains(main));
              const ownsSignal = (candidate, selector) => {
                const first = candidate.querySelector(selector);
                if (!first) return false;
                if (first.closest(probe.mainSelector) === candidate) return true;
                // A nested main may precede the outer viewport.
                return Array.from(candidate.querySelectorAll(selector)).some(
                  signal => signal.closest(probe.mainSelector) === candidate);
              };
              // Codex retains inactive routes under display:none workspace wrappers.
              // They are not simultaneous shell candidates. Inert/aria-hidden, zero
              // size and display:contents alone do not exclude a displayed shell.
              const isDisplayed = candidate => {
                for (let node = candidate; node; node = node.parentElement) {
                  if (getComputedStyle(node).display === "none") return false;
                  if (node === appRoot) return true;
                }
                return false;
              };
              // A shared page can put its titlebar beside the main branch.
              // Count it once, only in the same local page as its backing.
              const hasSharedHeader = candidate => {
                const page = candidate.closest('[data-app-shell-page-surface="true"]');
                if (!page?.closest('[data-app-shell-workspace="true"]') ||
                    !page.querySelector(':scope > {{Backing}}, :scope > {{WrappedBacking}}')) {
                  return false;
                }
                const header = page.querySelector(
                  ':scope > header[data-app-shell-titlebar="true"][data-app-shell-application-menu-bar]');
                return Boolean(header && isDisplayed(header));
              };
              const shellEvidence = globalStructure
                ? mains
                  .filter(candidate =>
                    !candidate.parentElement?.closest(probe.mainSelector) &&
                    isDisplayed(candidate))
                  .map(candidate => {
                    const typedMain = candidate.matches(probe.shellMainSelector);
                    const shellHeader = ownsSignal(
                      candidate,
                      probe.shellHeaderSelector) || hasSharedHeader(candidate);
                    const mainViewport = ownsSignal(
                      candidate,
                      probe.mainViewportSelector);
                    const signalCount =
                      Number(typedMain) +
                      Number(shellHeader) +
                      Number(mainViewport);
                    return Object.freeze({
                      candidate,
                      typedMain,
                      shellHeader,
                      mainViewport,
                      signalCount
                    });
                  })
                : [];
              const shellCandidates = shellEvidence.filter(
                evidence => evidence.signalCount >= 2);
              const shellStructure =
                globalStructure && shellCandidates.length === 1;
              """;
    }

    internal static string Build(bool observeRegions = false) =>
        $$"""
            (() => {
              "use strict";
              {{ShellSelection}}
              const typedShellMainPresent = shellEvidence.some(
                evidence => evidence.typedMain);
              const shellHeaderPresent = shellEvidence.some(
                evidence => evidence.shellHeader);
              const mainViewportPresent = shellEvidence.some(
                evidence => evidence.mainViewport);
              const shellCandidateAmbiguous = shellCandidates.length > 1;
              {{(observeRegions ? RegionProbe : string.Empty)}}
              const cssApi = globalThis.CSS;
              const backdropFilterSupported = Boolean(
                cssApi && typeof cssApi.supports === "function" &&
                (cssApi.supports("backdrop-filter", "blur(1px)") ||
                 cssApi.supports("-webkit-backdrop-filter", "blur(1px)")));
              const selectorHasSupported = Boolean(
                cssApi && typeof cssApi.supports === "function" &&
                cssApi.supports("selector(:has(*))"));
              return JSON.stringify({
                {{(observeRegions ? "regionProbeEnabled: true, homeSurface, conversationSurface," : string.Empty)}}
                darkTheme: globalStructure && root.matches('.dark, .electron-dark, [data-theme="dark"]'),
                lightTheme: globalStructure && root.matches('.light, .electron-light, [data-theme="light"]'),
                globalStructure,
                shellStructure,
                awaitingMain: Boolean(appRoot && !main),
                typedShellMainPresent,
                shellHeaderPresent,
                mainViewportPresent,
                shellCandidateAmbiguous,
                backdropFilterSupported,
                selectorHasSupported
              });
            })()
            """;

    internal static PresentationEvidence Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<PresentationEvidence>(json, SerializerOptions)
            ?? throw new JsonException("The presentation probe returned no evidence.");
    }

    private sealed record ProbeDefinition(
        string AppRootSelector,
        string MainSelector,
        string ShellMainSelector,
        string ShellHeaderSelector,
        string MainViewportSelector);
}
