using System.Text.Json;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

[Collection("Reviewed selector browser contracts")]
public sealed class ThemeEvidenceTests
{
    private static readonly bool[] ProbeModes = [false, true];

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, false, null)]
    [InlineData(true, true, true, null)]
    [InlineData(false, true, false, null)]
    public void OnlyUnambiguousWorkPageMarkersSelectATheme(bool valid, bool dark, bool light, bool? expected)
    {
        var evidence = PresentationEvidenceScriptBuilder.Parse(JsonSerializer.Serialize(new
        {
            globalStructure = valid,
            darkTheme = dark,
            lightTheme = light,
        }));
        Assert.Equal(expected, evidence.UsesDarkTheme);
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task LiveRootThemeChangesAreBooleanOnlyWithOrWithoutPageSwitching()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await page.SetContentAsync("""
                <!DOCTYPE html><html><body><div id="root"><main>
                <div class="dark">private text</div></main></div></body></html>
                """);
            foreach (var observe in ProbeModes)
            {
                async Task<bool?> ReadAsync(string classes, string theme)
                {
                    await page.EvaluateFunctionAsync("""
                        (classes, theme) => {
                          document.documentElement.className = classes;
                          document.documentElement.dataset.theme = theme;
                        }
                        """, classes, theme);
                    var json = await page.EvaluateExpressionAsync<string>(PresentationEvidenceScriptBuilder.Build(observe));
                    using var report = JsonDocument.Parse(json);
                    Assert.All(report.RootElement.EnumerateObject(), item =>
                        Assert.True(item.Value.ValueKind is JsonValueKind.True or JsonValueKind.False));
                    return PresentationEvidenceScriptBuilder.Parse(json).UsesDarkTheme;
                }

                Assert.Null(await ReadAsync("", ""));
                Assert.True(await ReadAsync("electron-dark", ""));
                Assert.False(await ReadAsync("light", ""));
                Assert.True(await ReadAsync("", "dark"));
                Assert.False(await ReadAsync("", "light"));
                Assert.Null(await ReadAsync("dark", "light"));
            }
        });
    }
}
