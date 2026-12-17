using System.Diagnostics;
using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Dynamic;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;
using static BackdropForCodex.Core.Tests.Infrastructure.EdgeBrowserContractHarness;

namespace BackdropForCodex.Core.Tests.Dynamic;

public sealed partial class WindowsGraphicsCaptureMediaFoundationMachineTests
{
    [RealDynamicWallpaperFact]
    [Trait("Category", "RealDynamicWallpaper")]
    public async Task SuspendedBrowserStopsCaptureAndWakesOnANewKeyFrame()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        await WithPageAndWebSocketEndpointAsync(async (page, browserUri) =>
        {
            await page.SetContentAsync(
                """
                <!doctype html>
                <html><head><title>Codex</title></head>
                <body><div id="root"><main data-app-shell-main-surface="default">
                  <header data-app-shell-application-menu-bar data-app-shell-header-edge-scroll></header>
                  <div data-app-shell-main-content-layout data-app-shell-right-panel-full-width></div>
                </main></div></body></html>
                """);
            var target = await DescribeTargetAsync(page);
            var endpoint = Endpoint(page.Browser, browserUri, (target, CdpTargetClassification.CodexPage));
            var renderer = new SuspendableTestRenderer();
            await using var factory = new DynamicWallpaperActivationFactory(
                renderer,
                new WindowsGraphicsCaptureFactory(),
                new MediaFoundationFragmentedMp4EncoderFactory(),
                new PuppeteerDynamicWallpaperPageSessionFactory());
            await using var project = new SyntheticProject();
            var profile = WallpaperProfile.CreateDefault() with { PerformancePolicy = PerformancePolicy.PreferEfficiency };
            var request = new DynamicWallpaperActivationRequest(102, endpoint, project.Resolution, profile);
            await using var lease = (await factory.ActivateAsync(request, project, token)).Lease;
            var health = Assert.IsAssignableFrom<IActiveWallpaperHealthSource>(lease);

            async Task WaitForPlaybackAsync(long afterSequence)
            {
                while (!await page.EvaluateFunctionAsync<bool>(
                    """
                    (after) => {
                      const s = globalThis.__codexWallpaperOwnedState_v1;
                      return s?.lastSequence > after && !s.hostPaused && !s.media.paused &&
                             s.media.readyState >= 2 && s.media.currentTime > 0;
                    }
                    """, afterSequence))
                {
                    if (health.Completion.IsCompleted) await health.Completion;
                    await Task.Delay(100, token);
                }
            }

            await WaitForPlaybackAsync(1);
            var elapsed = Stopwatch.StartNew();
            await page.EvaluateExpressionAsync(
                """
                Object.defineProperty(document, 'hidden', { value: true, configurable: true });
                document.dispatchEvent(new Event('visibilitychange'));
                window.__codexWallpaperOwnedState_v1.media.pause();
                """);
            await renderer.Suspended.Task.WaitAsync(token);
            Assert.True(elapsed.Elapsed >= TimeSpan.FromSeconds(20));
            const string sequence = "window.__codexWallpaperOwnedState_v1.lastSequence";
            await Task.Delay(TimeSpan.FromSeconds(1), token);
            var idleSequence = await page.EvaluateExpressionAsync<long>(sequence);
            await Task.Delay(TimeSpan.FromSeconds(4), token);
            Assert.Equal(idleSequence, await page.EvaluateExpressionAsync<long>(sequence));
            Assert.False(await page.EvaluateExpressionAsync<bool>("window.__codexWallpaperOwnedState_v1.hostPaused"));
            Assert.True(await page.EvaluateExpressionAsync<bool>("window.__codexWallpaperOwnedState_v1.media.paused"));
            _output.WriteLine($"Stopped while hidden. Segment {idleSequence} remained unchanged for four seconds.");

            elapsed.Restart();
            var firstFrameMs = await page.EvaluateExpressionAsync<double>(
                """
                new Promise(resolve => {
                  const start = performance.now();
                  const video = window.__codexWallpaperOwnedState_v1.media;
                  video.requestVideoFrameCallback(() => {
                    video.requestVideoFrameCallback(() => resolve(performance.now() - start));
                  });
                  delete document.hidden;
                  document.dispatchEvent(new Event('visibilitychange'));
                })
                """);
            _output.WriteLine($"Buffered video moving after {firstFrameMs:F0}ms.");
            Assert.True(firstFrameMs < 1500);
            Assert.Equal(idleSequence, await page.EvaluateExpressionAsync<long>(sequence));
            await WaitForPlaybackAsync(idleSequence);
            var resumedAt = await page.EvaluateExpressionAsync<double>(
                "window.__codexWallpaperOwnedState_v1.media.currentTime");
            _output.WriteLine($"Resumed after {elapsed.Elapsed.TotalSeconds:F2}s at segment " +
                await page.EvaluateExpressionAsync<long>(sequence));
            await Task.Delay(TimeSpan.FromSeconds(2), token);
            Assert.True(await page.EvaluateExpressionAsync<double>(
                "window.__codexWallpaperOwnedState_v1.media.currentTime") > resumedAt + 0.5);
            Assert.Equal(2, renderer.Starts);
            Assert.False(health.Completion.IsCompleted);
        });
    }

    private sealed class SuspendableTestRenderer : IWallpaperEngineWindowRenderer
    {
        public WallpaperDeliveryCapabilities Capabilities => WallpaperDeliveryCapabilities.DynamicFrames;

        public TaskCompletionSource Suspended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Starts { get; private set; }

        public ValueTask<IWallpaperEngineWindowLease> StartAsync(
            IWallpaperEngineProjectLease projectLease,
            WallpaperEngineWindowOptions options,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IWallpaperEngineWindowLease>(new Window(this, options));
        }

        private SyntheticCaptureWindow Open(WallpaperEngineWindowOptions options)
        {
            Starts++;
            return new SyntheticCaptureWindow(options.Width, options.Height);
        }

        private sealed class Window(SuspendableTestRenderer owner, WallpaperEngineWindowOptions options)
            : IWallpaperEngineWindowLease
        {
            private SyntheticCaptureWindow? _window = owner.Open(options);

            public WallpaperEngineWindowCaptureTarget? CaptureTarget =>
                _window is null ? null : CreateCaptureTarget(_window.Handle);

            public ValueTask SetPausedAsync(bool paused, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (paused)
                {
                    _window?.Dispose();
                    _window = null;
                    owner.Suspended.TrySetResult();
                }
                else
                {
                    _window ??= owner.Open(options);
                }
                return ValueTask.CompletedTask;
            }

            public ValueTask DisposeAsync()
            {
                _window?.Dispose();
                _window = null;
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class SyntheticProject : IWallpaperEngineProjectLease
    {
        internal SyntheticProject()
        {
            var reference = new MediaReference
            {
                MediaId = Guid.CreateVersion7(),
                SourceKind = MediaSourceKind.WallpaperEngineWorkshopProject,
                SourceIdentifier = "123456789",
                LastKnownContentKind = WallpaperContentKind.Scene,
                LastKnownDisplayName = "Synthetic scene",
            };
            Resolution = new WallpaperSourceResolution(
                reference,
                new WallpaperSourceDescriptor(
                    reference.SourceKind,
                    reference.SourceIdentifier,
                    "Synthetic scene",
                    WallpaperContentKind.Scene,
                    WallpaperDeliveryKind.WallpaperEngineWindow,
                    WallpaperDeliveryCapabilities.DynamicFrames),
                directMediaMetadata: null);
        }

        public WallpaperSourceResolution Resolution { get; }

        public string LaunchPath => @"C:\Fixtures\scene.pkg";

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
