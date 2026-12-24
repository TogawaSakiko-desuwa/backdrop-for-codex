using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Tests.Infrastructure;
using PuppeteerSharp;
using Xunit;

namespace BackdropForCodex.Core.Tests.Codex;

public sealed class CurrentMachineCompatibilityTests
{
    private const string OptInVariable = "BACKDROP_FOR_CODEX_RUN_MACHINE_TESTS";

    [IntegrationFact(OptInVariable)]
    [Trait("Category", "Integration")]
    public void InstalledStorePackage_PassesSecurityIdentityValidation_WhenOptedIn()
    {
        var package = new InstalledCodexPackageLocator().Locate();
        var result = CodexSecurityValidator.Validate(
            package.Descriptor,
            CodexRuntimeDescriptor.Current);

        Assert.True(result.IsVerified, result.Reason);
        Assert.Equal(result.Identity!.PackageFullName, package.PackageFullName);
        Assert.Equal(
            CodexSecurityValidator.OfficialPackageFamilyName,
            package.Descriptor.FamilyName);
        Assert.Equal("ChatGPT.exe", Path.GetFileName(package.ExecutablePath));
        Assert.True(File.Exists(package.ExecutablePath));
    }

    [IntegrationFact(OptInVariable)]
    [Trait("Category", "Integration")]
    public async Task RunningCodexProcesses_AreBoundToOfficialPackage_WhenOptedIn()
    {
        var package = new InstalledCodexPackageLocator().Locate();
        var security = CodexSecurityValidator.Validate(
            package.Descriptor,
            CodexRuntimeDescriptor.Current);
        Assert.True(security.IsVerified, security.Reason);
        var identity = security.Identity!;
        var processes = await new WindowsCodexProcessSnapshotSource().GetProcessesAsync();

        Assert.Contains(
            processes,
            process =>
                string.Equals(process.ExecutableName, "ChatGPT.exe", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    process.PackageFamilyName,
                    identity.PackageFamilyName,
                    StringComparison.Ordinal) &&
                string.Equals(
                    process.PackageFullName,
                    identity.PackageFullName,
                    StringComparison.Ordinal) &&
                process.StartTimeUtc != default &&
                process.SessionId == WindowsCodexProcessSnapshotSource.CurrentSessionId);
    }

    [IntegrationFact(OptInVariable)]
    [Trait("Category", "Integration")]
    public Task RunningCodexPage_MatchesReviewedPresentationContract_WhenOptedIn() =>
        WithVerifiedWorkPageAsync(async page =>
        {
            var evidenceJson = await page.EvaluateExpressionAsync<string>(
                PresentationEvidenceScriptBuilder.Build());
            var evidence = PresentationEvidenceScriptBuilder.Parse(evidenceJson);
            var decision = PresentationContractCatalog.Match(
                evidence,
                finalizeBaselineFallback: true);
            var nonSensitiveEvidence =
                $"Non-sensitive presentation evidence: {evidenceJson}";

            Assert.True(evidence.GlobalStructure, nonSensitiveEvidence);
            Assert.True(evidence.ShellStructure, nonSensitiveEvidence);
            Assert.Equal(ContractMatchState.Matched, decision.Snapshot.MatchState);
            Assert.Equal(
                PresentationContractCatalog.CodexShellId,
                decision.Snapshot.ActiveContractId);
            Assert.True(decision.Capabilities.Glass.IsAvailable);
            Assert.True(decision.Capabilities.Advanced.IsAvailable);
        });

