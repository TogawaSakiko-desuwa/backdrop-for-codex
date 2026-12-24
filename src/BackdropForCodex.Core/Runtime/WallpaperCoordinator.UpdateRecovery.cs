using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Dynamic;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.Core.Runtime;

internal sealed record InterruptedCodexSession(
    CdpEndpointCandidate Owner,
    Version PackageVersion,
    InterruptedPage? RetryPage = null,
    PlaybackOwnershipToken? PendingRelease = null,
    DynamicWallpaperResumeProfile? ResumeProfile = null);

internal sealed record InterruptedPage(Uri BrowserSocket, string TargetId);

internal interface IWallpaperSessionRecovery
{
    Task<RuntimeActivationResult?> TryResumeAsync(
        WallpaperRuntimeStatusChangedEventArgs interruption,
        SettingsV3 activeSettings,
        CancellationToken cancellationToken);
}

public sealed partial class WallpaperCoordinator
{
    private bool _sameSessionRetryUsed;

    private sealed record RecoveryAttachment(
        WallpaperRuntimeStatusChangedEventArgs Interruption,
        VerifiedCdpEndpoint Endpoint)
    {
        internal bool SamePage => Endpoint.Candidate == Interruption.InterruptedSession?.Owner;
    }

    private InterruptedCodexSession? CaptureInterruptedSession(Exception? streamFailure = null)
    {
        if (_paused || _endpoint is not { } endpoint || ActiveSnapshot is null ||
            Status.Phase != WallpaperRuntimePhase.Active)
        {
            return null;
        }

        var quality = _playbackPool.ActiveLease as IDynamicWallpaperQualityStatus;
        var canRetry = !_sameSessionRetryUsed || quality?.HasSustainedPlayback == true;
        var retry = canRetry && streamFailure is not null &&
            (DynamicWallpaperActivationFactory.IsRetryableStreamFailure(streamFailure) ||
             streamFailure is DynamicWallpaperPageSessionException { IsCleanupTimeout: true }) &&
            endpoint.InjectableTargets is [var page]
                ? new InterruptedPage(endpoint.BrowserWebSocketUri, page.Id)
                : null;
        return new(endpoint.Candidate, endpoint.Identity.PackageVersion, retry,
            ResumeProfile: retry is null ? null : quality?.GetResumeProfile(streamFailure!));
    }

