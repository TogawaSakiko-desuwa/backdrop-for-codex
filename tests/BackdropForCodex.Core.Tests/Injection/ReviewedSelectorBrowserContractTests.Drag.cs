using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

public sealed partial class ReviewedSelectorBrowserContractTests
{
    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SidebarResize_OnlySkipsFixedRowsDuringVerticalDrag()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, ResizeFixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet());
            await page.EvaluateExpressionAsync("""
                (() => {
                  const list = document.querySelector('[role="list"]');
                  const fixed = list.firstElementChild;
                  for (let i = 0; i < 100; i++) {
                    const copy = fixed.cloneNode(true);
                    copy.firstElementChild.classList.remove('probe');
                    list.append(copy);
                  }
                  const port = document.querySelector('.overflow-y-auto');
                  port.scrollTop = 612;
                  const grip = document.querySelector('#grip');
                  grip.onpointerdown = e => {
                    e.preventDefault();
                    grip.setPointerCapture(e.pointerId);
                  };
                  grip.onpointermove = e => {
                    if (grip.hasPointerCapture(e.pointerId))
                      document.querySelector('aside').style.width = e.clientX + 'px';
                  };
                })()
                """);

            const string geometry = """
                (() => {
                  const port = document.querySelector('.overflow-y-auto');
                  return [port.scrollTop, port.scrollHeight, port.clientHeight];
                })()
                """;
            const string visibility = """
                [...document.querySelectorAll('.probe')].slice(0, 4)
                  .map(el => getComputedStyle(el).contentVisibility)
                """;
            string[] native = ["visible", "visible", "visible", "visible"];
            var initial = await page.EvaluateExpressionAsync<int[]>(geometry);
            Assert.Equal(612, initial[0]);
            Assert.Equal(native, await page.EvaluateExpressionAsync<string[]>(visibility));

            await page.Mouse.MoveAsync(206, 40);
            await page.Mouse.DownAsync();
            try
            {
                await page.Mouse.MoveAsync(320, 40);
                Assert.Equal(320, await page.EvaluateExpressionAsync<int>(
                    "document.querySelector('aside').clientWidth"));
                Assert.Equal(
                    ["auto", "visible", "visible", "visible"],
                    await page.EvaluateExpressionAsync<string[]>(visibility));
                Assert.Equal(initial, await page.EvaluateExpressionAsync<int[]>(geometry));
            }
            finally
            {
                await page.Mouse.UpAsync();
            }

            Assert.Equal(native, await page.EvaluateExpressionAsync<string[]>(visibility));
            Assert.Equal(initial, await page.EvaluateExpressionAsync<int[]>(geometry));

            await page.Mouse.MoveAsync(36, 246);
            await page.Mouse.DownAsync();
            try
            {
                Assert.True(await page.EvaluateExpressionAsync<bool>(
                    "document.querySelector('#other').matches(':active')"));
                Assert.Equal(native, await page.EvaluateExpressionAsync<string[]>(visibility));
            }
            finally
            {
                await page.Mouse.UpAsync();
            }
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task MessageGlass_FollowsWideTableRemovalAndRemount()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await LoadFixtureAsync(page, AdvancedFixture);
            await AddOwnedStyleAsync(page, BuildStyleSheet());
            const string id = "codex-current-wide-table-message";
            AssertPseudoGlass(await ReadSnapshotsAsync(page), id);

            // Long conversations can keep the message shell while recycling its table.
            await page.EvaluateExpressionAsync("""
                (() => {
                  const card = document.querySelector('[data-fixture-id="codex-current-wide-table-message"]');
                  const table = card.querySelector('table');
                  const parent = table.parentNode;
                  table.remove();
                  globalThis.remountTable = () => parent.appendChild(table);
                })()
                """);
            var unmounted = await ReadSnapshotsAsync(page);
            AssertGlass(unmounted, id);
            Assert.Equal("none", unmounted[id].BeforeBackdropFilter);

            await page.EvaluateExpressionAsync("void globalThis.remountTable()");
            var remounted = await ReadSnapshotsAsync(page);
            AssertClear(remounted, id);
            AssertPseudoGlass(remounted, id);
            AssertGlass(remounted, "codex-current-narrow-table-message");
        });
    }

    private const string ResizeFixture = """
        <html><head><style>
          body { margin: 0; --height-token-row: 30px; }
          aside { width: 200px; }
          .overflow-y-auto { height: 180px; overflow-y: auto; }
          .h-\[var\(--height-token-row\)\] { height: var(--height-token-row); }
          #grip { position: absolute; left: 200px; top: 0; width: 12px; height: 180px; }
          #other { position: absolute; left: 0; top: 240px; width: 90px; height: 14px; }
        </style></head><body>
          <div id="root">
            <div data-app-shell-frame="true" data-app-shell-page-surface="true">
              <div data-app-shell-workspace="true">
                <aside class="app-shell-left-panel">
                  <div class="sidebar-navigation">
                    <nav><div class="overflow-y-auto"><section><div role="list">
                      <div role="listitem">
                        <div role="group" class="probe relative group text-sm h-[var(--height-token-row)]">
                          <button>Item</button>
                        </div>
                      </div>
                      <div role="listitem">
                        <div role="button" class="probe relative group text-sm h-[var(--height-token-row)]"></div>
                        <div role="group" class="probe relative group text-sm"></div>
                      </div>
                    </div></section></div></nav>
                  </div>
                  <div role="group" class="probe relative group text-sm h-[var(--height-token-row)]"></div>
                  <div><div id="grip" role="separator" aria-orientation="vertical"></div></div>
                  <div id="other" role="separator" aria-orientation="horizontal"></div>
                </aside>
              </div>
            </div>
          </div>
        </body></html>
        """;
}
