using PuppeteerSharp;
using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.Core.Injection;

/// <summary>
/// Controls the generation-scoped lifetime of a wallpaper installed into an already verified
/// Codex page. A session owns only its injected resources and CDP connection; stopping or
/// disposing it never closes the Codex-owned browser.
/// </summary>
public interface IWallpaperInjectionSession : IAsyncDisposable
{
    /// <summary>
    /// Gets whether an applied generation is connected and being maintained by its heartbeat.
    /// </summary>
    bool IsActive { get; }

    /// <summary>
    /// Gets the current or retained generation identity. A nonzero value may survive a fault or a
    /// same-generation transport failure for health correlation and fail-closed compatibility.
    /// </summary>
    long Generation { get; }

    /// <summary>
    /// Applies <paramref name="options"/> to the sole eligible work page exposed by
    /// <paramref name="endpoint"/>. Reapplying the same generation preserves its fail-closed
    /// compatibility decisions; a new generation establishes a new ownership boundary.
    /// </summary>
    Task ApplyAsync(
        VerifiedCdpEndpoint endpoint,
        WallpaperInjectionOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates host pause intent for the active generation. The operation fails when no owned,
    /// active page accepts the generation-scoped update.
    /// </summary>
    Task SetPausedAsync(bool paused, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes session-owned page resources, stops lease maintenance, and disconnects the CDP
    /// controller. Cleanup is idempotent and completes before cancellation is observed.
    /// </summary>
    Task StopAsync(CancellationToken cancellationToken = default);
}

public sealed class WallpaperInjectionHealthFaultedEventArgs : EventArgs
{
    public WallpaperInjectionHealthFaultedEventArgs(long generation, string detail)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(generation);
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);
        Generation = generation;
        Detail = detail;
    }

    public long Generation { get; }

    public string Detail { get; }
}

public interface IWallpaperInjectionHealthSource
{
    event EventHandler<WallpaperInjectionHealthFaultedEventArgs>? HealthFaulted;
}

public interface IWallpaperInjectionCapabilitySource
{
    event EventHandler<WallpaperInjectionCapabilitiesChangedEventArgs>? CapabilitiesChanged;

    CompatibilityCapabilities Capabilities { get; }

    PresentationContractSnapshot PresentationContract { get; }
}

public sealed class WallpaperInjectionCapabilitiesChangedEventArgs : EventArgs
{
    public WallpaperInjectionCapabilitiesChangedEventArgs(
        long generation,
        CompatibilityCapabilities previous,
        CompatibilityCapabilities current,
        PresentationContractSnapshot presentationContract)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(generation);
        Generation = generation;
        Previous = previous ?? throw new ArgumentNullException(nameof(previous));
        Current = current ?? throw new ArgumentNullException(nameof(current));
        PresentationContract = presentationContract ??
            throw new ArgumentNullException(nameof(presentationContract));
    }

    public long Generation { get; }

    public CompatibilityCapabilities Previous { get; }

    public CompatibilityCapabilities Current { get; }

    public PresentationContractSnapshot PresentationContract { get; }
}

