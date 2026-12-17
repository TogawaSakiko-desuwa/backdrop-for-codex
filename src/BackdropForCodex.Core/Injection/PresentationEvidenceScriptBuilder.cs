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
    // The probe and base wallpaper must recognize the same viewport. These markers
    // can change independently across layouts, but together still count as one signal.
    internal const string MainViewportSelector =
        ":is([data-app-shell-main-content-layout], [data-app-shell-main-pane=true], " +
        "[data-app-shell-right-panel-full-width])";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    // Sample only the visible, reviewed work surface. Neither route nor message data
    // leaves the page. Inactive panes and embedded views cannot supply a region signal.
    private const string RegionProbe = """
        const surface = shellStructure ? shellCandidates[0].candidate : null;
        const containsVisible = selector => surface &&
          Array.from(surface.querySelectorAll(selector)).some(signal =>
            signal.closest(probe.mainSelector) === surface &&
            !signal.closest('aside, [data-app-shell-focus-area="right-panel"], [data-app-shell-active-page="false"], [role="tabpanel"]') &&
            isDisplayed(signal) && getComputedStyle(signal).visibility === "visible");
        const workPage = Boolean(surface &&
          surface.matches('main[data-app-shell-main-surface="default"]') &&
          !containsVisible('[data-settings-panel]'));
        const homeSurface = workPage &&
          containsVisible('[data-home-ambient-suggestions], section[class~="group/home-suggestions"]');
        const conversationSurface = workPage &&
          containsVisible('.thread-scroll-container > [data-thread-scroll-footer="true"], ' +
            '.thread-scroll-container > .pointer-events-none.absolute.inset-x-0.bottom-0 > [data-thread-scroll-footer="true"]');
        """;

    internal static string Build(bool observeRegions = false)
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
            (() => {
              "use strict";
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
              const ownsSignal = (candidate, selector) =>
                Array.from(candidate.querySelectorAll(selector)).some(
                  signal => signal.closest(probe.mainSelector) === candidate);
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
              const shellEvidence = globalStructure
                ? mains
                  .filter(candidate =>
                    !candidate.parentElement?.closest(probe.mainSelector) &&
                    isDisplayed(candidate))
                  .map(candidate => {
                    const typedMain = candidate.matches(probe.shellMainSelector);
                    const shellHeader = ownsSignal(
                      candidate,
                      probe.shellHeaderSelector);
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
    }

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
