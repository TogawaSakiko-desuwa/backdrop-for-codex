using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Dynamic;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Tests.Infrastructure;
using PuppeteerSharp;
using Xunit;

namespace BackdropForCodex.Core.Tests.Injection;

[Collection("Reviewed selector browser contracts")]
public sealed class EncodedWallpaperStreamBrowserContractTests
{
    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task ReadabilityWaitsForTheDecodedFrameAndKeepsItAcrossStyleDowngrades()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            await page.EvaluateExpressionAsync("""
                window.samples = 0;
                window.ready = false;
                Object.defineProperties(HTMLVideoElement.prototype, {
                  currentSrc: { get() { return this.src; } },
                  readyState: { get() { return ready ? 2 : 1; } }
                });
                CanvasRenderingContext2D.prototype.drawImage = function(source) {
                  if (source !== document.querySelector('video')) throw new Error('Unexpected source');
                  this.fillStyle = ++samples === 1 ? 'white' : 'black';
                  this.fillRect(0, 0, this.canvas.width, this.canvas.height);
                };
                """);
            const long generation = 1206;
            var options = new DynamicWallpaperInjectionOptions(generation, WallpaperObjectFit.Cover, 1,
                new GlassEffectOptions(automaticReadability: true), new WallpaperCompositionOptions());
            await page.EvaluateExpressionAsync<PrepareReceipt>(
                InjectionScriptBuilder.BuildPrepareEncodedStream(options, Descriptor(generation)));
            await AppendStartupAsync(page, generation);
            Assert.Equal(0, await page.EvaluateExpressionAsync<int>("samples"));
            await page.EvaluateExpressionAsync("""
                window.ready = true;
                document.querySelector('video').dispatchEvent(new Event('loadeddata'));
                """);
            const string DarkOverlay =
                "getComputedStyle(document.documentElement).getPropertyValue('--codex-wallpaper-auto-dark').trim()";
            Assert.Equal("0.56", await page.EvaluateExpressionAsync<string>(DarkOverlay));
            var declared = PresentationContractCatalog.CreateFullySupportedCapabilities();
            var reduced = new CompatibilityCapabilities(declared.Global, declared.Regions, declared.Glass, declared.Audio,
                CompatibilityCapability.Disabled(CompatibilityCapabilityReasonCode.StructuralProbeFailed));
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(generation, reduced)));
            Assert.Equal(1, await page.EvaluateExpressionAsync<int>("samples"));
            Assert.Equal("0.56", await page.EvaluateExpressionAsync<string>(DarkOverlay));
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCleanupEncodedStream(generation)));
        });
    }

    [Fact]
    public void StreamScriptsSerializePayloadsWithoutPublishingCodeTokens()
    {
        var descriptor = Descriptor(generation: 701);
        var options = Options(generation: 701);
        var segment = Segment(
            generation: 701,
            sequence: 0,
            EncodedWallpaperSegmentKind.Initialization,
            isKeyFrame: false,
            new byte[] { 0, 1, 2, 255 });

        var prepare = InjectionScriptBuilder.BuildPrepareEncodedStream(options, descriptor);
        var append = InjectionScriptBuilder.BuildAppendEncodedStream(segment);

        Assert.Contains("MediaSource", prepare, StringComparison.Ordinal);
        Assert.Contains("appendBuffer", append, StringComparison.Ordinal);
        Assert.DoesNotContain("__BACKDROP_FOR_CODEX_", prepare, StringComparison.Ordinal);
        Assert.DoesNotContain("__BACKDROP_FOR_CODEX_", append, StringComparison.Ordinal);
        Assert.Contains("AAEC/w==", append, StringComparison.Ordinal);
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SharedWorkspace_StreamAdaptsOnlyOnPublishAndReleasesTheOldGeneration()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            await page.EvaluateExpressionAsync("""
                document.getElementById("native").outerHTML =
                  '<div id="root"><div style="position:relative">' +
                  '<div id="paint" aria-hidden="true" style="position:absolute;inset:0;pointer-events:none;background:navy"></div>' +
                  '<main data-app-shell-main-surface="default" style="height:95vh"><div data-app-shell-main-pane="true"></div></main>' +
                  '</div></div>';
                """);
            const string Paint = "getComputedStyle(document.getElementById('paint')).backgroundColor";
            var original = await page.EvaluateExpressionAsync<string>(Paint);
            const long generation = 1205;
            await page.EvaluateExpressionAsync<PrepareReceipt>(InjectionScriptBuilder.BuildPrepareEncodedStream(
                Options(generation), Descriptor(generation)));
            Assert.Equal(original, await page.EvaluateExpressionAsync<string>(Paint));
            await AppendStartupAsync(page, generation);
            Assert.Equal("rgba(0, 0, 0, 0)", await page.EvaluateExpressionAsync<string>(Paint));
            await page.EvaluateExpressionAsync("""
                window.oldState = globalThis.__codexWallpaperOwnedState_v1;
                window.oldRefresh = window.oldState.refreshWorkspace;
                """);
            await PublishAsync(page, generation + 1);
            Assert.True(await page.EvaluateExpressionAsync<bool>("oldState.cleaned && !oldState.refreshWorkspace"));
            await page.EvaluateExpressionAsync("oldRefresh()");
            Assert.Equal("rgba(0, 0, 0, 0)", await page.EvaluateExpressionAsync<string>(Paint));
            await page.EvaluateExpressionAsync("document.getElementById('paint').setAttribute('role', 'alert')");
            Assert.Equal(original, await page.EvaluateExpressionAsync<string>(Paint));
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCleanupEncodedStream(generation + 1)));
            Assert.Equal(original, await page.EvaluateExpressionAsync<string>(Paint));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task ModuleClasses_StreamSkipsDisabledSurfacesOnStartupAndDowngrade()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            await page.EvaluateExpressionAsync("document.body.insertAdjacentHTML('afterbegin', '<div id=\"root\"></div>')");
            const long generation = 1203;
            var declared = PresentationContractCatalog.CreateFullySupportedCapabilities();
            var unavailable = CompatibilityCapability.Disabled(CompatibilityCapabilityReasonCode.StructuralProbeFailed);
            var reduced = declared.DowngradeWith(new CompatibilityCapabilities(
                declared.Global, declared.Regions, unavailable, declared.Audio, unavailable));
            const string Reduced = """
                (() => {
                  const state = globalThis.__codexWallpaperOwnedState_v1;
                  const css = Array.from(state.style.sheet.cssRules, r => r.cssText).join(" ");
                  return !state.stopModuleIndex && state.root.dataset.codexWallpaperContrastFallback === 'true' &&
                    !css.includes('[class^="_tableContainer_"]');
                })()
                """;
            await page.EvaluateExpressionAsync<PrepareReceipt>(
                InjectionScriptBuilder.BuildPrepareEncodedStream(Options(generation), Descriptor(generation), reduced));
            await AppendStartupAsync(page, generation);
            Assert.True(await page.EvaluateExpressionAsync<bool>(Reduced));

            await PublishAsync(page, generation + 1);
            Assert.False(await page.EvaluateExpressionAsync<bool>(Reduced));
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCapabilityDowngrade(generation + 1, reduced)));
            Assert.True(await page.EvaluateExpressionAsync<bool>(Reduced));
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCleanupEncodedStream(generation + 1)));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task ModuleClasses_StreamTracksOnlyPublishedGenerationAndFallsBackForUnknownTokens()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            await page.EvaluateExpressionAsync("""
                document.body.insertAdjacentHTML('afterbegin', '<div id="root"><main></main></div>');
                """);
            const long generation = 1201;
            await PublishAsync(page, generation);
            const string Active = """
                (() => {
                  const state = globalThis.__codexWallpaperOwnedState_v1;
                  const css = Array.from(state.style.sheet.cssRules, r => r.cssText).join(" ");
                  return typeof state.stopModuleIndex === 'function' &&
                    !css.includes('[class~="@container/app-shell-detail-panel"]') &&
                    !css.includes('[class^="_TableWrapper_"]');
                })()
                """;
            Assert.True(await page.EvaluateExpressionAsync<bool>(Active));

            await page.EvaluateExpressionAsync("""
                globalThis.previous = globalThis.__codexWallpaperOwnedState_v1;
                document.querySelector('#root main').innerHTML =
                  '<div data-response-annotation-conversation data-response-annotation-target id="response">' +
                  '<div data-markdown-table="true" data-wide-block><div class="_TableScroller_a">' +
                  '<div class="_TableWrapper_a"><table class="_Table_a"></table></div></div></div></div>';
                """);
            const string Wide = "getComputedStyle(document.querySelector('#response'), '::before').backdropFilter !== 'none'";
            Assert.True(await page.EvaluateExpressionAsync<bool>(Wide));
            Assert.True(await page.EvaluateExpressionAsync<bool>(Active));

            await PublishAsync(page, generation + 1);
            Assert.True(await page.EvaluateExpressionAsync<bool>("previous.cleaned && !previous.stopModuleIndex"));
            Assert.True(await page.EvaluateExpressionAsync<bool>(Active));
            await page.EvaluateExpressionAsync("document.querySelector('table').className = '_Table_a:unsupported'");
            Assert.False(await page.EvaluateExpressionAsync<bool>(Active));
            Assert.True(await page.EvaluateExpressionAsync<bool>(Wide));
            await page.EvaluateExpressionAsync("document.querySelector('table').className = 'ordinary'");
            Assert.False(await page.EvaluateExpressionAsync<bool>(Wide));
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCleanupEncodedStream(generation + 1)));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task PageSink_AppendsBinaryArgumentsThroughBothDecodersWithoutChangingBytes()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            const long generation = 709;
            await using var sink = new PuppeteerEncodedWallpaperPageSink(page);
            Assert.True((await sink.PrepareAsync(Options(generation), Descriptor(generation))).Prepared);
            await page.EvaluateExpressionAsync("""
                (() => {
                  const original = TestSourceBuffer.prototype.appendBuffer;
                  TestSourceBuffer.prototype.appendBuffer = function (bytes) {
                    globalThis.__testMse.lastBytes = [bytes.length, bytes[0], bytes[1], bytes[2], bytes.at(-1)];
                    return original.call(this, bytes);
                  };
                  globalThis.__testMse.atob = globalThis.atob;
                  if (typeof Uint8Array.fromBase64 === 'function') {
                    globalThis.atob = () => { throw new Error('unexpected binary string'); };
                  }
                })()
                """);
            byte[] bytes = new byte[256 * 1024 + 1];
            bytes[0] = 251;
            bytes[1] = 255;
            bytes[^1] = 177;
            const string LastBytes = "globalThis.__testMse.lastBytes";
            int[] expected = [bytes.Length, 251, 255, 0, 177];
            var init = await sink.AppendAsync(Segment(
                generation, 0, EncodedWallpaperSegmentKind.Initialization, false, bytes));
            Assert.True(init.Appended);
            Assert.False(init.Published);
            Assert.False(init.PageHidden);
            Assert.Equal(expected, await page.EvaluateExpressionAsync<int[]>(LastBytes));

            await page.EvaluateExpressionAsync("""
                globalThis.atob = globalThis.__testMse.atob;
                Uint8Array.fromBase64 = undefined;
                Object.defineProperty(document, "hidden", { value: true, configurable: true });
                """);
            var key = await sink.AppendAsync(Segment(
                generation, 1, EncodedWallpaperSegmentKind.Media, true, bytes));
            Assert.True(key.Published);
            Assert.True(key.PageHidden);
            Assert.Equal(expected, await page.EvaluateExpressionAsync<int[]>(LastBytes));
            Assert.True(await sink.CleanupAsync(generation));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task PageSink_LargeFragmentDeliveryDoesNotRetainTransferPayloads()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            // Model decoded video metadata too, so the real heartbeat keeps
            // the synthetic player alive even on a slow runner.
            await page.EvaluateExpressionAsync("""
                void Object.defineProperties(HTMLVideoElement.prototype, {
                  currentSrc: { get() { return this.src; }, configurable: true },
                  readyState: { get() { return 4; }, configurable: true },
                  videoWidth: { get() { return 1920; }, configurable: true },
                  videoHeight: { get() { return 1080; }, configurable: true },
                  error: { get() { return null; }, configurable: true }
                });
                """);
            const long generation = 711;
            await using var sink = new PuppeteerEncodedWallpaperPageSink(page);
            Assert.True((await sink.PrepareAsync(Options(generation), Descriptor(generation))).Prepared);
            var bytes = new byte[(2 * 1024 * 1024) + 5];
            var random = new Random(711);
            var init = Segment(generation, 0, EncodedWallpaperSegmentKind.Initialization, false, bytes.AsMemory(0, 7));
            Assert.True((await sink.AppendAsync(init)).Appended);
            var session = await page.CreateCDPSessionAsync();
            try
            {
                async Task<long> MeasureRetainedBytesAsync()
                {
                    await session.SendAsync("HeapProfiler.collectGarbage");
                    var usage = await session.SendAsync<System.Text.Json.JsonElement>("Runtime.getHeapUsage");
                    return usage.GetProperty("usedSize").GetInt64() + usage.GetProperty("backingStorageSize").GetInt64();
                }

                long baseline = 0;
                long peakHeap = 0;
                for (var sequence = 1; sequence <= 40; sequence++)
                {
                    random.NextBytes(bytes);
                    var fragment = Segment(generation, sequence, EncodedWallpaperSegmentKind.Media, true, bytes);
                    var receipt = await sink.AppendAsync(fragment);
                    Assert.True(receipt.Appended && receipt.Published);
                    if (sequence == 4)
                    {
                        baseline = await MeasureRetainedBytesAsync();
                    }

                    if (sequence % 5 == 0)
                    {
                        // Repeated Runtime arguments can grow V8 by two copies of
                        // each base64 string until a major GC. Check before forcing it.
                        var usage = await session.SendAsync<System.Text.Json.JsonElement>("Runtime.getHeapUsage");
                        peakHeap = Math.Max(peakHeap, usage.GetProperty("usedSize").GetInt64());
                        var heartbeat = await page.EvaluateExpressionAsync<int>(
                            EncodedStreamInjectionScriptModule.BuildPlaybackHeartbeat(generation));
                        Assert.NotEqual((int)DynamicWallpaperHeartbeat.Rejected, heartbeat);
                    }
                }

                Assert.True(peakHeap - baseline < 64 * 1024 * 1024,
                    $"Heap grew by {peakHeap - baseline} bytes before collection.");
                var retained = await MeasureRetainedBytesAsync() - baseline;
                Assert.True(retained < 16 * 1024 * 1024, $"Retained {retained} bytes after 36 large fragments.");
                Assert.True(await sink.CleanupAsync(generation));
            }
            finally
            {
                await session.DetachAsync();
            }
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task PageSink_PublishesLargeSegmentsOnceAndIgnoresCancelledTransfers()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            const long generation = 710;
            await using var sink = new PuppeteerEncodedWallpaperPageSink(page);
            Assert.True((await sink.PrepareAsync(Options(generation), Descriptor(generation))).Prepared);
            await page.EvaluateExpressionAsync("""
                (() => {
                  const original = TestSourceBuffer.prototype.appendBuffer;
                  globalThis.__testMse.received = [];
                  TestSourceBuffer.prototype.appendBuffer = function (bytes) {
                    const exact = bytes.every((b, i) => b === ((i * 29 + (i >>> 10)) & 255));
                    globalThis.__testMse.received.push(exact ? bytes.length : -1);
                    return original.call(this, bytes);
                  };
                })()
                """);

            byte[] bytes = new byte[2 * 1024 * 1024 + 3];
            for (var i = 0; i < bytes.Length; i++)
            {
                bytes[i] = (byte)((i * 29 + (i >> 10)) & 255);
            }

            var init = Segment(generation, 0, EncodedWallpaperSegmentKind.Initialization, false, bytes.AsMemory(0, 7));
            var media = Segment(generation, 1, EncodedWallpaperSegmentKind.Media, true, bytes);
            const string Received = "globalThis.__testMse.received";

            Assert.True((await sink.AppendAsync(init)).Appended);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => sink.AppendAsync(media, new CancellationToken(canceled: true)));
            Assert.Equal(7, Assert.Single(await page.EvaluateExpressionAsync<int[]>(Received)));

            int[] expected = [7, bytes.Length];
            var result = await sink.AppendAsync(media);
            Assert.True(result.Appended);
            Assert.True(result.Published);
            Assert.Equal(media.Sequence, result.Sequence);
            Assert.Equal(expected, await page.EvaluateExpressionAsync<int[]>(Received));

            // The compatibility decoder must also work for multipart data. No
            // complete base64 copy should be passed to the decoder on this path.
            await page.EvaluateExpressionAsync("""
                (() => {
                  Uint8Array.prototype.setFromBase64 = undefined;
                  Uint8Array.fromBase64 = undefined;
                  const decode = globalThis.atob;
                  globalThis.atob = part => {
                    if (part.length > 192 * 1024) throw new Error("Oversized transfer");
                    return decode.call(globalThis, part);
                  };
                })()
                """);
            const int part = 144 * 1024;
            foreach (var length in new[] { 1023, 1024, 1025, part - 1, part, part + 1, part * 2, bytes.Length })
            {
                var next = Segment(generation, expected.Length, EncodedWallpaperSegmentKind.Media, true,
                    bytes.AsMemory(0, length));
                Assert.True((await sink.AppendAsync(next)).Appended);
                expected = [.. expected, length];
            }

            Assert.Equal(expected, await page.EvaluateExpressionAsync<int[]>(Received));
            Assert.True(await sink.CleanupAsync(generation));
            var stale = await sink.AppendAsync(media);
            Assert.False(stale.Appended);
            Assert.Equal("generation-not-owned", stale.Reason);
            Assert.Equal(expected, await page.EvaluateExpressionAsync<int[]>(Received));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task StartupPublishesOnlyAfterAcknowledgedInitializationAndKeyFrame()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            var generation = 701L;

            var prepared = await page.EvaluateExpressionAsync<PrepareReceipt>(
                InjectionScriptBuilder.BuildPrepareEncodedStream(
                    Options(generation),
                    Descriptor(generation)));
            var beforeAppend = await ReadStateAsync(page);
            var initialization = await page.EvaluateExpressionAsync<AppendReceipt>(
                InjectionScriptBuilder.BuildAppendEncodedStream(
                    Segment(
                        generation,
                        sequence: 0,
                        EncodedWallpaperSegmentKind.Initialization,
                        isKeyFrame: false,
                        new byte[] { 1, 2, 3 })));
            var beforeKeyFrame = await ReadStateAsync(page);
            var keyFrame = await page.EvaluateExpressionAsync<AppendReceipt>(
                InjectionScriptBuilder.BuildAppendEncodedStream(
                    Segment(
                        generation,
                        sequence: 1,
                        EncodedWallpaperSegmentKind.Media,
                        isKeyFrame: true,
                        new byte[] { 4, 5, 6 })));
            var published = await ReadStateAsync(page);

            Assert.True(prepared.Prepared);
            Assert.False(beforeAppend.RootPresent);
            Assert.Equal(generation, beforeAppend.PendingGeneration);
            Assert.True(initialization.Appended);
            Assert.False(initialization.Published);
            Assert.False(beforeKeyFrame.RootPresent);
            Assert.True(keyFrame.Appended);
            Assert.True(keyFrame.Published);
            Assert.True(published.RootPresent);
            Assert.Equal(generation, published.ActiveGeneration);
            Assert.Null(published.PendingGeneration);
            Assert.Equal(2, published.AppendCount);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task SameGenerationHandoffKeepsOneFrameUntilTheReplacementDecodes()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            const long generation = 1207;
            await PublishDrawableStreamAsync(page, generation);
            var token = Guid.NewGuid();
            var prepare = InjectionScriptBuilder.BuildPrepareEncodedStream(Options(generation), Descriptor(generation));
            var release = EncodedStreamInjectionScriptModule.BuildReleaseFrame(generation, token);

            Assert.False((await page.EvaluateExpressionAsync<PrepareReceipt>(prepare)).Prepared);
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                EncodedStreamInjectionScriptModule.BuildHoldFrame(generation, token)));
            Assert.False(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildHeartbeat(generation)));
            Assert.True(await page.EvaluateExpressionAsync<bool>("""
                (() => {
                  const frame = __testMse.frame = document.querySelector("canvas");
                  const old = __testMse.old;
                  return frame?.width === 1920 && frame.height === 1080 &&
                    frame.style.objectFit === "cover" && frame.style.opacity === "0.8" &&
                    frame.nextElementSibling === old.overlay && old.style.isConnected &&
                    !document.querySelector("video") && !old.media.hasAttribute("src") &&
                    __testMse.source.readyState === "ended" && __testMse.revocationCount === 1;
                })()
                """));

            await page.EvaluateExpressionAsync("__testMse.decoded = false");
            Assert.True((await page.EvaluateExpressionAsync<PrepareReceipt>(prepare)).Prepared);
            Assert.True(await page.EvaluateExpressionAsync<bool>("__testMse.frame.isConnected"));
            await AppendStartupAsync(page, generation);
            Assert.True(await page.EvaluateExpressionAsync<bool>(release));
            Assert.True(await page.EvaluateExpressionAsync<bool>("""
                __testMse.old.cleaned && __testMse.frame.isConnected &&
                document.querySelectorAll("video").length === 1 &&
                document.querySelector("video").style.visibility === "hidden" &&
                __testMse.frame.parentElement === document.querySelector("video").parentElement
                """));
            await page.EvaluateExpressionAsync("""
                __testMse.decoded = true;
                document.querySelector("video").dispatchEvent(new Event("loadeddata"));
                """);
            Assert.True(await page.EvaluateExpressionAsync<bool>(release));
            Assert.True(await page.EvaluateExpressionAsync<bool>("""
                !document.querySelector("canvas") && __testMse.frame.width === 0 &&
                document.querySelector("video").style.visibility === ""
                """));
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildHeartbeat(generation)));
            await AddOwnedDomResidualAsync(page, generation);
            Assert.False(await page.EvaluateExpressionAsync<bool>(release));
            await RemoveOwnedDomResidualAsync(page);
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCleanupEncodedStream(generation)));
            Assert.Equal(2, (await ReadStateAsync(page)).RevocationCount);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task HeldFrameRequiresItsOwnReleaseTokenAndExpiresWithoutHeartbeat()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            const long generation = 1208;
            await PublishDrawableStreamAsync(page, generation);
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            var release = EncodedStreamInjectionScriptModule.BuildReleaseFrame(generation, first);
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                EncodedStreamInjectionScriptModule.BuildHoldFrame(generation, first)));
            Assert.False(await page.EvaluateExpressionAsync<bool>(
                EncodedStreamInjectionScriptModule.BuildReleaseFrame(generation, second)));
            Assert.True(await page.EvaluateExpressionAsync<bool>("!!document.querySelector('canvas')"));
            Assert.True(await page.EvaluateExpressionAsync<bool>(release));
            Assert.False((await ReadStateAsync(page)).RootPresent);

            await PublishAsync(page, generation);
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                EncodedStreamInjectionScriptModule.BuildHoldFrame(generation, second)));
            Assert.False(await page.EvaluateExpressionAsync<bool>(release));
            await page.EvaluateExpressionAsync("__testMse.advanceLease(9999)");
            Assert.True((await ReadStateAsync(page)).RootPresent);
            await page.EvaluateExpressionAsync("__testMse.advanceLease(1)");
            var expired = await ReadStateAsync(page);
            Assert.Null(expired.ActiveGeneration);
            Assert.False(expired.RootPresent);
            Assert.Equal(2, expired.RevocationCount);
            Assert.True(await page.EvaluateExpressionAsync<bool>("""
                !document.querySelector("[data-codex-wallpaper-owner]") && __testMse.intervals.size === 0
                """));
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                EncodedStreamInjectionScriptModule.BuildReleaseFrame(generation, second)));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task HoldRejectsUnverifiedOrUndrawableMediaWithoutRetiringThePlayer()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            const long generation = 1209;
            await PublishDrawableStreamAsync(page, generation);
            var hold = EncodedStreamInjectionScriptModule.BuildHoldFrame(generation, Guid.NewGuid());
            await page.EvaluateExpressionAsync("__testMse.old.media.muted = false");
            Assert.False(await page.EvaluateExpressionAsync<bool>(hold));
            await page.EvaluateExpressionAsync("__testMse.old.media.muted = true; __testMse.decoded = false");
            Assert.False(await page.EvaluateExpressionAsync<bool>(hold));
            await page.EvaluateExpressionAsync("__testMse.decoded = true; __testMse.failDraw = true");
            Assert.False(await page.EvaluateExpressionAsync<bool>(hold));
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildHeartbeat(generation)));
            Assert.True(await page.EvaluateExpressionAsync<bool>("""
                !document.querySelector("canvas") && __testMse.revocationCount === 0 &&
                document.querySelector("video") === __testMse.old.media
                """));
            Assert.True(await page.EvaluateExpressionAsync<bool>(InjectionScriptBuilder.BuildCleanupEncodedStream(generation)));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task ReplacementRejectsStaleSegmentsAndAppendFailureCleansExactGeneration()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            await PublishAsync(page, generation: 801);

            await page.EvaluateExpressionAsync<PrepareReceipt>(
                InjectionScriptBuilder.BuildPrepareEncodedStream(
                    Options(generation: 802),
                    Descriptor(generation: 802)));
            Assert.Equal(801, (await ReadStateAsync(page)).ActiveGeneration);
            await AppendStartupAsync(page, generation: 802);
            Assert.Equal(802, (await ReadStateAsync(page)).ActiveGeneration);

            var stale = await page.EvaluateExpressionAsync<AppendReceipt>(
                InjectionScriptBuilder.BuildAppendEncodedStream(
                    Segment(
                        generation: 801,
                        sequence: 2,
                        EncodedWallpaperSegmentKind.Media,
                        isKeyFrame: false,
                        new byte[] { 7 })));
            Assert.False(stale.Appended);
            Assert.Equal("generation-not-owned", stale.Reason);
            Assert.Equal(802, (await ReadStateAsync(page)).ActiveGeneration);

            var supersededCleanup = await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCleanupEncodedStream(generation: 801));
            Assert.True(supersededCleanup);
            Assert.Equal(802, (await ReadStateAsync(page)).ActiveGeneration);

            await AddOwnedDomResidualAsync(page, generation: 801);
            var residualCleanup = await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCleanupEncodedStream(generation: 801));
            Assert.False(residualCleanup);
            Assert.Equal(802, (await ReadStateAsync(page)).ActiveGeneration);
            await RemoveOwnedDomResidualAsync(page);

            await page.EvaluateExpressionAsync<bool>(
                "globalThis.__testMse.failNextAppend = true; true");
            var failure = await Record.ExceptionAsync(() =>
                page.EvaluateExpressionAsync<AppendReceipt>(
                    InjectionScriptBuilder.BuildAppendEncodedStream(
                        Segment(
                            generation: 802,
                            sequence: 2,
                            EncodedWallpaperSegmentKind.Media,
                            isKeyFrame: false,
                            new byte[] { 8 }))));
            var cleaned = await ReadStateAsync(page);

            Assert.NotNull(failure);
            Assert.False(cleaned.RootPresent);
            Assert.Null(cleaned.ActiveGeneration);
            Assert.Null(cleaned.PendingGeneration);
            Assert.True(cleaned.RevocationCount >= 2);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task ActiveStreamPrunesMediaSourceHistoryToABoundedPlaybackWindow()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            const long generation = 901;
            await PublishAsync(page, generation);
            await page.EvaluateExpressionAsync<bool>(
                $$"""
                (() => {
                  const state = globalThis[{{System.Text.Json.JsonSerializer.Serialize(InjectionScriptBuilder.StateProperty)}}];
                  Object.defineProperty(state.media, "currentTime", {
                    configurable: true,
                    value: 40,
                    writable: true
                  });
                  globalThis.__testMse.ranges = [[0, 40]];
                  return true;
                })()
                """);

            var append = await page.EvaluateExpressionAsync<AppendReceipt>(
                InjectionScriptBuilder.BuildAppendEncodedStream(
                    Segment(
                        generation,
                        sequence: 2,
                        EncodedWallpaperSegmentKind.Media,
                        isKeyFrame: false,
                        new byte[] { 3 })));
            var state = await ReadStateAsync(page);

            Assert.True(append.Appended);
            Assert.Equal(1, state.RemoveCount);
            Assert.InRange(state.LastRemovedEnd, 27.9, 28.1);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task HiddenSceneRetainsALiveWindowAndResumesNearTheTailWithoutOverridingHostPause()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            const long generation = 906;
            await PublishAsync(page, generation);
            var stateKey = System.Text.Json.JsonSerializer.Serialize(InjectionScriptBuilder.StateProperty);
            await page.EvaluateExpressionAsync(
                $$"""
                (() => {
                  const state = globalThis[{{stateKey}}];
                  Object.defineProperty(state.media, "currentTime", { value: 1, writable: true });
                  Object.defineProperty(document, "hidden", { value: true, configurable: true });
                  globalThis.__testMse.ranges = [[0, 5], [45, 61]];
                  document.dispatchEvent(new Event("visibilitychange"));
                })()
                """);
            var receipt = await page.EvaluateExpressionAsync<AppendReceipt>(
                InjectionScriptBuilder.BuildAppendEncodedStream(
                    Segment(generation, 2, EncodedWallpaperSegmentKind.Media, true, new byte[] { 3 })));
            Assert.True(receipt.Appended);
            var hidden = await ReadStateAsync(page);
            Assert.Equal(1, hidden.RemoveCount);
            Assert.InRange(hidden.LastRemovedEnd, 48.9, 49.1);
            var position = $"globalThis[{stateKey}].media.currentTime";
            Assert.Equal(1, await page.EvaluateExpressionAsync<double>(position));

            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildSetEncodedStreamPaused(generation, paused: true)));
            await page.EvaluateExpressionAsync("""
                Object.defineProperty(document, "hidden", { value: false, configurable: true });
                document.dispatchEvent(new Event("visibilitychange"));
                """);
            Assert.Equal(1, await page.EvaluateExpressionAsync<double>(position));
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildSetEncodedStreamPaused(generation, paused: false)));
            Assert.InRange(await page.EvaluateExpressionAsync<double>(position), 59, 60.9);

            await page.EvaluateExpressionAsync($"{position} = 59.5");
            await page.EvaluateExpressionAsync("document.dispatchEvent(new Event('visibilitychange'))");
            Assert.Equal(59.5, await page.EvaluateExpressionAsync<double>(position));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task QuotaExceededRetriesOnceAfterRemovingOwnedPlaybackHistory()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            const long generation = 902;
            await PublishAsync(page, generation);
            await page.EvaluateExpressionAsync<bool>(
                $$"""
                (() => {
                  const state = globalThis[{{System.Text.Json.JsonSerializer.Serialize(InjectionScriptBuilder.StateProperty)}}];
                  Object.defineProperty(state.media, "currentTime", {
                    configurable: true,
                    value: 0,
                    writable: true
                  });
                  globalThis.__testMse.ranges = [[0, 40]];
                  globalThis.__testMse.failNextAppendWithQuota = true;
                  globalThis.__testMse.advanceTimeOnQuota = () => {
                    state.media.currentTime = 40;
                  };
                  return true;
                })()
                """);

            var append = await page.EvaluateExpressionAsync<AppendReceipt>(
                InjectionScriptBuilder.BuildAppendEncodedStream(
                    Segment(
                        generation,
                        sequence: 2,
                        EncodedWallpaperSegmentKind.Media,
                        isKeyFrame: false,
                        new byte[] { 3 })));
            var state = await ReadStateAsync(page);

            Assert.True(append.Appended);
            Assert.Equal(3, state.AppendCount);
            Assert.Equal(1, state.RemoveCount);
            Assert.Equal(1, state.QuotaFailureCount);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task HostPauseFreezesTheOwnedVideoAndResumeRestartsPlayback()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallDeterministicMediaSourceAsync(page);
            const long generation = 903;
            await PublishAsync(page, generation);
            var before = await ReadStateAsync(page);

            var paused = await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildSetEncodedStreamPaused(generation, paused: true));
            var whilePaused = await ReadStateAsync(page);
            var resumed = await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildSetEncodedStreamPaused(generation, paused: false));
            var after = await ReadStateAsync(page);

            Assert.True(paused);
            Assert.True(resumed);
            Assert.Equal(before.PauseCount + 1, whilePaused.PauseCount);
            Assert.True(whilePaused.HostPaused);
            Assert.Equal(whilePaused.PlayCount + 1, after.PlayCount);
            Assert.False(after.HostPaused);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task PrerollShowsTheFirstFrameAndStartsAsSoonAsContiguousVideoIsReady()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallPrerollClockAsync(page);
            const long generation = 907;
            await page.EvaluateExpressionAsync("__testMse.ranges = [[0, 0.3]]");
            await PublishAsync(page, generation);

            var published = await ReadStateAsync(page);
            Assert.Equal(generation, published.ActiveGeneration);
            Assert.Equal(0, published.PlayCount);
            Assert.False(await page.EvaluateExpressionAsync<bool>("document.querySelector('video').autoplay"));

            await page.EvaluateExpressionAsync("__testMse.ranges = [[0, 0.9], [2, 4]]");
            await page.EvaluateExpressionAsync<AppendReceipt>(
                InjectionScriptBuilder.BuildAppendEncodedStream(
                    Segment(generation, 2, EncodedWallpaperSegmentKind.Media, false, new byte[] { 3 })));
            Assert.Equal(0, (await ReadStateAsync(page)).PlayCount);

            await page.EvaluateExpressionAsync("__testMse.ranges = [[0, 1.5]]");
            await page.EvaluateExpressionAsync<AppendReceipt>(
                InjectionScriptBuilder.BuildAppendEncodedStream(
                    Segment(generation, 3, EncodedWallpaperSegmentKind.Media, true, new byte[] { 4 })));
            Assert.Equal(1, (await ReadStateAsync(page)).PlayCount);
            Assert.Equal(0, await page.EvaluateExpressionAsync<int>("__testMse.timeouts.size"));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task PrerollHasABoundedWaitAndDoesNotReplayOnLaterAppends()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallPrerollClockAsync(page);
            const long generation = 908;
            await page.EvaluateExpressionAsync("__testMse.ranges = [[0, 0.4]]");
            await PublishAsync(page, generation);
            Assert.Equal(0, (await ReadStateAsync(page)).PlayCount);
            await page.EvaluateExpressionAsync("__testMse.advance(850)");
            Assert.Equal(1, (await ReadStateAsync(page)).PlayCount);

            await page.EvaluateExpressionAsync("__testMse.ranges = [[0, 3]]");
            await page.EvaluateExpressionAsync<AppendReceipt>(
                InjectionScriptBuilder.BuildAppendEncodedStream(
                    Segment(generation, 2, EncodedWallpaperSegmentKind.Media, true, new byte[] { 3 })));
            Assert.Equal(1, (await ReadStateAsync(page)).PlayCount);
            await PublishAsync(page, generation + 1);
            Assert.Equal(2, (await ReadStateAsync(page)).PlayCount);
            Assert.Equal(0, await page.EvaluateExpressionAsync<int>("__testMse.timeouts.size"));
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task PrerollIsCancelledByPauseAndCleanup()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallPrerollClockAsync(page);
            const long generation = 909;
            await page.EvaluateExpressionAsync("__testMse.ranges = [[0, 0.5]]");
            await PublishAsync(page, generation);
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildSetEncodedStreamPaused(generation, paused: true)));
            Assert.Equal(0, await page.EvaluateExpressionAsync<int>("__testMse.timeouts.size"));
            await page.EvaluateExpressionAsync("__testMse.advance(2000)");
            Assert.Equal(0, (await ReadStateAsync(page)).PlayCount);
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildSetEncodedStreamPaused(generation, paused: false)));
            Assert.Equal(1, (await ReadStateAsync(page)).PlayCount);

            await PublishAsync(page, generation + 1);
            Assert.Equal(1, await page.EvaluateExpressionAsync<int>("__testMse.timeouts.size"));
            Assert.True(await page.EvaluateExpressionAsync<bool>(
                InjectionScriptBuilder.BuildCleanupEncodedStream(generation + 1)));
            Assert.Equal(0, await page.EvaluateExpressionAsync<int>("__testMse.timeouts.size"));
            await page.EvaluateExpressionAsync("__testMse.advance(2000)");
            Assert.Equal(1, (await ReadStateAsync(page)).PlayCount);
        });
    }

    [BrowserContractFact]
    [Trait("Category", "BrowserContract")]
    public async Task PrerollReleasesOnHideWithoutWaitingForAThrottledTimer()
    {
        await EdgeBrowserContractHarness.WithPageAsync(async page =>
        {
            await InstallPrerollClockAsync(page);
            const long generation = 911;
            await page.EvaluateExpressionAsync("__testMse.ranges = [[0, 0.3]]");
            await PublishAsync(page, generation);
            Assert.Equal(0, (await ReadStateAsync(page)).PlayCount);

            await page.EvaluateExpressionAsync(
                """
                Object.defineProperty(document, "hidden", { value: true, configurable: true });
                document.dispatchEvent(new Event("visibilitychange"));
                """);
            Assert.Equal(1, (await ReadStateAsync(page)).PlayCount);
            Assert.Equal(0, await page.EvaluateExpressionAsync<int>("__testMse.timeouts.size"));
            await page.EvaluateExpressionAsync("__testMse.advance(2000)");
            Assert.Equal(1, (await ReadStateAsync(page)).PlayCount);
        });
    }

    private static async Task PublishDrawableStreamAsync(IPage page, long generation)
    {
        await InstallDeterministicMediaSourceAsync(page);
        await page.EvaluateExpressionAsync("""
            (() => {
              Object.defineProperty(document, "hidden", { value: false, configurable: true });
              __testMse.decoded = true;
              Object.defineProperties(HTMLVideoElement.prototype, {
                currentSrc: { get() { return this.src; } },
                readyState: { get() { return __testMse.decoded ? 2 : 1; } },
                videoWidth: { value: 2560 }, videoHeight: { value: 1440 },
                seeking: { value: false }, error: { value: null }
              });
              CanvasRenderingContext2D.prototype.drawImage = function (source) {
                if (source !== document.querySelector("video") || __testMse.failDraw) throw new Error("No frame");
                this.fillRect(0, 0, this.canvas.width, this.canvas.height);
              };
              let now = Date.now(), id = 0;
              const intervals = __testMse.intervals = new Map();
              Date.now = () => now;
              globalThis.setInterval = callback => { intervals.set(++id, callback); return id; };
              globalThis.clearInterval = key => intervals.delete(key);
              __testMse.advanceLease = ms => {
                now += ms;
                for (const tick of [...intervals.values()]) tick();
              };
            })()
            """);
        await PublishAsync(page, generation);
        await page.EvaluateExpressionAsync($$"""
            __testMse.old = globalThis["{{InjectionScriptBuilder.StateProperty}}"];
            __testMse.source = __testMse.old.mediaSource;
            void 0;
            """);
    }

    private static async Task InstallPrerollClockAsync(IPage page)
    {
        await InstallDeterministicMediaSourceAsync(page);
        await page.EvaluateExpressionAsync(
            """
            (() => {
              let id = 0;
              const timers = __testMse.timeouts = new Map();
              globalThis.setTimeout = (callback, delay) => {
                timers.set(++id, { callback, delay });
                return id;
              };
              globalThis.clearTimeout = key => timers.delete(key);
              __testMse.advance = ms => {
                for (const [key, task] of [...timers]) {
                  task.delay -= ms;
                  if (task.delay <= 0 && timers.delete(key)) task.callback();
                }
              };
            })()
            """);
    }

    private static async Task PublishAsync(IPage page, long generation)
    {
        await page.EvaluateExpressionAsync<PrepareReceipt>(
            InjectionScriptBuilder.BuildPrepareEncodedStream(
                Options(generation),
                Descriptor(generation)));
        await AppendStartupAsync(page, generation);
    }

    private static async Task AppendStartupAsync(IPage page, long generation)
    {
        await page.EvaluateExpressionAsync<AppendReceipt>(
            InjectionScriptBuilder.BuildAppendEncodedStream(
                Segment(
                    generation,
                    sequence: 0,
                    EncodedWallpaperSegmentKind.Initialization,
                    isKeyFrame: false,
                    new byte[] { 1 })));
        await page.EvaluateExpressionAsync<AppendReceipt>(
            InjectionScriptBuilder.BuildAppendEncodedStream(
                Segment(
                    generation,
                    sequence: 1,
                    EncodedWallpaperSegmentKind.Media,
                    isKeyFrame: true,
                    new byte[] { 2 })));
    }

    private static Task<StreamState> ReadStateAsync(IPage page) =>
        page.EvaluateExpressionAsync<StreamState>(
            $$"""
            (() => {
              const active = globalThis[{{System.Text.Json.JsonSerializer.Serialize(InjectionScriptBuilder.StateProperty)}}];
              const pending = globalThis[{{System.Text.Json.JsonSerializer.Serialize(InjectionScriptBuilder.PendingStreamStateProperty)}}];
              return {
                rootPresent: Boolean(document.getElementById({{System.Text.Json.JsonSerializer.Serialize(InjectionScriptBuilder.RootElementId)}})),
                activeGeneration: active?.generation ?? null,
                pendingGeneration: pending?.generation ?? null,
                appendCount: globalThis.__testMse.appendCount,
                revocationCount: globalThis.__testMse.revocationCount,
                removeCount: globalThis.__testMse.removeCount,
                lastRemovedEnd: globalThis.__testMse.lastRemovedEnd,
                quotaFailureCount: globalThis.__testMse.quotaFailureCount,
                playCount: globalThis.__testMse.playCount,
                pauseCount: globalThis.__testMse.pauseCount,
                hostPaused: active?.hostPaused ?? false
              };
            })()
            """);

    private static Task<bool> AddOwnedDomResidualAsync(IPage page, long generation) =>
        page.EvaluateExpressionAsync<bool>(
            $$"""
            (() => {
              const residual = document.createElement("div");
              residual.id = "encoded-wallpaper-old-generation-residual";
              residual.dataset.codexWallpaperOwner = {{System.Text.Json.JsonSerializer.Serialize(InjectionScriptBuilder.Owner)}};
              residual.dataset.codexWallpaperGeneration = {{System.Text.Json.JsonSerializer.Serialize(generation.ToString(System.Globalization.CultureInfo.InvariantCulture))}};
              document.body.appendChild(residual);
              return true;
            })()
            """);

    private static Task<bool> RemoveOwnedDomResidualAsync(IPage page) =>
        page.EvaluateExpressionAsync<bool>(
            "document.getElementById('encoded-wallpaper-old-generation-residual')?.remove(); true");

    private static Task InstallDeterministicMediaSourceAsync(IPage page) =>
        page.SetContentAsync(
            """
            <!doctype html>
            <html><head></head><body><main id="native">Codex</main>
            <script>
              globalThis.matchMedia = query => ({
                matches: query === "(forced-colors: none)",
                media: query,
                onchange: null,
                addEventListener() {},
                removeEventListener() {},
                addListener() {},
                removeListener() {},
                dispatchEvent() { return true; }
              });
              globalThis.__testMse = {
                appendCount: 0,
                revocationCount: 0,
                urlCount: 0,
                failNextAppend: false,
                removeCount: 0,
                lastRemovedEnd: 0,
                ranges: [],
                failNextAppendWithQuota: false,
                quotaFailureCount: 0,
                advanceTimeOnQuota: null,
                playCount: 0,
                pauseCount: 0
              };
              class TestSourceBuffer extends EventTarget {
                constructor() { super(); this.updating = false; }
                get buffered() {
                  const ranges = globalThis.__testMse.ranges;
                  return {
                    length: ranges.length,
                    start: index => ranges[index][0],
                    end: index => ranges[index][1]
                  };
                }
                appendBuffer(bytes) {
                  if (globalThis.__testMse.failNextAppendWithQuota) {
                    globalThis.__testMse.failNextAppendWithQuota = false;
                    globalThis.__testMse.quotaFailureCount += 1;
                    globalThis.__testMse.advanceTimeOnQuota?.();
                    throw new DOMException("synthetic quota pressure", "QuotaExceededError");
                  }
                  if (globalThis.__testMse.failNextAppend) {
                    globalThis.__testMse.failNextAppend = false;
                    throw new DOMException("synthetic append failure", "InvalidStateError");
                  }
                  this.updating = true;
                  globalThis.__testMse.appendCount += 1;
                  queueMicrotask(() => {
                    this.updating = false;
                    this.dispatchEvent(new Event("updateend"));
                  });
                }
                remove(start, end) {
                  this.updating = true;
                  globalThis.__testMse.removeCount += 1;
                  globalThis.__testMse.lastRemovedEnd = end;
                  globalThis.__testMse.ranges = globalThis.__testMse.ranges
                    .map(range => range[1] <= end ? null : [Math.max(range[0], end), range[1]])
                    .filter(Boolean);
                  queueMicrotask(() => {
                    this.updating = false;
                    this.dispatchEvent(new Event("updateend"));
                  });
                }
                abort() {
                  this.updating = false;
                  this.dispatchEvent(new Event("abort"));
                }
              }
              class TestMediaSource extends EventTarget {
                static isTypeSupported(mimeType) { return mimeType.startsWith("video/mp4"); }
                constructor() {
                  super();
                  this.readyState = "closed";
                  queueMicrotask(() => {
                    this.readyState = "open";
                    this.dispatchEvent(new Event("sourceopen"));
                  });
                }
                addSourceBuffer() {
                  this.sourceBuffer = new TestSourceBuffer();
                  return this.sourceBuffer;
                }
                endOfStream() { this.readyState = "ended"; }
              }
              globalThis.MediaSource = TestMediaSource;
              URL.createObjectURL = () =>
                "blob:test-" + (++globalThis.__testMse.urlCount);
              URL.revokeObjectURL = () => { globalThis.__testMse.revocationCount += 1; };
              HTMLMediaElement.prototype.play = () => {
                globalThis.__testMse.playCount += 1;
                return Promise.resolve();
              };
              HTMLMediaElement.prototype.pause = () => {
                globalThis.__testMse.pauseCount += 1;
              };
              HTMLMediaElement.prototype.load = () => {};
            </script></body></html>
            """);

    private static DynamicWallpaperInjectionOptions Options(long generation) =>
        new(
            generation,
            WallpaperObjectFit.Cover,
            mediaOpacity: 0.8,
            glass: new GlassEffectOptions(),
            composition: new WallpaperCompositionOptions());

    private static EncodedWallpaperStreamDescriptor Descriptor(long generation) =>
        new(
            generation,
            "video/mp4; codecs=\"avc1.640028\"",
            width: 1920,
            height: 1080,
            frameRate: 30);

    private static EncodedWallpaperSegment Segment(
        long generation,
        long sequence,
        EncodedWallpaperSegmentKind kind,
        bool isKeyFrame,
        ReadOnlyMemory<byte> payload) =>
        new(generation, sequence, kind, isKeyFrame, payload);

    private sealed record PrepareReceipt(bool Prepared, string Reason, long Generation);

    private sealed record AppendReceipt(
        bool Appended,
        bool Published,
        string Reason,
        long Sequence);

    private sealed record StreamState(
        bool RootPresent,
        long? ActiveGeneration,
        long? PendingGeneration,
        int AppendCount,
        int RevocationCount,
        int RemoveCount,
        double LastRemovedEnd,
        int QuotaFailureCount,
        int PlayCount,
        int PauseCount,
        bool HostPaused);
}
