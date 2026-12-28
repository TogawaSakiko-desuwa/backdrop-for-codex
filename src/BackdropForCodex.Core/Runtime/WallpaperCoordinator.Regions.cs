using System.Threading.Channels;
using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.Core.Runtime;

public sealed partial class WallpaperCoordinator
{
    private static readonly TimeSpan RegionChangeTimeout = TimeSpan.FromSeconds(30);
    private volatile RegionRun? _regionRun;
    private int _pendingStops;

    // Request is updated only under the coordinator gate. Disconnect and Restore
    // may interrupt a pending switch without acquiring that gate first.
    private sealed class RegionRun(long generation, RuntimeActivationRequest request)
    {
        private volatile bool _targetLost;
        private CancellationTokenSource? _interrupt;

        public long Generation { get; } = generation;
        public RuntimeActivationRequest Request { get; set; } = request;
        public Channel<SemanticRegion> Changes { get; } = Channel.CreateBounded<SemanticRegion>(
            new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                AllowSynchronousContinuations = false,
            });
        public bool TargetLost => _targetLost;

        public void SetInterrupt(CancellationTokenSource? interrupt) => Volatile.Write(ref _interrupt, interrupt);

        public void Interrupt(bool targetLost = false)
        {
            if (targetLost)
            {
                _targetLost = true;
            }

            try
            {
                Volatile.Read(ref _interrupt)?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The switch completed and released its source while we were entering.
            }
        }
    }

    // Restore and shutdown must not queue behind a slow decoder or media provider.
    // Only the background worker is interruptible here. A foreground activation has
    // its own cancellation and cleanup contract with the workspace.
    private async Task EnterStopAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _pendingStops);
        try
        {
            _regionRun?.Interrupt();
            await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _pendingStops);
        }
    }

    private void StopRegionSwitching()
    {
        _regionRun?.Changes.Writer.TryComplete();
        _regionRun = null;
    }

    private async Task<RuntimeActivationResult> StartRegionSwitchingAsync(ActivationAttemptContext attempt)
    {
        if (_injectionSession is not IRegionWallpaperSession session)
        {
            throw new WallpaperInjectionException("Page observation is unavailable.");
        }

        var request = attempt.Request;
        _injectionMonitor.BeginAttempt();
        Publish(WallpaperRuntimePhase.Validating, "Validating the Codex package.", request.Revision);
        var (_, security) = LocateVerifiedPackage();
        var identity = security.Identity!;
        attempt.SetIdentity(identity);
        await ValidateOwnedProcessAsync(attempt).ConfigureAwait(false);
        await EnsureEndpointAsync(attempt).ConfigureAwait(false);
        var endpoint = _endpoint ?? throw new WallpaperInjectionException("No verified region target.");

        // A change of Global must not restart a decoder or clear an independent
        // page. Only the fallback in the observer's active snapshot changes.
        if (attempt.RequiredEndpoint is not null && _regionRun is not null &&
            Surface.Region is { MediaUnavailable: false, Applied: SemanticRegion.Home or SemanticRegion.Conversation } &&
            !session.RequiresSurfaceRefresh)
        {
            attempt.CallerCancellation.ThrowIfCancellationRequested();
            _injectionMonitor.ResumeActiveObservation();
            if (TryPromoteRegionSnapshot(request, Surface) is { } promoted)
            {
                return promoted;
            }

            _injectionMonitor.BeginAttempt();
        }

        // A playlist switch within a live observation can transfer the old frame
        // on the same verified page. A fresh activation still starts from scratch.
        if (session.CanTransition && attempt.RequiredEndpoint is not null &&
            _regionRun is { TargetLost: false } active && Surface.Generation == active.Generation &&
            _injectionMonitor.IsActiveGeneration(active.Generation) && !session.RequiresSurfaceRefresh &&
            Surface.Region is { Applied: SemanticRegion.Global, MediaUnavailable: false } previous)
        {
            _injectionMonitor.ResumeActiveObservation();
            attempt.SetGeneration(active.Generation);
            attempt.MarkRuntimeMutationStarted();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(attempt.CallerCancellation);
            timeout.CancelAfter(RegionChangeTimeout);
            var next = await SelectRegionSurfaceAsync(attempt, session, previous.Observed, timeout.Token)
                .ConfigureAwait(false);
            active.Request = request;
            Volatile.Write(ref _activeSnapshot, request.SettingsSnapshot);
            PublishRegionSurface(next, request.Revision);
            return next.Kind == WallpaperRuntimeSurfaceKind.MediaActive
                ? RuntimeActivationResult.MediaActive(request.Revision, request.SettingsSnapshot, next)
                : RuntimeActivationResult.Official(request.Revision, request.SettingsSnapshot, next);
        }

        var generation = checked(++_generation);
        attempt.SetGeneration(generation);
        attempt.MarkRuntimeMutationStarted();
        if (_regionRun is not null || _injectionSession.IsActive || _playbackPool.ActiveLease is not null)
        {
            await StopInjectedContentAndMediaAsync(CancellationToken.None).ConfigureAwait(false);
            _endpoint = endpoint;
        }

        _injectionMonitor.BeginCapabilityObservation(generation);
        _injectionMonitor.CaptureSecurity(CodexSecurityResult.InProgress(
            CodexSecurityStage.TargetValidation, "Validating the unique Codex work page.", identity));
        Publish(WallpaperRuntimePhase.Applying, "Selecting the page background.", request.Revision);
        var run = new RegionRun(generation, request);
        _regionRun = run;
        var initial = await session.StartObservingAsync(
            endpoint, generation, region => run.Changes.Writer.TryWrite(region), attempt.CallerCancellation)
            .ConfigureAwait(false);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(attempt.CallerCancellation);
        deadline.CancelAfter(RegionChangeTimeout);
        var surface = await SelectRegionSurfaceAsync(attempt, session, initial, deadline.Token).ConfigureAwait(false);
        _injectionMonitor.CaptureSecurity(CodexSecurityResult.Verified(
            identity, CodexSecurityStage.TargetValidation, "The unique Codex work page passed validation."));
        _injectionMonitor.MarkActive(generation);
        Volatile.Write(ref _activeSnapshot, request.SettingsSnapshot);
        PublishRegionSurface(surface, request.Revision);
        _ = RunRegionChangesAsync(run, session);
        return surface.Kind == WallpaperRuntimeSurfaceKind.MediaActive
            ? RuntimeActivationResult.MediaActive(request.Revision, request.SettingsSnapshot, surface)
            : RuntimeActivationResult.Official(request.Revision, request.SettingsSnapshot, surface);
    }

    private RuntimeActivationResult? TryPromoteRegionSnapshot(
        RuntimeActivationRequest request, WallpaperRuntimeSurface surface)
    {
        // A manual reapply must be able to recover missing media or a degraded contract.
        if (_regionRun is not { TargetLost: false } run || !IsActive ||
            !Capabilities.Regions.IsAvailable || !_injectionMonitor.IsActiveGeneration(run.Generation) ||
            surface.Generation != run.Generation || surface.Region is not { MediaUnavailable: false } ||
            surface.PlaybackOwnership != _activePlaybackOwnership || !surface.MatchesSnapshot(request.SettingsSnapshot))
        {
            return null;
        }

        run.Request = request;
        _activeRevision = request.Revision;
        Volatile.Write(ref _activeSnapshot, request.SettingsSnapshot);
        PublishRegionSurface(surface, request.Revision);
        return surface.Kind == WallpaperRuntimeSurfaceKind.MediaActive
            ? RuntimeActivationResult.MediaActive(request.Revision, request.SettingsSnapshot, surface)
            : RuntimeActivationResult.Official(request.Revision, request.SettingsSnapshot, surface);
    }

    // A channel belongs to one verified generation. Never queue file paths or snapshots
    // from the editor. Drain after obtaining the same gate that orders Apply and Restore.
    private async Task RunRegionChangesAsync(RegionRun run, IRegionWallpaperSession session)
    {
        var changes = run.Changes.Reader;
        while (await changes.WaitToReadAsync().ConfigureAwait(false))
        {
            await _operationGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_regionRun != run || Volatile.Read(ref _disposed) != 0 ||
                    !_injectionMonitor.IsActiveGeneration(run.Generation))
                {
                    return;
                }

                using var interrupt = new CancellationTokenSource();
                run.SetInterrupt(interrupt);
                if (run.TargetLost)
                {
                    return;
                }

                if (Volatile.Read(ref _pendingStops) != 0 ||
                    !changes.TryRead(out var observed) ||
                    (Surface.Region?.Observed == observed && !session.RequiresSurfaceRefresh))
                {
                    continue;
                }

                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(interrupt.Token);
                deadline.CancelAfter(RegionChangeTimeout);
                var request = run.Request;
                var attempt = new ActivationAttemptContext(request, Surface, ActiveSnapshot, deadline.Token);
                attempt.SetGeneration(run.Generation);
                attempt.MarkRuntimeMutationStarted();
                try
                {
                    await ReleaseRetainedAttemptCleanupAsync().ConfigureAwait(false);
                    var surface = await SelectRegionSurfaceAsync(attempt, session, observed, deadline.Token)
                        .ConfigureAwait(false);
                    interrupt.Token.ThrowIfCancellationRequested();
                    PublishRegionSurface(surface, request.Revision);
                }
                catch (OperationCanceledException exception) when (interrupt.IsCancellationRequested && !run.TargetLost)
                {
                    _ = await CompleteTerminatedActivationAsync(attempt, exception, ActivationTerminationKind.Canceled)
                        .ConfigureAwait(false);
                    return;
                }
                catch (Exception exception)
                {
                    if ((run.TargetLost || exception is WallpaperInjectionException) &&
                        _injectionMonitor.Compatibility.Security.Identity is { } identity)
                    {
                        _injectionMonitor.CaptureSecurity(CodexSecurityResult.Rejected(
                            CodexSecurityStage.TargetValidation, CodexSecurityFailureCode.TargetRevalidationFailed,
                            "The region target failed revalidation.", identity));
                    }

                    _ = await CompleteTerminatedActivationAsync(attempt, exception, ActivationTerminationKind.Failed)
                        .ConfigureAwait(false);
                    return;
                }
            }
            finally
            {
                run.SetInterrupt(null);
                _operationGate.Release();
            }
        }
    }

    private void PublishRegionSurface(WallpaperRuntimeSurface surface, long revision)
    {
        Volatile.Write(ref _surface, surface);
        Publish(_paused ? WallpaperRuntimePhase.Paused : WallpaperRuntimePhase.Active,
            "The page background is active.", revision);
    }

    private async Task<WallpaperRuntimeSurface> SelectRegionSurfaceAsync(
        ActivationAttemptContext attempt,
        IRegionWallpaperSession session,
        SemanticRegion observed,
        CancellationToken cancellationToken)
    {
        var settings = attempt.Request.SettingsSnapshot;
        var generation = attempt.Generation!.Value;
        var unavailable = session.RequiresSurfaceRefresh &&
            Surface.Region is { MediaUnavailable: true } previousRegion && previousRegion.Observed == observed;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selection = RegionWallpaperPlan.Resolve(settings, unavailable ? SemanticRegion.Global : observed,
                observing: true);
            var state = new RegionPlaybackState(observed, selection.Applied, unavailable);

            // Sharing one pinned file across profiles retains the decoder when the
            // presentation options match. Only a confirmed decoder error can fall back.
            var failedRefresh = false;
            if (_playbackPool.ActiveLease is DirectMediaActiveWallpaperLease active &&
                active.Generation == generation && selection.Media?.MediaId == active.MediaLease.Reference.MediaId &&
                _activePlaybackOwnership is { } ownership)
            {
                var current = await TryApplyRegionMediaAsync(session, observed,
                    CreateInjectionOptions(generation, active.MediaLease, selection.Profile, settings.AutomaticReadability), cancellationToken)
                    .ConfigureAwait(false);
                if (current == observed)
                {
                    return WallpaperRuntimeSurface.Observing(generation, state, selection.Media.MediaId, ownership);
                }

                if (current.HasValue)
                {
                    observed = current.Value;
                    unavailable = false;
                    continue;
                }

                failedRefresh = true;
            }

            if (_activePlaybackOwnership is not null || selection.Media is null)
            {
                var current = selection.Media is not null && session.CanTransition && !failedRefresh
                    ? await session.FreezeSurfaceAsync(generation, observed, cancellationToken).ConfigureAwait(false)
                    : await session.ClearSurfaceAsync(generation, observed, cancellationToken).ConfigureAwait(false);
                if (current != observed)
                {
                    observed = current;
                    unavailable = false;
                    continue;
                }

                if (_activePlaybackOwnership is { } previous &&
                    !await _playbackPool.ReleaseOwnedAsync(previous, CancellationToken.None).ConfigureAwait(false))
                {
                    throw new InvalidOperationException("The regional playback slot lost its owner.");
                }

                _activePlaybackOwnership = null;
                _paused = false;
                if (selection.Media is null)
                {
                    return WallpaperRuntimeSurface.Observing(generation, state, null, null);
                }
            }

            if (!failedRefresh &&
                await TryAcquireRegionMediaAsync(attempt, selection.Media, cancellationToken).ConfigureAwait(false))
            {
                var options = CreateInjectionOptions(generation, attempt.RequirePendingLease(), selection.Profile, settings.AutomaticReadability);
                var current = await TryApplyRegionMediaAsync(session, observed, options, cancellationToken)
                    .ConfigureAwait(false);

                if (current == observed)
                {
                    var token = await TransferPlaybackOwnershipAsync(attempt, attempt.PromotePendingDirectLease(generation))
                        .ConfigureAwait(false);
                    _paused = false;
                    return WallpaperRuntimeSurface.Observing(generation, state, selection.Media.MediaId, token);
                }

                if (await attempt.TryDisposePendingLeaseAsync().ConfigureAwait(false) is { } failure)
                {
                    throw new InvalidOperationException("The regional media lease could not be released.", failure);
                }

                if (current.HasValue)
                {
                    observed = current.Value;
                    unavailable = false;
                    continue;
                }
            }

            // An explicit empty profile stops above. Only unavailable media retries, once
            // through Global. A failed Global always clears the surface and keeps observing.
            unavailable = true;
            if (selection.Applied == SemanticRegion.Global ||
                selection.Media.MediaId == settings.ResolveProfile(SemanticRegion.Global).MediaId)
            {
                var current = failedRefresh
                    ? observed
                    : await session.ClearSurfaceAsync(generation, observed, cancellationToken).ConfigureAwait(false);
                if (current == observed)
                {
                    return WallpaperRuntimeSurface.Observing(generation,
                        new RegionPlaybackState(observed, SemanticRegion.Global, MediaUnavailable: true), null, null);
                }

                observed = current;
                unavailable = false;
            }
        }
    }

    private static async Task<SemanticRegion?> TryApplyRegionMediaAsync(
        IRegionWallpaperSession session,
        SemanticRegion observed,
        WallpaperInjectionOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            return await session.ApplySurfaceAsync(observed, options, cancellationToken).ConfigureAwait(false);
        }
        catch (WallpaperMediaLoadException)
        {
            return null;
        }
    }

    private async Task<bool> TryAcquireRegionMediaAsync(
        ActivationAttemptContext attempt,
        MediaReference media,
        CancellationToken cancellationToken)
    {
        try
        {
            var resolution = await ResolveActivationSourceAsync(attempt, media, cancellationToken).ConfigureAwait(false);
            if (attempt.RequiredEndpoint is not null && !IsSameDirectSource(media, resolution))
            {
                throw new WallpaperSourceCapabilityException("The selected regional media changed after Apply.");
            }

            if (attempt.PendingLease is not null)
            {
                return true;
            }

            if (resolution.Descriptor.DeliveryKind != WallpaperDeliveryKind.DirectMedia)
            {
                return false;
            }

            var lease = await _sourceRegistry.GetRequiredDirectMediaProvider(resolution)
                .AcquireDirectMediaLeaseAsync(resolution.CanonicalReference, cancellationToken).ConfigureAwait(false);
            attempt.AcceptPendingLease(lease);
            var acquired = new WallpaperSourceResolution(lease.Reference, resolution.Descriptor, lease.Metadata);
            if (acquired.CanonicalReference.MediaId != media.MediaId)
            {
                throw new WallpaperSourceCapabilityException("The regional media identity changed.");
            }

            return true;
        }
        catch (Exception exception) when (attempt.PendingLease is null && RegionWallpaperPlan.IsUnavailable(exception))
        {
            return false;
        }
    }
}
