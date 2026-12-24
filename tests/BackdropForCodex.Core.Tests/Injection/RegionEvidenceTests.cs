using System.Text.Json;
using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

[Collection("Reviewed selector browser contracts")]
public sealed class RegionEvidenceTests
{
    private const string Home = "<div data-home-ambient-suggestions></div>";
    private const string Thread = """
        <div class="thread-scroll-container">
          <div data-thread-scroll-footer="true"><div data-codex-composer-root></div></div>
        </div>
        """;

    [Fact]
    public void RegionProbeIsOptInAndUsesNoPageTextOrNavigationState()
    {
        var script = PresentationEvidenceScriptBuilder.Build(observeRegions: true);
        Assert.DoesNotContain("data-home-ambient-suggestions", PresentationEvidenceScriptBuilder.Build(), StringComparison.Ordinal);
        Assert.DoesNotContain("data-thread-scroll-footer", PresentationEvidenceScriptBuilder.Build(), StringComparison.Ordinal);
        foreach (var name in new[] { "textContent", "innerHTML", "innerText", "location", "history.",
                     "document.title", "getAttribute(", "localStorage", "fetch(", "XMLHttpRequest" })
        {
            Assert.DoesNotContain(name, script, StringComparison.OrdinalIgnoreCase);
        }
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task OnlyUnambiguousVisiblePageStructureSelectsARegion()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            async Task<SemanticRegion> ReadAsync(string contents, string sibling = "", string surface = "default")
            {
                await page.SetContentAsync($"""
                    <!DOCTYPE html><body><div id="root">
                      <main data-app-shell-main-surface="{surface}">
                        <div data-app-shell-main-pane="true">{contents}</div>
                        <div>private text that cannot appear in the probe</div>
                      </main>{sibling}
                    </div></body>
                    """);
                var json = await page.EvaluateExpressionAsync<string>(
                    PresentationEvidenceScriptBuilder.Build(observeRegions: true));
                using var report = JsonDocument.Parse(json);
                Assert.All(report.RootElement.EnumerateObject(), item =>
                    Assert.True(item.Value.ValueKind is JsonValueKind.True or JsonValueKind.False));
                var evidence = PresentationEvidenceScriptBuilder.Parse(json);
                return ReviewedSemanticRegionResolver.ResolvePage(evidence);
            }

            Assert.Equal(SemanticRegion.Home, await ReadAsync(Home));
            Assert.Equal(SemanticRegion.Home, await ReadAsync("<section class='group/home-suggestions'></section>"));
            Assert.Equal(SemanticRegion.Home, await ReadAsync("<div data-home-feed-viewport><div data-home-feed-composer></div></div>"));
            Assert.Equal(SemanticRegion.Home, await ReadAsync("<section data-home-below-composer><div data-home-suggestion-group></div></section>"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync("<div data-home-feed-composer></div>"));
            Assert.Equal(SemanticRegion.Conversation, await ReadAsync(Thread));
            Assert.Equal(SemanticRegion.Conversation, await ReadAsync("""
                <div class="thread-scroll-container">
                  <div class="pointer-events-none absolute inset-x-0 bottom-0">
                    <div data-thread-scroll-footer="true"></div>
                  </div>
                </div>
                """));
            Assert.Equal(SemanticRegion.Global, await ReadAsync(""));
            Assert.Equal(SemanticRegion.Global, await ReadAsync("""
                <div class="thread-scroll-container"><section><div data-thread-scroll-footer="true"></div></section></div>
                """));
            Assert.Equal(SemanticRegion.Global, await ReadAsync("<div data-thread-scroll-footer='true'></div>"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync(Home + Thread));
            Assert.Equal(SemanticRegion.Global, await ReadAsync(Home + "<div data-settings-panel></div>"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync(Home, surface: "browser"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync($"<aside>{Thread}</aside>"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync($"<div role='dialog'>{Thread}</div>"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync($"<dialog open>{Thread}</dialog>"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync($"<div data-mcp-extension-surface>{Thread}</div>"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync($"<div inert>{Thread}</div>"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync($"<div aria-hidden='true'>{Thread}</div>"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync("<div data-thread-scroll-footer='true'></div><div data-codex-composer-root></div>"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync($"<div data-app-shell-focus-area='right-panel'>{Home}</div>"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync($"<main>{Thread}</main>"));
            Assert.Equal(SemanticRegion.Global, await ReadAsync($"<div data-app-shell-active-page='false'>{Home}</div>"));
            Assert.Equal(SemanticRegion.Home, await ReadAsync(Home + $"<div style='display:none'>{Thread}</div>"));
            Assert.Equal(SemanticRegion.Home, await ReadAsync(Home + $"<div style='visibility:hidden'>{Thread}</div>"));
            Assert.Equal(SemanticRegion.Conversation, await ReadAsync(Thread + $"<div style='visibility:hidden'>{Home}</div>"));
            Assert.Equal(SemanticRegion.Conversation, await ReadAsync(Thread + $"<section hidden>{Home}</section>"));
            const string otherShell = "<main data-app-shell-main-surface='default'><div data-app-shell-main-pane='true'></div></main>";
            Assert.Equal(SemanticRegion.Global, await ReadAsync(Thread, otherShell));
            Assert.Equal(SemanticRegion.Home, await ReadAsync(Home, $"<div hidden>{otherShell}</div>"));
        });
    }

    [Fact]
    public void UnknownPageDoesNotDisableRecognitionButLossOfShellDoes()
    {
        var evidence = PresentationEvidence.FullySupported with { RegionProbeEnabled = true };
        var match = PresentationContractCatalog.Match(evidence, finalizeBaselineFallback: false);
        Assert.True(match.Capabilities.Regions.IsAvailable);
        Assert.Equal(SemanticRegion.Global, ReviewedSemanticRegionResolver.ResolvePage(evidence));
        var noShell = evidence with { ShellStructure = false, HomeSurface = true };
        Assert.Equal(SemanticRegion.Global, ReviewedSemanticRegionResolver.ResolvePage(noShell));
        Assert.False(PresentationContractCatalog.Observe(match.Snapshot, noShell).Regions.IsAvailable);
        Assert.Equal(CompatibilityCapabilityReasonCode.NoMatchingPresentationContract,
            PresentationContractCatalog.Match(noShell, finalizeBaselineFallback: true).Capabilities.Regions.ReasonCode);
        Assert.Equal(CompatibilityCapabilityReasonCode.DisabledForGeneration,
            PresentationContractCatalog.Match(PresentationEvidence.FullySupported,
                finalizeBaselineFallback: false).Capabilities.Regions.ReasonCode);
    }
}
