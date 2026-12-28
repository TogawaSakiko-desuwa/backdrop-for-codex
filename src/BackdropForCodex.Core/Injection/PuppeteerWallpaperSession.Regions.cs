using System.Diagnostics;
using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Settings;
using PuppeteerSharp;

namespace BackdropForCodex.Core.Injection;

/// <summary>
/// A verified session can observe while showing the official background. Each replacement
/// returns the latest observed region and does nothing if a newer page has taken its place.
/// </summary>
internal interface IRegionWallpaperSession
{
    bool RequiresSurfaceRefresh { get; }
    bool CanTransition { get; }

    Task<SemanticRegion> FreezeSurfaceAsync(
        long generation,
        SemanticRegion expected,
        CancellationToken cancellationToken);

    Task<SemanticRegion> StartObservingAsync(
        VerifiedCdpEndpoint endpoint,
        long generation,
        Action<SemanticRegion> changed,
        CancellationToken cancellationToken);

    Task<SemanticRegion> ApplySurfaceAsync(
        SemanticRegion expected,
        WallpaperInjectionOptions options,
        CancellationToken cancellationToken);

    Task<SemanticRegion> ClearSurfaceAsync(
        long generation,
        SemanticRegion expected,
        CancellationToken cancellationToken);
}

public sealed partial class PuppeteerWallpaperSession : IRegionWallpaperSession
{
    // Share the verified heartbeat instead of registering navigation hooks in the app.
    // No observer, timer or callback is left on an official-background page.
    private static readonly TimeSpan RegionSampleInterval = TimeSpan.FromMilliseconds(600);
    private RegionObservation? _observation;

    bool IRegionWallpaperSession.RequiresSurfaceRefresh => _observation?.RequiresSurfaceRefresh == true;
    bool IRegionWallpaperSession.CanTransition => _transition.Mode != WallpaperTransitionMode.Off;

    Task<SemanticRegion> IRegionWallpaperSession.FreezeSurfaceAsync(
        long generation,
        SemanticRegion expected,
        CancellationToken cancellationToken) =>
        ReplaceSurfaceAsync(generation, expected, null, cancellationToken, freeze: true);

    async Task<SemanticRegion> IRegionWallpaperSession.StartObservingAsync(
        VerifiedCdpEndpoint endpoint,
        long generation,
        Action<SemanticRegion> changed,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(generation);
        ArgumentNullException.ThrowIfNull(changed);
        var observation = new RegionObservation(generation, changed);
        await StartCoreAsync(endpoint, null, observation, cancellationToken).ConfigureAwait(false);
        return observation.Current;
    }

    Task<SemanticRegion> IRegionWallpaperSession.ApplySurfaceAsync(
        SemanticRegion expected,
        WallpaperInjectionOptions options,
        CancellationToken cancellationToken) =>
        ReplaceSurfaceAsync(options.Generation, expected, options, cancellationToken);

    Task<SemanticRegion> IRegionWallpaperSession.ClearSurfaceAsync(
        long generation,
        SemanticRegion expected,
        CancellationToken cancellationToken) =>
        ReplaceSurfaceAsync(generation, expected, null, cancellationToken);

    private async Task<SemanticRegion> ReplaceSurfaceAsync(
        long generation,
        SemanticRegion expected,
        WallpaperInjectionOptions? options,
        CancellationToken cancellationToken,
        bool freeze = false)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_observation is not { } observation || observation.Generation != generation || !IsActive)
            {
                throw new WallpaperInjectionException("The region observation is no longer active.");
            }

            // The reviewed target can reload between acquisition and publication. Wait
            // only for a verified loader. Ambiguity or loss of the target is terminal.
            var started = Stopwatch.GetTimestamp();
            var result = await ApplyToCurrentPagesAsync(cancellationToken, readinessOnly: true)
                .ConfigureAwait(false);
            while (result.AwaitingMain && Stopwatch.GetElapsedTime(started) < InitialPageReadinessGate.DefaultTimeout)
            {
                await Task.Delay(InitialPageReadinessGate.DefaultPollInterval, cancellationToken).ConfigureAwait(false);
                result = await ApplyToCurrentPagesAsync(cancellationToken, readinessOnly: true)
                    .ConfigureAwait(false);
            }

            if (result.IsAmbiguous)
            {
                throw new WallpaperTargetAmbiguityException("The Codex work-page target is ambiguous.");
            }

            if (result.AppliedCount != 1 || observation.Page is not { } page)
            {
                throw new WallpaperInjectionException("The region target could not be revalidated.");
            }

            if (observation.Current != expected)
            {
                return observation.Current;
            }

            if (options is not null && options == _options &&
                _pageRegistry.IsMutatedForGeneration(page, generation))
            {
                observation.MarkApplied(expected);
                return expected;
            }

            // Remove the old upload before releasing its pinned file or acquiring a new
            // playback token. A cleanup failure must not turn into a media fallback.
            var ownsSurface = _pageRegistry.IsMutatedForGeneration(page, generation) &&
                !_pageRegistry.TryGetPendingGeneration(page, out _);
            if (freeze && ownsSurface && _options is not null && !_paused &&
                await PuppeteerPageScriptExecutor.TryEvaluateAsync(
                    page, InjectionMediaScriptModule.BuildFreeze(generation), cancellationToken)
                    .ConfigureAwait(false))
            {
                // The media and its object URL are gone. Keep the bounded still under
                // registry ownership until the next install, explicit clear or watchdog.
                _options = null;
                observation.MarkApplied(expected);
                return expected;
            }

            var keepPaused = _paused && options is not null && options.LocalMediaPath == _options?.LocalMediaPath;
            var consumeStill = ownsSurface && options is not null && _options is null;
            _options = null;
            _paused = false;
            if (consumeStill)
            {
                _pageRegistry.RemoveMutation(page, out _);
            }
            else
            {
                await _pageRegistry.CleanupTrackedPageAsync(page, cancellationToken).ConfigureAwait(false);
            }

            if (_pageRegistry.TryGetPendingGeneration(page, out _))
            {
                throw new WallpaperInjectionException("The previous region could not be cleared.");
            }

            if (options is not null)
            {
                if (!await TryInstallMediaAsync(page, options, cancellationToken).ConfigureAwait(false))
                {
                    throw new WallpaperInjectionException("The regional wallpaper could not be installed safely.");
                }

                _pageRegistry.MarkMutated(page, generation);
                _options = options;
                if (keepPaused && !await PuppeteerPageScriptExecutor.TryEvaluateAsync(
                        page, InjectionScriptBuilder.BuildSetPaused(generation, paused: true), cancellationToken)
                    .ConfigureAwait(false))
                {
                    throw new WallpaperInjectionException("The regional pause state could not be restored.");
                }

                _paused = keepPaused;
            }

            observation.MarkApplied(expected);
            return expected;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private sealed class RegionObservation(long generation, Action<SemanticRegion> changed)
    {
        private volatile bool _refreshRequested;

        public long Generation { get; } = generation;
        public IPage? Page { get; private set; }
        public SemanticRegion Current { get; private set; }
        public SemanticRegion Applied { get; private set; }
        public bool RequiresSurfaceRefresh => _refreshRequested;

        public void RequestRefresh()
        {
            if (!_refreshRequested)
            {
                _refreshRequested = true;
                changed(Current);
            }
        }

        public void MarkApplied(SemanticRegion region)
        {
            Applied = region;
            _refreshRequested = false;
        }

        public void Sample(IPage page, SemanticRegion region)
        {
            var notify = Page is not null && Current != region;
            Page = page;
            Current = region;
            if (notify)
            {
                changed(region);
            }
        }
    }
}