/// <summary>
/// Connects to a previously verified CDP endpoint. Disconnecting this controller never closes
/// Codex; <see cref="IBrowser.Disconnect"/> is used instead of CloseAsync/DisposeAsync.
/// </summary>
public sealed partial class PuppeteerWallpaperSession :
    IWallpaperInjectionSession,
    IWallpaperInjectionHealthSource,
    IWallpaperInjectionCapabilitySource
{
    private const int MaximumConsecutiveHeartbeatFailures = 3;
    private static readonly TimeSpan BrowserResourceCleanupTimeout =
        TimeSpan.FromSeconds(1);

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly VerifiedCodexPageSelector _pageSelector = new();
    private readonly InjectedPageRegistry _pageRegistry = new();
    private readonly InitialPageReadinessGate _readinessGate = new();
    private readonly InitialPageReadinessGate _mediaReadinessGate = new(
        TimeSpan.FromSeconds(30), InitialPageReadinessGate.DefaultPollInterval);
    private readonly InjectionCapabilityState _capabilityState = new();
    private readonly PresentationContractState _presentationContractState = new();
    private IBrowser? _browser;
    private VerifiedCdpEndpoint? _endpoint;
    private WallpaperInjectionOptions? _options;
    private CancellationTokenSource? _heartbeatCancellation;
    private Task? _heartbeatTask;
    private bool _paused;
    private volatile WallpaperTransition _transition = new();
    internal WallpaperTransition Transition { get => _transition; set => _transition = value; }
    private volatile int _pageTheme;
    internal bool? UsesDarkTheme => _pageTheme switch { 1 => true, 2 => false, _ => null };
    private long _faultedGeneration;
    private PresentationContractSnapshot _publishedPresentationContract =
        PresentationContractSnapshot.NotEvaluated;
    private int _disposed;

    public event EventHandler<WallpaperInjectionHealthFaultedEventArgs>? HealthFaulted;

    public event EventHandler<WallpaperInjectionCapabilitiesChangedEventArgs>? CapabilitiesChanged;

    public bool IsActive =>
        _browser?.IsConnected == true &&
        (_options is not null || _observation is not null) &&
        _heartbeatTask is { IsCompleted: false };

    public long Generation => _options?.Generation ?? _observation?.Generation ??
        Interlocked.Read(ref _faultedGeneration);

    public CompatibilityCapabilities Capabilities => _capabilityState.Current;

    public PresentationContractSnapshot PresentationContract =>
        _presentationContractState.Current;

    internal static bool ContinuesCompatibilityGeneration(
        WallpaperInjectionOptions? currentOptions,
        WallpaperInjectionOptions nextOptions)
    {
        ArgumentNullException.ThrowIfNull(nextOptions);
        return currentOptions?.Generation == nextOptions.Generation;
    }

    public async Task ApplyAsync(
        VerifiedCdpEndpoint endpoint,
        WallpaperInjectionOptions options,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(options);
        await StartCoreAsync(endpoint, options, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task StartCoreAsync(
        VerifiedCdpEndpoint endpoint,
        WallpaperInjectionOptions? options,
        RegionObservation? observation,
        CancellationToken cancellationToken)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var continuesCurrentGeneration = false;
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            // Endpoint changes are transport events. Only a generation change may release the
            // selected presentation contract or allow a downgraded capability to recover.
            continuesCurrentGeneration = options is not null && _observation is null &&
                ContinuesCompatibilityGeneration(_options, options);
            // Each tray selection revalidates the endpoint, producing a fresh snapshot.
            // Retain the connection only for the same process, socket and unique page.
            // The selector still revalidates the live document before each upload.
            if (_transition.Mode != WallpaperTransitionMode.Off && _options is not null && options is not null &&
                _endpoint is { InjectableTargets: [var current] } previous &&
                endpoint.InjectableTargets is [var next] && previous.Candidate == endpoint.Candidate &&
                previous.Identity.PackageFullName == endpoint.Identity.PackageFullName &&
                previous.Identity.AppUserModelId == endpoint.Identity.AppUserModelId &&
                previous.BrowserWebSocketUri == endpoint.BrowserWebSocketUri &&
                current.Id == next.Id && current.WebSocketDebuggerUrl == next.WebSocketDebuggerUrl &&
                Uri.TryCreate(current.Url, UriKind.Absolute, out var document) &&
                VerifiedCodexPageSelector.IsSameReviewedDocument(document, next.Url))
            {
                _endpoint = endpoint;
            }
            if (_browser is null || !_browser.IsConnected || _endpoint != endpoint ||
                _observation is not null || observation is not null)
            {
                var heartbeatTask = continuesCurrentGeneration
                    ? await StopCorePreservingCompatibilityAsync().ConfigureAwait(false)
                    : await StopCoreAsync().ConfigureAwait(false);
                ObserveHeartbeatInBackground(heartbeatTask);
                _browser = await ConnectWithoutOwningBrowserAsync(new ConnectOptions
                {
                    BrowserWSEndpoint = endpoint.BrowserWebSocketUri.AbsoluteUri,
                    DefaultViewport = null,
                    // Activation waits for a decoded image or a presentable video frame.
                    // Keep the transport timeout longer than the page-side 10 second media timeout
                    // so the page can report and clean up a controlled load failure first.
                    ProtocolTimeout = 15_000,
                    AcceptInsecureCerts = false,
                    NetworkEnabled = false,
                }, cancellationToken).ConfigureAwait(false);
                _endpoint = endpoint;
            }

            if (!continuesCurrentGeneration)
            {
                _paused = false;
                _pageTheme = 0;
                _capabilityState.Reset();
                _presentationContractState.Reset();
            }

            _options = options;
            _observation = observation;
            Interlocked.Exchange(ref _faultedGeneration, 0);
            var applyResult = await _readinessGate
                .WaitAsync(
                    token => ApplyToCurrentPagesAsync(
                        token,
                        finalizeBaselineFallback: false,
                        readinessOnly: true),
                    cancellationToken)
                .ConfigureAwait(false);
            if (ShouldRunFinalBaselineAttempt(
                    applyResult,
                    _presentationContractState.IsFinalized))
            {
                applyResult = await _readinessGate
                    .RunFinalAttemptAsync(
                        token => ApplyToCurrentPagesAsync(
                            token,
                            finalizeBaselineFallback: true,
                            readinessOnly: true),
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            if (applyResult.AppliedCount != 0 && options is not null)
            {
                // Loading starts with its own budget, even if Codex used most of the shell
                // readiness interval. Every attempt still revalidates the selected document.
                applyResult = await _mediaReadinessGate
                    .WaitAsync(token => ApplyToCurrentPagesAsync(token), cancellationToken)
                    .ConfigureAwait(false);
            }

            if (applyResult.AppliedCount == 0)
            {
                var presentationContract = _presentationContractState.Current;
                ObserveHeartbeatInBackground(
                    await StopCoreAfterApplyFailureAsync(continuesCurrentGeneration)
                        .ConfigureAwait(false));
                if (applyResult.IsAmbiguous)
                {
                    throw new WallpaperTargetAmbiguityException(
                        "More than one eligible Codex work page remained available; no page was modified.");
                }

                if (presentationContract.MatchState ==
                    ContractMatchState.GlobalBaselineFailed)
                {
                    throw new WallpaperPresentationContractException(
                        "The verified Codex page did not match the Global presentation baseline.");
                }

                if (applyResult.MediaUnavailable)
                {
                    throw new WallpaperMediaLoadException(
                        "The reviewed Codex page could not load the selected wallpaper media.");
                }

                throw new WallpaperInjectionException(
                    "The verified Codex endpoint did not expose a compatible main work page.");
            }

            EnsureHeartbeatLoop();
        }
        catch (FinalPageApplyTimeoutException)
        {
            ObserveHeartbeatInBackground(
                await StopCoreAfterApplyFailureAsync(continuesCurrentGeneration)
                    .ConfigureAwait(false));
            throw;
        }
        catch (WallpaperInjectionException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ObserveHeartbeatInBackground(
                await StopCoreAfterApplyFailureAsync(continuesCurrentGeneration)
                    .ConfigureAwait(false));
            throw;
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
        {
            throw;
        }
        catch (Exception exception)
        {
            ObserveHeartbeatInBackground(
                await StopCoreAfterApplyFailureAsync(continuesCurrentGeneration)
                    .ConfigureAwait(false));
            throw new WallpaperBrowserHandshakeException(
                "The wallpaper runtime could not connect to the verified Codex target.",
                exception);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task SetPausedAsync(
        bool paused,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var generation = Generation;
            if (generation == 0 || _pageRegistry.MutatedCount == 0)
            {
                throw new WallpaperInjectionException("No active wallpaper page can be paused.");
            }

            var script = InjectionScriptBuilder.BuildSetPaused(generation, paused);
            var applied = false;
            foreach (var page in _pageRegistry.GetMutatedPages())
            {
                applied |= await PuppeteerPageScriptExecutor
                    .TryEvaluateAsync(page, script, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!applied)
            {
                throw new WallpaperInjectionException(
                    "The pause state could not be applied to an active wallpaper page.");
            }

            _paused = paused;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Task? heartbeatTask = null;
        await _lifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            heartbeatTask = await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }

        await ObserveHeartbeatCompletionAsync(heartbeatTask).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Task? heartbeatTask = null;
        await _lifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            heartbeatTask = await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }

        await ObserveHeartbeatCompletionAsync(heartbeatTask).ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    private void EnsureHeartbeatLoop()
    {
        if (_heartbeatTask is { IsCompleted: false })
        {
            return;
        }

        _heartbeatCancellation?.Dispose();
        _heartbeatCancellation = new CancellationTokenSource();
        _heartbeatTask = RunHeartbeatLoopAsync(_heartbeatCancellation.Token);
    }

    internal static TimeSpan GetHeartbeatInterval(
        bool observingRegions, int consecutiveFailures, bool cleanedSurface)
    {
        // A reload can remove just the player while the verified work page remains
        // responsive. Keep sampling while its first replacement runs. Still count
        // the miss, and back off for repeated losses or an unresponsive page.
        return observingRegions && (consecutiveFailures == 0 || (consecutiveFailures == 1 && cleanedSurface))
            ? RegionSampleInterval
            : InjectionScriptBuilder.HeartbeatInterval;
    }

    private async Task RunHeartbeatLoopAsync(CancellationToken cancellationToken)
    {
        var consecutiveFailures = 0;
        var cleanedSurface = false;
        var failureGeneration = 0L;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var observedGeneration = 0L;
                try
                {
                    var interval = GetHeartbeatInterval(_observation is not null, consecutiveFailures, cleanedSurface);
                    cleanedSurface = false;
                    await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
                    var healthyPageAvailable = false;
                    await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (_options is null && _observation is null)
                        {
                            return;
                        }

                        observedGeneration = Generation;
                        if (_browser?.IsConnected != true)
                        {
                            PublishHealthFault(observedGeneration, "The Codex debugging connection closed.");
                            return;
                        }
                        ResetHeartbeatFailureWindow(
                            observedGeneration,
                            ref failureGeneration,
                            ref consecutiveFailures);

                        var applyResult = await ApplyToCurrentPagesAsync(cancellationToken)
                            .ConfigureAwait(false);
                        if (applyResult.IsAmbiguous)
                        {
                            await StopCoreAsync(
                                    observeHeartbeat: false,
                                    preservedFaultGeneration: observedGeneration)
                                .ConfigureAwait(false);
                            PublishHealthFault(
                                observedGeneration,
                                "More than one eligible Codex work page was detected; the wallpaper was removed.");
                            return;
                        }

                        if (applyResult.AppliedCount != 0 && _observation is not null &&
                            (_options is null || _observation.Current != _observation.Applied ||
                             _observation.RequiresSurfaceRefresh))
                        {
                            // An official background has no media graph to renew. A pending
                            // route change must never reinstall the previous page's media.
                            healthyPageAvailable = true;
                        }
                        else if (applyResult.AppliedCount != 0)
                        {
                            var heartbeat = InjectionScriptBuilder.BuildHeartbeat(observedGeneration);
                            foreach (var page in _pageRegistry.GetMutatedPages())
                            {
                                var alive = await PuppeteerPageScriptExecutor
                                    .TryEvaluateAsync(page, heartbeat, cancellationToken)
                                    .ConfigureAwait(false);
                                if (alive)
                                {
                                    healthyPageAvailable = true;
                                }
                                else
                                {
                                    var cleanupGeneration = observedGeneration;
                                    if (_pageRegistry.RemoveMutation(
                                            page,
                                            out var mutatedGeneration))
                                    {
                                        cleanupGeneration = Math.Max(
                                            cleanupGeneration,
                                            mutatedGeneration);
                                    }

                                    cleanedSurface = await _pageRegistry
                                        .CleanupOrTrackPendingAsync(
                                            page,
                                            cleanupGeneration,
                                            cancellationToken)
                                        .ConfigureAwait(false);
                                    _observation?.RequestRefresh();
                                }
                            }
                        }
                    }
                    finally
                    {
                        _lifecycleGate.Release();
                    }

                    if (!healthyPageAvailable)
                    {
                        consecutiveFailures++;
                        if (consecutiveFailures >= MaximumConsecutiveHeartbeatFailures)
                        {
                            PublishHealthFault(
                                observedGeneration,
                                "No compatible Codex page remained available for the wallpaper heartbeat.");
                            return;
                        }

                        continue;
                    }

                    consecutiveFailures = 0;
                }
                catch (PuppeteerException)
                {
                    var faultedGeneration = observedGeneration != 0
                        ? observedGeneration
                        : Generation;
                    ResetHeartbeatFailureWindow(
                        faultedGeneration,
                        ref failureGeneration,
                        ref consecutiveFailures);
                    consecutiveFailures++;
                    if (consecutiveFailures >= MaximumConsecutiveHeartbeatFailures)
                    {
                        PublishHealthFault(
                            faultedGeneration,
                            "The wallpaper heartbeat repeatedly lost its Codex debugging connection.");
                        return;
                    }
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    var faultedGeneration = observedGeneration != 0
                        ? observedGeneration
                        : Generation;
                    PublishHealthFault(
                        faultedGeneration,
                        "The wallpaper heartbeat stopped after an unexpected runtime failure.");
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task<PageApplyResult> ApplyToCurrentPagesAsync(
        CancellationToken cancellationToken,
        bool finalizeBaselineFallback = false,
        bool readinessOnly = false)
    {
        if (_browser is null || _endpoint is null || (_options is null && _observation is null))
        {
            return default;
        }

        var generation = Generation;
        var scan = await _pageSelector.ScanAsync(_browser, _endpoint, cancellationToken)
            .ConfigureAwait(false);
        _endpoint = scan.Endpoint;
        _pageRegistry.PruneClosedPages(scan.ActivePages);
        foreach (var page in scan.ActivePages)
        {
            if (scan.EligiblePages.Contains(page, ReferenceEqualityComparer.Instance))
            {
                continue;
            }

            await _pageRegistry
                .CleanupTrackedPageAsync(page, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!VerifiedCodexPageSelector.TrySelectSoleEligiblePage(
                scan.EligiblePages,
                out var selectedPage))
        {
            if (scan.EligiblePages.Count > 1)
            {
                foreach (var page in scan.EligiblePages)
                {
                    await _pageRegistry
                        .CleanupTrackedPageAsync(page, cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            return new PageApplyResult(
                scan.EligiblePages.Count,
                AppliedCount: 0,
                IsAmbiguous: scan.EligiblePages.Count > 1,
                AmbiguousTargetsObserved: scan.EligiblePages.Count > 1);
        }

        var evidence = await PuppeteerPageScriptExecutor
            .ObservePresentationEvidenceAsync(selectedPage, cancellationToken, _observation is not null)
            .ConfigureAwait(false);
        var wasFinalized = _presentationContractState.IsFinalized;
        var contractDecision = _presentationContractState.Select(
            evidence,
            finalizeBaselineFallback);
        if (!contractDecision.IsFinalized ||
            (_observation is not null && wasFinalized && readinessOnly && !evidence.GlobalStructure))
        {
            return new PageApplyResult(
                EligibleCount: 1,
                AppliedCount: 0,
                IsAmbiguous: false,
                AmbiguousTargetsObserved: false,
                AwaitingMain: evidence.AwaitingMain);
        }

        CapabilityTransition capabilityTransition;
        if (!wasFinalized)
        {
            var previous = _capabilityState.Current;
            _capabilityState.Begin(
                contractDecision.Capabilities,
                continuesCurrentGeneration: false);
            capabilityTransition = new CapabilityTransition(
                previous,
                _capabilityState.Current);
        }
        else
        {
            capabilityTransition = _capabilityState.Observe(contractDecision.Capabilities);
        }

        if (!capabilityTransition.Current.Global.IsAvailable)
        {
            await _pageRegistry
                .CleanupTrackedPageAsync(selectedPage, cancellationToken)
                .ConfigureAwait(false);
            PublishCapabilitiesChanged(
                generation,
                capabilityTransition.Previous,
                capabilityTransition.Current);
            return new PageApplyResult(
                EligibleCount: 1,
                AppliedCount: 0,
                IsAmbiguous: false,
                AmbiguousTargetsObserved: false);
        }

        if (_pageRegistry.IsMutatedForGeneration(selectedPage, generation) &&
            InjectionCapabilityState.RequiresOwnedStyleDowngrade(
                capabilityTransition.Previous,
                capabilityTransition.Current))
        {
            var updated = await PuppeteerPageScriptExecutor.TryEvaluateAsync(
                    selectedPage,
                    InjectionScriptBuilder.BuildCapabilityDowngrade(
                        generation,
                        capabilityTransition.Current),
                    cancellationToken)
                .ConfigureAwait(false);
            if (!updated)
            {
                await _pageRegistry
                    .CleanupTrackedPageAsync(selectedPage, cancellationToken)
                    .ConfigureAwait(false);
                PublishCapabilitiesChanged(
                    generation,
                    capabilityTransition.Previous,
                    capabilityTransition.Current);
                return new PageApplyResult(
                    EligibleCount: 1,
                    AppliedCount: 0,
                    IsAmbiguous: false,
                    AmbiguousTargetsObserved: false);
            }
        }

        PublishCapabilitiesChanged(
            generation,
            capabilityTransition.Previous,
            capabilityTransition.Current);

        // Capability loss needs repeated evidence, but an earlier successful sample
        // never authorizes a fresh upload to a document that has no work surface yet.
        if (_observation is not null && !evidence.GlobalStructure)
        {
            return new PageApplyResult(1, 0, false, false, evidence.AwaitingMain);
        }

        // Reuse the sole verified work page's structural sample. Never retain attributes,
        // page text or navigation history just to select the light/dark profile.
        _pageTheme = evidence.UsesDarkTheme switch { true => 1, false => 2, null => 0 };
        _observation?.Sample(selectedPage, capabilityTransition.Current.Regions.IsAvailable
            ? ReviewedSemanticRegionResolver.ResolvePage(evidence)
            : SemanticRegion.Global);

        if (!readinessOnly && _options is not null &&
            (_observation is null || _observation.Applied == _observation.Current) &&
            !_pageRegistry.IsMutatedForGeneration(selectedPage, generation))
        {
            // The same worker owns both navigation and reload. A decoder failure after
            // a reload must follow the same fallback rules as the initial selection.
            if (_observation is not null)
            {
                _observation.RequestRefresh();
                return new PageApplyResult(1, 1, false, false);
            }

            bool installed;
            try
            {
                installed = await TryInstallMediaAsync(selectedPage, _options, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (WallpaperMediaLoadException)
            {
                return new PageApplyResult(1, 0, false, false, MediaUnavailable: true);
            }

            if (!installed)
            {
                return new PageApplyResult(
                    EligibleCount: 1,
                    AppliedCount: 0,
                    IsAmbiguous: false,
                    AmbiguousTargetsObserved: false);
            }

            _pageRegistry.MarkMutated(selectedPage, _options.Generation);
            if (_paused)
            {
                await PuppeteerPageScriptExecutor.TryEvaluateAsync(
                    selectedPage,
                    InjectionScriptBuilder.BuildSetPaused(_options.Generation, paused: true),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return new PageApplyResult(
            EligibleCount: 1,
            AppliedCount: 1,
            IsAmbiguous: false,
            AmbiguousTargetsObserved: false);
    }

    internal static bool RequiresOwnedStyleDowngrade(
        CompatibilityCapabilities previous,
        CompatibilityCapabilities current) =>
        InjectionCapabilityState.RequiresOwnedStyleDowngrade(previous, current);

    internal static bool ShouldRunFinalBaselineAttempt(
        PageApplyResult applyResult,
        bool presentationContractFinalized) =>
        !presentationContractFinalized &&
        applyResult.AppliedCount == 0 &&
        applyResult.EligibleCount == 1 &&
        !applyResult.IsAmbiguous;

    private async Task<bool> TryInstallMediaAsync(
        IPage page,
        WallpaperInjectionOptions options,
        CancellationToken cancellationToken)
    {
        var activated = false;
        IJSHandle? preparedHandle = null;
        _pageRegistry.TrackPendingCleanup(page, options.Generation);
        try
        {
            var session = page.Client;
            preparedHandle = await page
                .EvaluateExpressionHandleAsync(
                    InjectionScriptBuilder.BuildInstall(options, _capabilityState.Current, _transition))
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            if (preparedHandle is not PuppeteerSharp.Cdp.CdpElementHandle fileInput ||
                string.IsNullOrWhiteSpace(fileInput.RemoteObject.ObjectId))
            {
                return false;
            }

            // The install expression returns the exact input it created. Revalidating only after
            // capturing that handle means a same-URL navigation detaches the authorized element;
            // the new document is never queried for a predictable lookalike before upload.
            if (!await _pageSelector
                    .IsEligibleVerifiedPageAsync(page, _endpoint!, cancellationToken)
                    .ConfigureAwait(false))
            {
                return false;
            }

            // UploadFileAsync adopts a second handle in an isolated world. In PuppeteerSharp
            // 25.3.4 that copy outlives DisposeAsync and keeps every detached input alive
            // until disconnect. Use the original handle on its owning page session only.
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(session, page.Client))
            {
                return false;
            }
            await session.SendAsync(
                    "DOM.setFileInputFiles",
                    new { objectId = fileInput.RemoteObject.ObjectId, files = new[] { options.LocalMediaPath } })
                .WaitAsync(cancellationToken).ConfigureAwait(false);
            var activation = InjectionScriptBuilder.BuildActivateMedia(options.Generation);
            // A decoder verdict is final for this file. Missing documents, navigation
            // and transport failures must never trigger a media-only fallback.
            var result = await page.EvaluateExpressionAsync<int>($$"""
                (async () => {
                  const result = await ({{activation}});
                  if (result?.applied === true) return 1;
                  return ["media-load-error", "media-load-timeout", "media-dimensions-invalid"]
                    .includes(result?.reason) ? 2 : 0;
                })()
                """).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (result == 2)
            {
                throw new WallpaperMediaLoadException("The selected media could not be decoded.");
            }

            activated = result == 1;
            return activated;
        }
        catch (PuppeteerException)
        {
            return false;
        }
        finally
        {
            try
            {
                if (activated)
                {
                    _pageRegistry.RemovePendingCleanupUpTo(page, options.Generation);
                }
                else
                {
                    var cleaned = await PuppeteerPageScriptExecutor
                        .CleanupBestEffortAsync(
                            page,
                            options.Generation,
                            TimeSpan.FromSeconds(5),
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (cleaned || page.IsClosed)
                    {
                        _pageRegistry.RemovePendingCleanupUpTo(page, options.Generation);
                    }
                    else
                    {
                        _pageRegistry.TrackPendingCleanup(page, options.Generation);
                    }
                }
            }
            finally
            {
                await DisposeHandleBestEffortAsync(preparedHandle, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private static async Task DisposeHandleBestEffortAsync(
        IJSHandle? handle,
        CancellationToken cancellationToken)
    {
        if (handle is null)
        {
            return;
        }

        Task? disposeTask = null;
        using var disposeCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        disposeCancellation.CancelAfter(BrowserResourceCleanupTimeout);
        try
        {
            disposeTask = handle.DisposeAsync().AsTask();
            await disposeTask.WaitAsync(disposeCancellation.Token).ConfigureAwait(false);
        }
        catch (PuppeteerException)
        {
        }
        catch (OperationCanceledException)
            when (disposeCancellation.IsCancellationRequested)
        {
            if (disposeTask is not null)
            {
                _ = ObserveBrowserResourceCleanupAsync(disposeTask);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static async Task ObserveBrowserResourceCleanupAsync(Task cleanupTask)
    {
        try
        {
            await cleanupTask.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The bounded cleanup path has returned; observe late browser cleanup failure.
        }
    }

    private Task<Task?> StopCoreAsync(
        bool observeHeartbeat = true,
        long preservedFaultGeneration = 0)
    {
        return StopCoreLifecycleAsync(
            observeHeartbeat,
            preservedFaultGeneration,
            preserveCompatibilityState: false);
    }

    private Task<Task?> StopCorePreservingCompatibilityAsync()
    {
        return StopCoreLifecycleAsync(
            observeHeartbeat: true,
            preservedFaultGeneration: 0,
            preserveCompatibilityState: true);
    }

    private Task<Task?> StopCoreAfterApplyFailureAsync(bool preserveCompatibilityState)
    {
        return preserveCompatibilityState
            ? StopCorePreservingCompatibilityAsync()
            : StopCoreAsync();
    }

    private async Task<Task?> StopCoreLifecycleAsync(
        bool observeHeartbeat,
        long preservedFaultGeneration,
        bool preserveCompatibilityState)
    {
        var heartbeatCancellation = _heartbeatCancellation;
        var heartbeatTask = _heartbeatTask;
        _heartbeatCancellation = null;
        _heartbeatTask = null;
        heartbeatCancellation?.Cancel();
        heartbeatCancellation?.Dispose();
        if (observeHeartbeat)
        {
            ObserveHeartbeatInBackground(heartbeatTask);
        }

        try
        {
            await _pageRegistry.CleanupAllAsync().ConfigureAwait(false);
        }
        finally
        {
            _pageRegistry.Reset();
            _pageSelector.Reset();
            _endpoint = null;
            _observation = null;
            _paused = false;
            _pageTheme = 0;
            if (!preserveCompatibilityState)
            {
                _options = null;
                _capabilityState.Reset();
                _presentationContractState.Reset();
            }

            Interlocked.Exchange(ref _faultedGeneration, preservedFaultGeneration);
            var browser = _browser;
            _browser = null;
            if (browser is not null)
            {
                try
                {
                    browser.Disconnect();
                }
                catch (PuppeteerException)
                {
                    // Disconnect never asks Chromium to close; a broken socket needs no more work.
                }
            }
        }

        return heartbeatTask;
    }

    private static void ObserveHeartbeatInBackground(Task? heartbeatTask)
    {
        if (heartbeatTask is not null)
        {
            _ = ObserveHeartbeatCompletionAsync(heartbeatTask);
        }
    }

    private static async Task ObserveHeartbeatCompletionAsync(Task? heartbeatTask)
    {
        if (heartbeatTask is null)
        {
            return;
        }

        try
        {
            await heartbeatTask.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Observe cancellation or a broken browser connection outside the lifecycle gate.
        }
    }

    private static async Task<IBrowser> ConnectWithoutOwningBrowserAsync(
        ConnectOptions options,
        CancellationToken cancellationToken)
    {
        var connectTask = Puppeteer.ConnectAsync(options);
        try
        {
            return await connectTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _ = DisconnectLateConnectionAsync(connectTask);
            throw;
        }
    }

    private void PublishHealthFault(long generation, string detail)
    {
        if (generation == 0)
        {
            return;
        }

        var eventArgs = new WallpaperInjectionHealthFaultedEventArgs(generation, detail);
        var handlers = HealthFaulted;
        if (handlers is null)
        {
            return;
        }

        foreach (EventHandler<WallpaperInjectionHealthFaultedEventArgs> handler in
                 handlers.GetInvocationList())
        {
            try
            {
                handler(this, eventArgs);
            }
            catch (Exception)
            {
                // Health observers cannot be allowed to fault the lease-maintenance task.
            }
        }
    }

    private void PublishCapabilitiesChanged(
        long generation,
        CompatibilityCapabilities previous,
        CompatibilityCapabilities current)
    {
        var presentationContract = _presentationContractState.Current;
        if (previous == current &&
            presentationContract == _publishedPresentationContract)
        {
            return;
        }

        _publishedPresentationContract = presentationContract;
        var eventArgs = new WallpaperInjectionCapabilitiesChangedEventArgs(
            generation,
            previous,
            current,
            presentationContract);
        var handlers = CapabilitiesChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (EventHandler<WallpaperInjectionCapabilitiesChangedEventArgs> handler in
                 handlers.GetInvocationList())
        {
            try
            {
                handler(this, eventArgs);
            }
            catch (Exception)
            {
                // Capability observers cannot interrupt fail-closed page cleanup.
            }
        }
    }

    internal static void ResetHeartbeatFailureWindow(
        long observedGeneration,
        ref long failureGeneration,
        ref int consecutiveFailures)
    {
        if (observedGeneration <= 0 || observedGeneration == failureGeneration)
        {
            return;
        }

        failureGeneration = observedGeneration;
        consecutiveFailures = 0;
    }

    private static async Task DisconnectLateConnectionAsync(Task<IBrowser> connectTask)
    {
        try
        {
            var browser = await connectTask.ConfigureAwait(false);
            browser.Disconnect();
        }
        catch (Exception)
        {
            // Observe connection failures. Never call CloseAsync on the Codex-owned browser.
        }
    }

}

public class WallpaperInjectionException : InvalidOperationException
{
    public WallpaperInjectionException(string message)
        : base(message)
    {
    }

    public WallpaperInjectionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class WallpaperBrowserHandshakeException : WallpaperInjectionException
{
    public WallpaperBrowserHandshakeException(
        string message,
        Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class WallpaperMediaLoadException : WallpaperInjectionException
{
    public WallpaperMediaLoadException(string message)
        : base(message)
    {
    }
}

public sealed class WallpaperTargetAmbiguityException : WallpaperInjectionException
{
    public WallpaperTargetAmbiguityException(string message)
        : base(message)
    {
    }
}

public sealed class WallpaperPresentationContractException : WallpaperInjectionException
{
    public WallpaperPresentationContractException(string message)
        : base(message)
    {
    }
}