    async Task<RuntimeActivationResult?> IWallpaperSessionRecovery.TryResumeAsync(
        WallpaperRuntimeStatusChangedEventArgs interruption,
        SettingsV3 activeSettings,
        CancellationToken cancellationToken)
    {
        if (interruption.InterruptedSession is not { } previous ||
            !activeSettings.AcceptedCdpRisk || !ReferenceEquals(Status, interruption) ||
            _processSource is not ICodexProcessExitVerifier verifier)
        {
            return null;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_options.DiscoveryTimeout);
        VerifiedCdpEndpoint? replacement;
        try
        {
            replacement = await WaitForVerifiedSessionAsync(previous, verifier, interruption, deadline.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            return null;
        }

        if (replacement is null || deadline.IsCancellationRequested ||
            (previous.PendingRelease is { } ownership &&
                !await ConfirmInterruptedReleaseAsync(interruption, ownership, cancellationToken).ConfigureAwait(false)))
        {
            return null;
        }

        var request = RuntimeActivationRequest.Create(interruption.Revision, activeSettings);
        return await ActivateCoreAsync(request, cancellationToken, new(interruption, replacement))
            .ConfigureAwait(false);
    }

    // The old owner must finish its own cleanup before any new media is acquired.
    // A timeout is never proof of cleanup. A second failure leaves the lease in
    // the playback pool for explicit Restore, and never starts a replacement.
    private async Task<bool> ConfirmInterruptedReleaseAsync(
        WallpaperRuntimeStatusChangedEventArgs interruption,
        PlaybackOwnershipToken ownership,
        CancellationToken token)
    {
        await _operationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(Status, interruption) || Surface.Error is not { } error ||
                _activePlaybackOwnership != ownership || _playbackPool.ActiveOwnership != ownership ||
                _injectionSession.IsActive || Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            try
            {
                await StopInjectedContentAndMediaAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return false;
            }

            Volatile.Write(ref _surface, CreateFaultedSurface(error));
            return _playbackPool.ActiveOwnership is null && _playbackPool.ActiveLease is null;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task<VerifiedCdpEndpoint?> WaitForVerifiedSessionAsync(
        InterruptedCodexSession previous,
        ICodexProcessExitVerifier verifier,
        WallpaperRuntimeStatusChangedEventArgs interruption,
        CancellationToken token)
    {
        // A transient stream fault gets one retry per sustained playback period
        // on the exact original page after cleanup.
        // Ordinary quit must never launch Codex. After exit only a newer package qualifies.
        var exited = verifier.HasExited(previous.Owner);
        if (!exited && previous.RetryPage is not null)
        {
            await Task.Delay(_options.DiscoveryInterval, token).ConfigureAwait(false);
        }

        while (ReferenceEquals(Status, interruption))
        {
            token.ThrowIfCancellationRequested();
            // The socket can close several seconds before the Windows process exits.
            exited = exited || verifier.HasExited(previous.Owner);
            if (!exited && previous.RetryPage is null)
            {
                await Task.Delay(_options.DiscoveryInterval, token).ConfigureAwait(false);
                continue;
            }

            var processes = await _processSource.GetProcessesAsync(token).ConfigureAwait(false);
            if (processes.Any(process => IsRecoveryCandidate(process, previous.Owner, exited)))
            {
                var package = _packageLocator.Locate();
                var security = CodexSecurityValidator.Validate(package.Descriptor, CodexRuntimeDescriptor.Current);
                if (!security.IsVerified || security.Identity is not { } identity ||
                    identity.PackageFamilyName != previous.Owner.PackageFamilyName ||
                    (exited ? identity.PackageVersion <= previous.PackageVersion :
                        identity.PackageVersion != previous.PackageVersion))
                {
                    return null;
                }

                var discovery = await _endpointDiscovery.DiscoverAsync(identity, token).ConfigureAwait(false);
                if (discovery.Endpoints.Count > 1 ||
                    (!exited && !discovery.Found && !discovery.Rejections.Any(probe =>
                        probe.Candidate == previous.Owner && probe.Rejection == CdpEndpointRejection.Unreachable)))
                {
                    return null;
                }

                if (discovery.Endpoints is [var endpoint])
                {
                    var owner = endpoint.Candidate;
                    if (endpoint.InjectableTargets is not [var target] ||
                        (exited && owner.StartTimeUtc <= previous.Owner.StartTimeUtc) ||
                        (!exited && (owner != previous.Owner ||
                            previous.RetryPage != new InterruptedPage(endpoint.BrowserWebSocketUri, target.Id))) ||
                        !processes.Any(process => IsReviewedCodexProcess(process, identity) &&
                            process.ProcessId == owner.ProcessId && process.StartTimeUtc == owner.StartTimeUtc))
                    {
                        return null;
                    }

                    return endpoint;
                }
            }

            await Task.Delay(_options.DiscoveryInterval, token).ConfigureAwait(false);
        }

        return null;
    }

    private static bool IsRecoveryCandidate(
        CodexProcessSnapshot process, CdpEndpointCandidate previous, bool exited) =>
        process.SessionId == previous.SessionId && process.PackageFamilyName == previous.PackageFamilyName &&
        (exited
            ? process.PackageFullName != previous.PackageFullName && process.StartTimeUtc > previous.StartTimeUtc
            : process.ProcessId == previous.ProcessId && process.StartTimeUtc == previous.StartTimeUtc &&
                process.PackageFullName == previous.PackageFullName);

    private static bool MatchesRecoveryEndpoint(VerifiedCdpEndpoint expected, VerifiedCdpEndpoint current) =>
        expected.Candidate == current.Candidate &&
        expected.BrowserWebSocketUri == current.BrowserWebSocketUri &&
        expected.InjectableTargets is [var previous] && current.InjectableTargets is [var next] &&
        previous.Id == next.Id;
}