    // This check needs an already-running wallpaper and a visible conversation.
    // Never apply media, navigate, take a screenshot, or read content on a live page.
    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_LIVE_WALLPAPER")]
    [Trait("Category", "Integration")]
    public Task LiveWallpaper_ConversationIsClearAcrossTheWorkspaceAndComposer_WhenOptedIn() =>
        WithVerifiedWorkPageAsync(async page =>
        {
            // Check actual computed paint independently of the injection selectors.
            // A decoded video and an eligible shell can both sit under an opaque layer.
            var result = await page.EvaluateExpressionAsync<Dictionary<string, bool>>($$"""
                (() => {
                  const evidence = JSON.parse({{PresentationEvidenceScriptBuilder.Build(observeRegions: true)}});
                  const state = globalThis.__codexWallpaperOwnedState_v1;
                  const root = document.getElementById("codex-wallpaper-owned-root");
                  const owned = root && state?.root === root && state.media?.parentNode === root &&
                    root.dataset.codexWallpaperOwner === "codex-wallpaper" && state.mediaReady &&
                    root.dataset.codexWallpaperGeneration === String(state.generation) &&
                    state.style?.sheet && !state.style.sheet.disabled && !state.cleaned;
                  const clear = (node, pseudo) => {
                    const style = getComputedStyle(node, pseudo);
                    if (pseudo && (style.content === "none" || style.content === "normal")) return true;
                    return style.backgroundColor === "rgba(0, 0, 0, 0)" && style.backgroundImage === "none";
                  };
                  const visible = selector => [...document.querySelectorAll("body > #root " + selector)]
                    .filter(node => node.checkVisibility({visibilityProperty: true}) &&
                      !node.closest('[data-app-shell-active-page="false"], [role="dialog"], [inert]'));
                  const footers = visible('main [data-thread-scroll-footer="true"]');
                  const dock = footers.length === 1 && footers[0].parentElement;
                  const main = dock && dock.closest("main");
                  const backings = visible('[data-app-shell-surface-backing="true"][aria-hidden="true"]');
                  const clearPath = node => {
                    for (; node && node !== document.body; node = node.parentElement) {
                      if (getComputedStyle(node).display !== "contents" && !clear(node)) return false;
                    }
                    return true;
                  };
                  return {
                    visibleDocument: !document.hidden,
                    ownedMedia: Boolean(owned && state.media.checkVisibility() && root.checkVisibility()),
                    conversation: evidence.shellStructure && evidence.conversationSurface,
                    canvas: Boolean(main && clearPath(dock.parentElement)),
                    backing: backings.length === 1 && ["", "::before", "::after"].every(p => clear(backings[0], p)),
                    composer: Boolean(dock && clear(dock, "::before") && clear(dock, "::after"))
                  };
                })()
                """);
            Assert.Equal(6, result.Count);
            Assert.All(result, check => Assert.True(check.Value, check.Key));
        });

    private static async Task WithVerifiedWorkPageAsync(Func<IPage, Task> inspect)
    {
        var package = new InstalledCodexPackageLocator().Locate();
        var security = CodexSecurityValidator.Validate(
            package.Descriptor,
            CodexRuntimeDescriptor.Current);
        Assert.True(security.IsVerified, security.Reason);

        var processes = new WindowsCodexProcessSnapshotSource();
        var candidates = new LoopbackTcpCdpEndpointCandidateSource(
            processes,
            new WindowsTcpListenerSnapshotSource());
        using var transport = new HttpCdpJsonTransport(
            requestTimeout: TimeSpan.FromMilliseconds(750));
        var discovery = new CdpEndpointDiscovery(candidates, transport);
        var result = await discovery.DiscoverAsync(security.Identity!);
        var endpoint = Assert.Single(result.Endpoints);
        Assert.Single(endpoint.InjectableTargets);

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
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var selector = new VerifiedCodexPageSelector();
            var scan = await selector.ScanAsync(browser, endpoint, timeout.Token);
            Assert.Same(endpoint, scan.Endpoint);
            var page = Assert.Single(scan.EligiblePages);
            Assert.True(await selector.IsEligibleVerifiedPageAsync(page, endpoint, timeout.Token));
            await inspect(page);
        }
        finally
        {
            browser.Disconnect();
        }
    }
}
