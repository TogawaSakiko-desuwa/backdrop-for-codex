using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Dynamic;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using System.Runtime.ExceptionServices;

namespace BackdropForCodex.Core.Runtime;

public enum WallpaperRuntimePhase
{
    Idle = 0,
    Validating,
    LaunchingCodex,
    DiscoveringEndpoint,
    Applying,
    Active,
    Paused,
    Stopping,
    Faulted,
    Disposed,
}

public sealed class WallpaperRuntimeStatusChangedEventArgs : EventArgs
{
    public WallpaperRuntimeStatusChangedEventArgs(
        WallpaperRuntimePhase phase,
        string detail,
        long revision = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);
        ArgumentOutOfRangeException.ThrowIfNegative(revision);
        Phase = phase;
        Detail = detail;
        Revision = revision;
    }

    public WallpaperRuntimePhase Phase { get; }

    public string Detail { get; }

    public long Revision { get; }

    internal InterruptedCodexSession? InterruptedSession { get; init; }
}

public sealed record WallpaperCoordinatorOptions
{
    public static WallpaperCoordinatorOptions Default { get; } = new();

    public TimeSpan DiscoveryTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public TimeSpan DiscoveryInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    public void Validate()
    {
        if (DiscoveryTimeout <= TimeSpan.Zero || DiscoveryTimeout > TimeSpan.FromMinutes(2))
        {
            throw new ArgumentOutOfRangeException(
                nameof(DiscoveryTimeout),
                "The discovery timeout must be between zero and two minutes.");
        }

        if (DiscoveryInterval <= TimeSpan.Zero || DiscoveryInterval > DiscoveryTimeout)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DiscoveryInterval),
                "The discovery interval must be positive and no greater than the timeout.");
        }
    }
}

public interface ICdpEndpointDiscoveryService
{
    ValueTask<CdpDiscoveryResult> DiscoverAsync(
        VerifiedCodexIdentity identity,
        CancellationToken cancellationToken = default);
}

public sealed class CdpEndpointDiscoveryService : ICdpEndpointDiscoveryService
{
    private readonly CdpEndpointDiscovery _discovery;

    public CdpEndpointDiscoveryService(CdpEndpointDiscovery discovery)
    {
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
    }

    public ValueTask<CdpDiscoveryResult> DiscoverAsync(
        VerifiedCodexIdentity identity,
        CancellationToken cancellationToken = default) =>
        _discovery.DiscoverAsync(identity, cancellationToken);
}

/// <summary>
/// Serializes runtime-owned wallpaper injection and media resources. Cleanup and disposal may
/// remove only those resources; an implementation may request a Codex launch but must never
/// close or terminate the Codex process.
/// </summary>
public interface IWallpaperRuntime : IAsyncDisposable
{
    event EventHandler<WallpaperRuntimeStatusChangedEventArgs>? StatusChanged;

    WallpaperRuntimeStatusChangedEventArgs Status { get; }

    bool IsActive { get; }

    bool IsPaused { get; }

    WallpaperRuntimeSurface Surface { get; }

    SettingsV3? ActiveSnapshot { get; }

    /// <summary>
    /// Attempts to activate one canonical request. A pre-mutation rejection may return
    /// SavedButNotActivated with the prior surface and snapshot. After mutation begins,
    /// cancellation or failure performs safety cleanup rather than transactional rollback;
    /// the returned surface and active snapshot are authoritative.
    /// </summary>
    Task<RuntimeActivationResult> ActivateAsync(
        RuntimeActivationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Promotes a runtime-equivalent canonical snapshot and activation revision without
    /// creating a new injection generation. A null result means the runtime no longer has
    /// an equivalent active surface and the caller must perform a normal activation.
    /// </summary>
    Task<RuntimeActivationResult?> TryPromoteActiveSnapshotAsync(
        RuntimeActivationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<RuntimeActivationResult?>(null);
    }

    /// <summary>
    /// Changes playback only for an active surface. Failure does not clear the reported surface
    /// or active snapshot; <see cref="IsPaused"/> remains the last confirmed state rather than a
    /// guarantee about a downstream session that failed mid-command.
    /// </summary>
    Task SetPausedAsync(bool paused, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes runtime-owned injection and media to reveal the official background. Completed
    /// cleanup returns an official surface with no active snapshot; a cleanup failure after entry
    /// returns a truthful faulted surface that may still report owned resources and never
    /// terminates Codex.
    /// </summary>
    Task<RuntimeActivationResult> RestoreOfficialAsync(
        long revision,
        CancellationToken cancellationToken = default);
}

public interface IWallpaperRuntimeCapabilitySource
{
    event EventHandler<WallpaperInjectionCapabilitiesChangedEventArgs>? CapabilitiesChanged;

    CompatibilityCapabilities Capabilities { get; }

    WallpaperCompatibilitySnapshot Compatibility { get; }
}

/// <summary>
/// Owns the enhanced-launch lifecycle. It may reuse a verified running Codex instance but
/// never terminates Codex.
/// </summary>
public sealed partial class WallpaperCoordinator :
    IWallpaperRuntime,
    IActiveProfileSwitcher,
    IWallpaperSessionRecovery,
    IWallpaperRuntimeCapabilitySource,
    IDynamicWallpaperCapabilitySource
{
    private enum ActivationTerminationKind
    {
        Canceled,
        Failed,
    }

    private readonly record struct ActivationCleanupResult(
        bool RuntimeCleanupCompleted,
        Exception? SafetyCleanupFailure,
        Exception? PendingLeaseDisposalFailure);

    public const string RemoteDebuggingArguments =
        "--remote-debugging-address=127.0.0.1 --remote-debugging-port=0";

    private readonly IInstalledCodexPackageLocator _packageLocator;
    private readonly ICodexProcessSnapshotSource _processSource;
    private readonly IApplicationActivationManager _activationManager;
    private readonly ICdpEndpointDiscoveryService _endpointDiscovery;
    private readonly IWallpaperSourceProviderRegistry _sourceRegistry;
    private readonly IActiveWallpaperPool _playbackPool;
    private readonly IWallpaperInjectionSession _injectionSession;
    private readonly IDynamicWallpaperActivationFactory? _dynamicActivationFactory;
    private readonly IAsyncDisposable? _ownedDynamicActivationFactory;
    private readonly WallpaperInjectionGenerationMonitor _injectionMonitor;
    private readonly WallpaperCoordinatorOptions _options;
    private readonly IDisposable? _ownedTransport;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private VerifiedCdpEndpoint? _endpoint;
    private uint _activationProcessId;
    private DateTimeOffset? _activationProcessStartTimeUtc;
    private SettingsV3? _activeSnapshot;
    private WallpaperRuntimeSurface _surface = WallpaperRuntimeSurface.Disconnected();
    private PlaybackOwnershipToken? _activePlaybackOwnership;
    private IWallpaperInjectionCapabilitySource? _activeDynamicCapabilitySource;
    private PendingActivationResourceOwner? _retainedAttemptCleanup;
    private readonly object _disposeSync = new();
    private Task? _disposeAttemptTask;
    private Task? _disposeInjectionFaultTask;
    private long _activeRevision;
    private long _generation;
    private bool _hasActivationProcess;
    private bool _paused;
    private bool _disposeInjectionObservationStopped;
    private bool _disposeRuntimeCleanupCompleted;
    private bool _disposeInjectionSessionCompleted;
    private bool _disposePlaybackPoolCompleted;
    private bool _disposeDynamicFactoryCompleted;
    private bool _disposeTransportCompleted;
    private int _disposed;
    private int _disposeCompleted;

    public WallpaperCoordinator(
        IInstalledCodexPackageLocator packageLocator,
        ICodexProcessSnapshotSource processSource,
        IApplicationActivationManager activationManager,
        ICdpEndpointDiscoveryService endpointDiscovery,
        IWallpaperSourceProviderRegistry sourceRegistry,
        IActiveWallpaperPool playbackPool,
        IWallpaperInjectionSession injectionSession,
        WallpaperCoordinatorOptions? options = null,
        IDynamicWallpaperActivationFactory? dynamicActivationFactory = null)
        : this(
            packageLocator,
            processSource,
            activationManager,
            endpointDiscovery,
            sourceRegistry,
            playbackPool,
            injectionSession,
            options,
            dynamicActivationFactory,
            ownedDynamicActivationFactory: null,
            ownedTransport: null)
    {
    }

    private WallpaperCoordinator(
        IInstalledCodexPackageLocator packageLocator,
        ICodexProcessSnapshotSource processSource,
        IApplicationActivationManager activationManager,
        ICdpEndpointDiscoveryService endpointDiscovery,
        IWallpaperSourceProviderRegistry sourceRegistry,
        IActiveWallpaperPool playbackPool,
        IWallpaperInjectionSession injectionSession,
        WallpaperCoordinatorOptions? options,
        IDynamicWallpaperActivationFactory? dynamicActivationFactory,
        IAsyncDisposable? ownedDynamicActivationFactory,
        IDisposable? ownedTransport)
    {
        _packageLocator = packageLocator ?? throw new ArgumentNullException(nameof(packageLocator));
        _processSource = processSource ?? throw new ArgumentNullException(nameof(processSource));
        _activationManager = activationManager ?? throw new ArgumentNullException(nameof(activationManager));
        _endpointDiscovery = endpointDiscovery ?? throw new ArgumentNullException(nameof(endpointDiscovery));
        _sourceRegistry = sourceRegistry ??
            throw new ArgumentNullException(nameof(sourceRegistry));
        _playbackPool = playbackPool ?? throw new ArgumentNullException(nameof(playbackPool));
        _injectionSession = injectionSession ?? throw new ArgumentNullException(nameof(injectionSession));
        _dynamicActivationFactory = dynamicActivationFactory;
        _ownedDynamicActivationFactory = ownedDynamicActivationFactory;
        _options = options ?? WallpaperCoordinatorOptions.Default;
        _options.Validate();
        _ownedTransport = ownedTransport;
        _injectionMonitor = new WallpaperInjectionGenerationMonitor(
            injectionSession as IWallpaperInjectionHealthSource,
            injectionSession as IWallpaperInjectionCapabilitySource,
            this,
            HandleInjectionHealthFaultAsync);

        Status = new WallpaperRuntimeStatusChangedEventArgs(
            WallpaperRuntimePhase.Idle,
            "Wallpaper runtime is idle.");
    }

    public event EventHandler<WallpaperRuntimeStatusChangedEventArgs>? StatusChanged;

    public event EventHandler<WallpaperInjectionCapabilitiesChangedEventArgs>? CapabilitiesChanged
    {
        add => _injectionMonitor.CapabilitiesChanged += value;
        remove => _injectionMonitor.CapabilitiesChanged -= value;
    }

    public WallpaperRuntimeStatusChangedEventArgs Status { get; private set; }

    public bool IsActive => _playbackPool.ActiveLease switch
    {
        DirectMediaActiveWallpaperLease => _injectionSession.IsActive,
        { DeliveryKind: ActiveWallpaperDeliveryKind.DynamicStream } => true,
        null when Surface.Region is not null => _injectionSession.IsActive,
        _ => false,
    };

    public bool IsPaused => _paused;

    public WallpaperRuntimeSurface Surface => Volatile.Read(ref _surface);

    public SettingsV3? ActiveSnapshot => Volatile.Read(ref _activeSnapshot);

    public CompatibilityCapabilities Capabilities => _injectionMonitor.Capabilities;

    public WallpaperCompatibilitySnapshot Compatibility =>
        _injectionMonitor.Compatibility;

    public ValueTask<DynamicWallpaperCapability> ProbeDynamicWallpaperAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return _dynamicActivationFactory is null
            ? ValueTask.FromResult(DynamicWallpaperCapability.Unavailable(
                DynamicWallpaperCapabilityReasonCode.WallpaperEngineUnavailable))
            : _dynamicActivationFactory.ProbeAsync(cancellationToken);
    }

    public static WallpaperCoordinator CreateDefault() =>
        CreateDefault(
            new WallpaperSourceProviderRegistry(
                [new LocalFileWallpaperSourceProvider()]));

    public static WallpaperCoordinator CreateDefault(
        IWallpaperSourceProviderRegistry sourceRegistry)
        => CreateDefault(sourceRegistry, new WallpaperEngineInstallationLocator());

    public static WallpaperCoordinator CreateDefault(
        IWallpaperSourceProviderRegistry sourceRegistry,
        IWallpaperEngineInstallationLocator wallpaperEngineInstallationLocator)
    {
        ArgumentNullException.ThrowIfNull(sourceRegistry);
        ArgumentNullException.ThrowIfNull(wallpaperEngineInstallationLocator);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            throw new PlatformNotSupportedException("Backdrop for Codex requires Windows 11.");
        }

        var processes = new WindowsCodexProcessSnapshotSource();
        var candidateSource = new LoopbackTcpCdpEndpointCandidateSource(
            processes,
            new WindowsTcpListenerSnapshotSource());
        var transport = new HttpCdpJsonTransport(
            requestTimeout: TimeSpan.FromMilliseconds(750));
        var discovery = new CdpEndpointDiscoveryService(
            new CdpEndpointDiscovery(candidateSource, transport));
        var dynamicRuntime = WallpaperEngineDynamicRuntime.CreateDefault(
            wallpaperEngineInstallationLocator);

        return new WallpaperCoordinator(
            new InstalledCodexPackageLocator(),
            processes,
            new WindowsApplicationActivationManager(),
            discovery,
            sourceRegistry,
            new SingleSlotActiveWallpaperPool(),
            new PuppeteerWallpaperSession(),
            WallpaperCoordinatorOptions.Default,
            dynamicRuntime,
            dynamicRuntime,
            transport);
    }

    public Task<RuntimeActivationResult> ActivateAsync(
        RuntimeActivationRequest request,
        CancellationToken cancellationToken = default) =>
        ActivateCoreAsync(request, cancellationToken);

    Task<RuntimeActivationResult> IActiveProfileSwitcher.SwitchAsync(
        RuntimeActivationRequest request, ActiveProfileSession previous, CancellationToken cancellationToken) =>
        ActivateCoreAsync(request, cancellationToken, switchFrom: previous);

    private async Task<RuntimeActivationResult> ActivateCoreAsync(
        RuntimeActivationRequest request,
        CancellationToken cancellationToken,
        RecoveryAttachment? recovery = null,
        ActiveProfileSession? switchFrom = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(request);
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var attempt = new ActivationAttemptContext(
            request,
            Surface,
            ActiveSnapshot,
            cancellationToken)
        {
            RequiredEndpoint = switchFrom is null ? recovery?.Endpoint : _endpoint,
            ResumeProfile = recovery is { SamePage: true }
                ? recovery.Interruption.InterruptedSession?.ResumeProfile
                : null,
        };
        try
        {
            ThrowIfDisposed();
            if (switchFrom is not null &&
                (attempt.RequiredEndpoint is null || !IsActive || _paused || !_injectionSession.IsActive ||
                 Status.Phase != WallpaperRuntimePhase.Active ||
                 Status.Revision != request.Revision ||
                 Surface.Generation != switchFrom.Generation || !_injectionMonitor.IsActiveGeneration(switchFrom.Generation) ||
                 Compatibility.Security.Status != CodexSecurityStatus.Verified ||
                 request.Media is not { LastKnownContentKind: WallpaperContentKind.Image or WallpaperContentKind.Video } ||
                 !SettingsV3Comparer.DurableEquals(switchFrom.Snapshot, ActiveSnapshot)))
            {
                return RuntimeActivationResult.Superseded(request.Revision, Surface, ActiveSnapshot);
            }

            if (recovery is not null && !ReferenceEquals(recovery.Interruption, Status))
            {
                return RuntimeActivationResult.Superseded(request.Revision, Surface, ActiveSnapshot);
            }

            await ReleaseRetainedAttemptCleanupAsync().ConfigureAwait(false);
            _sameSessionRetryUsed = recovery is { SamePage: true };
            _activeRevision = request.Revision;

            if (request.IsOfficial)
            {
                return await ApplyOfficialAsync(request, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!request.SettingsSnapshot.AcceptedCdpRisk)
            {
                var riskError = RuntimeError(
                    "cdp-risk-not-accepted",
                    new CdpRiskNotAcceptedException());
                return RuntimeActivationResult.SavedButNotActivated(
                    request.Revision,
                    attempt.PreviousSurface,
                    attempt.PreviousActiveSnapshot,
                    riskError);
            }

            if (request.UsesRegionSwitching ||
                (switchFrom is not null && _regionRun is not null &&
                 RegionWallpaperPlan.IsActive(request.SettingsSnapshot, observing: true)))
            {
                return await StartRegionSwitchingAsync(attempt).ConfigureAwait(false);
            }

            var preparationFailure = await PrepareMediaAttemptAsync(attempt)
                .ConfigureAwait(false);
            if (preparationFailure is not null)
            {
                return preparationFailure;
            }

            await ValidateOwnedProcessAsync(attempt).ConfigureAwait(false);
            await EnsureEndpointAsync(attempt).ConfigureAwait(false);
            return await ApplyAndCommitMediaAsync(attempt, profileSwitch: switchFrom is not null).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            return await CompleteTerminatedActivationAsync(
                    attempt,
                    exception,
                    ActivationTerminationKind.Canceled)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            return await CompleteTerminatedActivationAsync(
                    attempt,
                    exception,
                    ActivationTerminationKind.Failed)
                .ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    internal static bool IsSameDirectSource(MediaReference media, WallpaperSourceResolution resolution) =>
        resolution.Descriptor.DeliveryKind == WallpaperDeliveryKind.DirectMedia &&
        resolution.Descriptor.ContentKind == media.LastKnownContentKind &&
        resolution.Descriptor.SourceKind == media.SourceKind &&
        resolution.CanonicalReference.MediaId == media.MediaId &&
        WallpaperSourceIdentifier.AreEqual(
            media.SourceKind, media.SourceIdentifier, resolution.CanonicalReference.SourceIdentifier);

    private async ValueTask<WallpaperSourceResolution> ResolveActivationSourceAsync(
        ActivationAttemptContext attempt, MediaReference media, CancellationToken cancellationToken)
    {
        // For a local file, resolution *is* an inspection through a read lease. Keep
        // that exact handle for playback. Projects still need independent resolution
        // before their delivery path and lease provider can be selected.
        if (!_sourceRegistry.TryGet(media.SourceKind, out var provider) ||
            provider is not LocalFileWallpaperSourceProvider local)
        {
            return await _sourceRegistry.ResolveRequiredAsync(media, cancellationToken).ConfigureAwait(false);
        }

        var (resolution, lease) = await local.AcquireResolvedLeaseAsync(media, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            attempt.AcceptPendingLease(lease);
            return resolution;
        }
        catch
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task<RuntimeActivationResult?> PrepareMediaAttemptAsync(
        ActivationAttemptContext attempt)
    {
        var request = attempt.Request;
        var media = request.Media ??
            throw new InvalidOperationException(
                "A media activation attempt requires a canonical media reference.");
        _injectionMonitor.BeginAttempt();
        Publish(
            WallpaperRuntimePhase.Validating,
            "Validating the Codex package and media file.",
            request.Revision);

        IDirectMediaSourceProvider? directMediaProvider = null;
        IWallpaperEngineProjectSourceProvider? projectProvider = null;
        WallpaperSourceResolution resolution;
        try
        {
            resolution = await ResolveActivationSourceAsync(attempt, media, attempt.CallerCancellation)
                .ConfigureAwait(false);
            switch (resolution.Descriptor.DeliveryKind)
            {
                case WallpaperDeliveryKind.DirectMedia:
                    if (attempt.PendingLease is null)
                    {
                        directMediaProvider = _sourceRegistry.GetRequiredDirectMediaProvider(resolution);
                    }
                    break;
                case WallpaperDeliveryKind.WallpaperEngineWindow:
                    if (attempt.RequiredEndpoint is not null &&
                        media.LastKnownContentKind is WallpaperContentKind.Image or WallpaperContentKind.Video)
                    {
                        throw new WallpaperSourceCapabilityException("A direct media source became a project window.");
                    }

                    if (_dynamicActivationFactory is null)
                    {
                        throw new WallpaperRendererUnavailableException(resolution.Descriptor);
                    }

                    var capability = await _dynamicActivationFactory
                        .ProbeAsync(attempt.CallerCancellation)
                        .ConfigureAwait(false);
                    if (!capability.IsAvailable)
                    {
                        throw new DynamicWallpaperUnavailableException(capability.ReasonCode);
                    }

                    projectProvider = _sourceRegistry.GetRequiredProjectProvider(resolution);
                    break;
                case WallpaperDeliveryKind.Unsupported:
                    throw new WallpaperContentNotSupportedException(resolution.Descriptor);
                default:
                    throw new WallpaperSourceCapabilityException(
                        "The wallpaper source declared an unknown delivery path.");
            }
        }
        catch (OperationCanceledException) when (attempt.CallerCancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return CompleteMediaPreparationFailure(attempt, exception);
        }

        // Reject a changed project (especially Scene -> Web) before acquiring a renderer.
        // Fail through the outer attempt owner in case a direct file was already pinned.
        if (attempt.RequiredEndpoint is not null &&
            (media.LastKnownContentKind != resolution.Descriptor.ContentKind ||
             media.SourceKind != resolution.Descriptor.SourceKind ||
             !WallpaperSourceIdentifier.AreEqual(
                 media.SourceKind, media.SourceIdentifier, resolution.CanonicalReference.SourceIdentifier)))
        {
            throw new WallpaperSourceCapabilityException(
                "The active wallpaper source changed while reacquiring its lease.");
        }

        var (_, security) = LocateVerifiedPackage();
        attempt.SetIdentity(security.Identity!);
        if (attempt.PendingLease is not null)
        {
            return null;
        }

        try
        {
            if (projectProvider is not null)
            {
                var projectLease = await projectProvider
                    .AcquireProjectLeaseAsync(
                        resolution.CanonicalReference,
                        attempt.CallerCancellation)
                    .ConfigureAwait(false);
                try
                {
                    attempt.AcceptPendingProjectLease(resolution, projectLease);
                }
                catch
                {
                    await projectLease.DisposeAsync().ConfigureAwait(false);
                    throw;
                }

                return null;
            }

            var lease = await (directMediaProvider ??
                    throw new WallpaperSourceCapabilityException(
                        "The direct wallpaper provider capability was not selected."))
                .AcquireDirectMediaLeaseAsync(
                    resolution.CanonicalReference,
                    attempt.CallerCancellation)
                .ConfigureAwait(false);
            try
            {
                var acquiredResolution = new WallpaperSourceResolution(
                    lease.Reference,
                    resolution.Descriptor,
                    lease.Metadata);
                if (acquiredResolution.CanonicalReference.MediaId !=
                    resolution.CanonicalReference.MediaId)
                {
                    throw new WallpaperSourceCapabilityException(
                        "The direct media provider acquired a different source identity.");
                }

                attempt.AcceptPendingLease(lease);
            }
            catch
            {
                await lease.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            return null;
        }
        catch (OperationCanceledException) when (attempt.CallerCancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return CompleteMediaPreparationFailure(attempt, exception);
        }
    }

    private RuntimeActivationResult CompleteMediaPreparationFailure(
        ActivationAttemptContext attempt,
        Exception exception)
    {
        var error = RuntimeError("media-lease-unavailable", exception);
        var stillActive = attempt.PreviousSurface.Kind == WallpaperRuntimeSurfaceKind.MediaActive ||
            attempt.PreviousSurface.Region is not null;
        var fallbackSurface = stillActive
            ? attempt.PreviousSurface
            : WallpaperRuntimeSurface.Disconnected(error);
        _injectionMonitor.ResumeActiveObservation();
        Volatile.Write(ref _surface, fallbackSurface);
        Publish(
            stillActive
                ? (_paused
                    ? WallpaperRuntimePhase.Paused
                    : WallpaperRuntimePhase.Active)
                : WallpaperRuntimePhase.Idle,
            "The saved media could not be reacquired; the previous runtime state was preserved.",
            attempt.Request.Revision);
        return RuntimeActivationResult.SavedButNotActivated(
            attempt.Request.Revision,
            fallbackSurface,
            attempt.PreviousActiveSnapshot,
            error);
    }

    private async Task ValidateOwnedProcessAsync(ActivationAttemptContext attempt)
    {
        var identity = attempt.RequireIdentity();
        _injectionMonitor.CaptureSecurity(CodexSecurityResult.InProgress(
            CodexSecurityStage.ProcessIdentity,
            "Validating the activated Codex process.",
            identity));
        var processes = await _processSource
            .GetProcessesAsync(attempt.CallerCancellation)
            .ConfigureAwait(false);
        var reviewedProcesses = processes
            .Where(process => IsReviewedCodexProcess(process, identity))
            .ToArray();
        var activationProcessIsRunning = _hasActivationProcess &&
            _activationProcessId != 0 &&
            reviewedProcesses.Any(process =>
                process.ProcessId == _activationProcessId &&
                (_activationProcessStartTimeUtc is null ||
                 process.StartTimeUtc == _activationProcessStartTimeUtc));
        if (_hasActivationProcess && !activationProcessIsRunning)
        {
            try
            {
                await StopInjectedContentAndMediaAsync(CancellationToken.None)
                    .ConfigureAwait(false);
            }
            finally
            {
                _hasActivationProcess = false;
                _activationProcessId = 0;
                _activationProcessStartTimeUtc = null;
                _endpoint = null;
            }
        }

        if (attempt.RequiredEndpoint?.Candidate is { } required)
        {
            var changedOwner = _hasActivationProcess && (_activationProcessId != required.ProcessId ||
                _activationProcessStartTimeUtc != required.StartTimeUtc);
            if (changedOwner || !reviewedProcesses.Any(process =>
                    process.ProcessId == required.ProcessId && process.StartTimeUtc == required.StartTimeUtc &&
                    process.PackageFullName == required.PackageFullName))
            {
                throw new CodexAlreadyRunningException();
            }
        }

        if ((!_hasActivationProcess || attempt.RequiredEndpoint is not null) && reviewedProcesses.Length != 0)
        {
            // A companion restart must not require restarting an already debuggable Codex.
            // Discovery proves the official package, live listener ownership and page route.
            var discovery = await _endpointDiscovery
                .DiscoverAsync(identity, attempt.CallerCancellation)
                .ConfigureAwait(false);
            var existing = discovery.Endpoints.Where(endpoint => reviewedProcesses.Any(process =>
                process.ProcessId == endpoint.Candidate.ProcessId &&
                process.StartTimeUtc == endpoint.Candidate.StartTimeUtc)).ToArray();
            if (existing.Length > 1)
            {
                throw new AmbiguousCdpEndpointException();
            }

            if (existing.Length == 1)
            {
                if (attempt.RequiredEndpoint is { } expected &&
                    (discovery.Endpoints.Count != 1 || !MatchesRecoveryEndpoint(expected, existing[0])))
                {
                    throw new CodexAlreadyRunningException();
                }

                _endpoint = existing[0];
                _activationProcessId = checked((uint)_endpoint.Candidate.ProcessId);
                _activationProcessStartTimeUtc = _endpoint.Candidate.StartTimeUtc;
                _hasActivationProcess = true;
                return;
            }

            _injectionMonitor.CaptureSecurity(CodexSecurityResult.Rejected(
                CodexSecurityStage.ProcessIdentity,
                CodexSecurityFailureCode.ProcessIdentityMismatch,
                "The running Codex process does not expose a verified debugging endpoint.",
                identity));
            throw new CodexAlreadyRunningException();
        }
    }

    private async Task EnsureEndpointAsync(ActivationAttemptContext attempt)
    {
        var request = attempt.Request;
        var identity = attempt.RequireIdentity();
        if (attempt.RequiredEndpoint is not null)
        {
            // Recovery can only consume the unique endpoint revalidated immediately above.
            // Never fall through to the application activation manager, even during a race.
            if (!_hasActivationProcess || _endpoint is null)
            {
                throw new CodexAlreadyRunningException();
            }

            return;
        }

        if (!_hasActivationProcess && !_injectionSession.IsActive)
        {
            Publish(
                WallpaperRuntimePhase.LaunchingCodex,
                "Launching the reviewed Codex MSIX app.",
                request.Revision);
            var activation = _activationManager.Activate(identity, RemoteDebuggingArguments);
            _activationProcessId = activation.ProcessId;
            _activationProcessStartTimeUtc = null;
            _hasActivationProcess = true;
        }

        if (_endpoint is null || !_injectionSession.IsActive)
        {
            _injectionMonitor.CaptureSecurity(CodexSecurityResult.InProgress(
                CodexSecurityStage.LoopbackEndpoint,
                "Validating the Codex loopback debugging endpoint.",
                identity));
            Publish(
                WallpaperRuntimePhase.DiscoveringEndpoint,
                "Waiting for Codex to publish its loopback debugging endpoint.",
                request.Revision);
            _endpoint = await DiscoverSingleEndpointAsync(
                    identity,
                    attempt.CallerCancellation)
                .ConfigureAwait(false);
            _activationProcessStartTimeUtc = _endpoint.Candidate.StartTimeUtc;
        }
    }

    private async Task<RuntimeActivationResult> ApplyAndCommitMediaAsync(
        ActivationAttemptContext attempt, bool profileSwitch)
    {
        var request = attempt.Request;
        var identity = attempt.RequireIdentity();
        var media = request.Media ??
            throw new InvalidOperationException(
                "A media activation attempt requires a canonical media reference.");
        var endpoint = _endpoint ??
            throw new InvalidOperationException(
                "No verified Codex endpoint is available for media activation.");
        _injectionMonitor.CaptureSecurity(CodexSecurityResult.InProgress(
            CodexSecurityStage.TargetValidation,
            "Validating the unique Codex work-page target.",
            identity));
        Publish(
            WallpaperRuntimePhase.Applying,
            "Applying the wallpaper to the reviewed Codex page.",
            request.Revision);
        if (attempt.DynamicResolution is { } dynamicResolution)
        {
            return await ApplyAndCommitDynamicMediaAsync(
                    attempt,
                    identity,
                    endpoint,
                    dynamicResolution,
                    media)
                .ConfigureAwait(false);
        }

        var mediaLease = attempt.RequirePendingLease();
        var generation = checked(++_generation);
        attempt.SetGeneration(generation);
        var injectionOptions = CreateInjectionOptions(
            generation,
            mediaLease,
            request.GlobalProfile,
            request.SettingsSnapshot.AutomaticReadability);
        _injectionMonitor.BeginCapabilityObservation(injectionOptions.Generation);
        attempt.MarkRuntimeMutationStarted();
        StopRegionSwitching();
        try
        {
            await _injectionSession
                .ApplyAsync(endpoint, injectionOptions, attempt.CallerCancellation)
                .ConfigureAwait(false);
        }
        catch (WallpaperMediaLoadException exception) when (
            profileSwitch && attempt.RequiredEndpoint is not null &&
            attempt.PreviousSurface.Region is null && attempt.PreviousActiveSnapshot is { } previous &&
            _playbackPool.ActiveLease is DirectMediaActiveWallpaperLease pinned &&
            pinned.Generation == attempt.PreviousSurface.Generation &&
            pinned.MediaLease.Reference.MediaId == attempt.PreviousSurface.MediaId &&
            _injectionMonitor.IsActiveGeneration(pinned.Generation))
        {
            return await RestorePreviousMediaAsync(attempt, previous, pinned, exception).ConfigureAwait(false);
        }

        _injectionMonitor.CaptureSecurity(CodexSecurityResult.Verified(
            identity,
            CodexSecurityStage.TargetValidation,
            "The package, process, endpoint and unique Codex target passed security validation."));

        var leaseToActivate = attempt.PromotePendingDirectLease(generation);
        var ownership = await TransferPlaybackOwnershipAsync(attempt, leaseToActivate)
            .ConfigureAwait(false);
        StopObservingActiveDynamicCompatibility();

        // Pause belongs to one injected media generation. A replacement starts from its
        // own default playback state and must not inherit a stale pause from the prior video.
        _injectionMonitor.MarkActive(injectionOptions.Generation);
        _paused = false;
        var activeSnapshot = request.SettingsSnapshot.CreateSnapshot();
        var surface = WallpaperRuntimeSurface.MediaActive(
            injectionOptions.Generation,
            media.MediaId,
            ownership);
        Volatile.Write(ref _activeSnapshot, activeSnapshot);
        Volatile.Write(ref _surface, surface);
        Publish(
            WallpaperRuntimePhase.Active,
            "Wallpaper is active.",
            request.Revision);
        return RuntimeActivationResult.MediaActive(
            request.Revision,
            activeSnapshot,
            surface);
    }

    // A decoder error closes the failed page session before reporting it. The old
    // lease is still pinned until ownership transfer. Reinstall it once so the
    // playlist can skip this item without launching Codex or following a new page.
    private async Task<RuntimeActivationResult> RestorePreviousMediaAsync(
        ActivationAttemptContext attempt,
        SettingsV3 previous,
        DirectMediaActiveWallpaperLease pinned,
        WallpaperMediaLoadException exception)
    {
        if (await attempt.TryDisposePendingLeaseAsync().ConfigureAwait(false) is { } failure)
        {
            throw new InvalidOperationException("The failed wallpaper could not be released.", failure);
        }

        attempt.CallerCancellation.ThrowIfCancellationRequested();
        await ValidateOwnedProcessAsync(attempt).ConfigureAwait(false);
        await EnsureEndpointAsync(attempt).ConfigureAwait(false);
        var identity = attempt.RequireIdentity();
        _injectionMonitor.ResumeActiveObservation();
        _injectionMonitor.CaptureSecurity(CodexSecurityResult.InProgress(
            CodexSecurityStage.TargetValidation, "Revalidating the previous wallpaper target.", identity));
        var options = CreateInjectionOptions(pinned.Generation, pinned.MediaLease,
            previous.ResolveProfile(SemanticRegion.Global), previous.AutomaticReadability);
        await _injectionSession.ApplyAsync(_endpoint!, options, attempt.CallerCancellation).ConfigureAwait(false);
        _injectionMonitor.CaptureSecurity(CodexSecurityResult.Verified(
            identity, CodexSecurityStage.TargetValidation, "The previous wallpaper target passed validation."));
        Publish(WallpaperRuntimePhase.Active, "The previous wallpaper was restored.", attempt.Request.Revision);
        return RuntimeActivationResult.Failed(attempt.Request.Revision, attempt.PreviousSurface, previous,
            RuntimeError("profile-media-unavailable", exception));
    }

    private async Task<RuntimeActivationResult> ApplyAndCommitDynamicMediaAsync(
        ActivationAttemptContext attempt,
        VerifiedCodexIdentity identity,
        VerifiedCdpEndpoint endpoint,
        WallpaperSourceResolution resolution,
        MediaReference media)
    {
        var factory = _dynamicActivationFactory ??
            throw new WallpaperRendererUnavailableException(resolution.Descriptor);
        var generation = checked(++_generation);
        attempt.SetGeneration(generation);
        _injectionMonitor.BeginCapabilityObservation(generation);
        var activationRequest = new DynamicWallpaperActivationRequest(
            generation,
            endpoint,
            resolution,
            attempt.Request.GlobalProfile,
            attempt.MutationSignal)
        {
            ResumeProfile = attempt.ResumeProfile,
            AutomaticReadability = attempt.Request.SettingsSnapshot.AutomaticReadability,
        };
        DynamicWallpaperActivationResult activation;
        try
        {
            activation = await factory
                .ActivateAsync(
                    activationRequest,
                    attempt.RequirePendingProjectLease(),
                    attempt.CallerCancellation)
                .ConfigureAwait(false);
        }
        catch (DynamicWallpaperUnavailableException exception)
            when (!attempt.RuntimeMutationStarted)
        {
            var disposalFailure = await attempt
                .TryDisposePendingLeaseAsync()
                .ConfigureAwait(false);
            if (disposalFailure is not null)
            {
                throw new AggregateException(
                    "Dynamic wallpaper startup and project lease cleanup both failed.",
                    exception,
                    disposalFailure);
            }

            return CompleteMediaPreparationFailure(attempt, exception);
        }

        var prepared = activation.Lease;
        attempt.MarkRuntimeMutationStarted();
        try
        {
            _ = attempt.AcceptPreparedDynamicLease(prepared, generation);
        }
        catch
        {
            await prepared.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        _injectionMonitor.CaptureSecurity(CodexSecurityResult.Verified(
            identity,
            CodexSecurityStage.TargetValidation,
            "The package, process, endpoint and unique Codex target passed security validation."));
        // The stream owns a new page generation. The previous direct heartbeat would
        // otherwise keep probing the page and trying to reinstall its obsolete upload.
        // Keep it alive through dynamic preparation so a pre-publication failure is safe.
        if (_injectionSession.IsActive || _regionRun is not null)
        {
            StopRegionSwitching();
            await _injectionSession.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }

        var ownership = await TransferPlaybackOwnershipAsync(attempt, prepared)
            .ConfigureAwait(false);
        ObserveActiveDynamicCompatibility(prepared, activation, generation);
        _injectionMonitor.MarkActive(generation);
        _paused = false;
        var activeSnapshot = attempt.Request.SettingsSnapshot.CreateSnapshot();
        var surface = WallpaperRuntimeSurface.MediaActive(
            generation,
            media.MediaId,
            ownership);
        Volatile.Write(ref _activeSnapshot, activeSnapshot);
        Volatile.Write(ref _surface, surface);
        ObserveActiveWallpaperHealth(prepared, ownership);
        Publish(
            WallpaperRuntimePhase.Active,
            "Dynamic wallpaper is active.",
            attempt.Request.Revision);
        return RuntimeActivationResult.MediaActive(
            attempt.Request.Revision,
            activeSnapshot,
            surface);
    }

    private async Task<PlaybackOwnershipToken> TransferPlaybackOwnershipAsync(
        ActivationAttemptContext attempt,
        IActiveWallpaperLease leaseToActivate)
    {
        var ownership = attempt.BeginPlaybackTransfer();
        var transferConfirmed = false;
        try
        {
            await _playbackPool
                .ActivateOwnedAsync(
                    leaseToActivate,
                    ownership,
                    attempt.CallerCancellation)
                .ConfigureAwait(false);
        }
        finally
        {
            transferConfirmed = attempt.ObservePlaybackPublication(_playbackPool);
            if (attempt.PlaybackLeasePublished)
            {
                _activePlaybackOwnership = attempt.ObservedPlaybackOwnership;
            }
        }

        if (!transferConfirmed)
        {
            throw new InvalidOperationException(
                "The playback pool did not publish the transferred lease under the requested ownership token.");
        }

        return ownership;
    }

    private async Task<RuntimeActivationResult> CompleteTerminatedActivationAsync(
        ActivationAttemptContext attempt,
        Exception exception,
        ActivationTerminationKind terminationKind)
    {
        CaptureTerminalSecurityResult(exception, attempt.Identity);
        var shouldStopRuntime =
            terminationKind == ActivationTerminationKind.Failed ||
            attempt.RuntimeMutationStarted ||
            _injectionMonitor.Compatibility.Security.Status == CodexSecurityStatus.Rejected;
        var cleanup = await CleanupActivationAttemptAsync(attempt, shouldStopRuntime)
            .ConfigureAwait(false);
        return terminationKind == ActivationTerminationKind.Canceled
            ? CompleteCanceledActivation(attempt, cleanup)
            : CompleteFailedActivation(attempt, exception, cleanup);
    }

    private async Task<ActivationCleanupResult> CleanupActivationAttemptAsync(
        ActivationAttemptContext attempt,
        bool shouldStopRuntime)
    {
        Exception? safetyCleanupFailure = null;
        var runtimeCleanupCompleted = false;
        if (shouldStopRuntime)
        {
            try
            {
                await StopInjectedContentAndMediaAsync(CancellationToken.None)
                    .ConfigureAwait(false);
                runtimeCleanupCompleted = true;
            }
            catch (Exception cleanupException)
            {
                safetyCleanupFailure = cleanupException;
            }
        }

        var pendingLeaseDisposalFailure = await attempt
            .TryDisposePendingLeaseAsync()
            .ConfigureAwait(false);
        if (pendingLeaseDisposalFailure is not null)
        {
            if (_retainedAttemptCleanup is not null)
            {
                throw new InvalidOperationException(
                    "A prior pending wallpaper cleanup must finish before another owner can be retained.");
            }

            _retainedAttemptCleanup = attempt.TakePendingCleanupOwner() ??
                throw new InvalidOperationException(
                    "Pending wallpaper cleanup failed without retaining its resource ownership.");
        }

        return new ActivationCleanupResult(
            runtimeCleanupCompleted,
            safetyCleanupFailure,
            pendingLeaseDisposalFailure);
    }

    private RuntimeActivationResult CompleteCanceledActivation(
        ActivationAttemptContext attempt,
        ActivationCleanupResult cleanup)
    {
        var failure = cleanup.SafetyCleanupFailure ?? cleanup.PendingLeaseDisposalFailure;
        if (failure is not null)
        {
            var error = RuntimeError("activation-cancel-cleanup-failed", failure);
            var surface = CreateFaultedSurface(error);
            Volatile.Write(ref _activeSnapshot, null);
            Volatile.Write(ref _surface, surface);
            _activePlaybackOwnership = surface.PlaybackOwnership;
            Publish(
                WallpaperRuntimePhase.Faulted,
                "The wallpaper operation was cancelled and cleanup could not be confirmed.",
                attempt.Request.Revision);
            return RuntimeActivationResult.Canceled(
                attempt.Request.Revision,
                surface);
        }

        var canceledSurface = cleanup.RuntimeCleanupCompleted
            ? WallpaperRuntimeSurface.Official()
            : attempt.PreviousSurface;
        var canceledActive = cleanup.RuntimeCleanupCompleted
            ? null
            : attempt.PreviousActiveSnapshot;
        _injectionMonitor.ResumeActiveObservation();
        Volatile.Write(ref _activeSnapshot, canceledActive);
        Volatile.Write(ref _surface, canceledSurface);
        Publish(
            cleanup.RuntimeCleanupCompleted ||
            canceledSurface.Kind != WallpaperRuntimeSurfaceKind.MediaActive && canceledSurface.Region is null
                ? WallpaperRuntimePhase.Idle
                : (_paused
                    ? WallpaperRuntimePhase.Paused
                    : WallpaperRuntimePhase.Active),
            "The wallpaper operation was cancelled.",
            attempt.Request.Revision);
        return RuntimeActivationResult.Canceled(
            attempt.Request.Revision,
            canceledSurface,
            canceledActive);
    }

    private RuntimeActivationResult CompleteFailedActivation(
        ActivationAttemptContext attempt,
        Exception exception,
        ActivationCleanupResult cleanup)
    {
        var terminalException =
            cleanup.SafetyCleanupFailure is null &&
            cleanup.PendingLeaseDisposalFailure is null
                ? exception
                : new AggregateException(
                    "The wallpaper operation and one or more safety cleanup steps failed.",
                    new[]
                    {
                        exception,
                        cleanup.SafetyCleanupFailure,
                        cleanup.PendingLeaseDisposalFailure,
                    }.OfType<Exception>());
        var runtimeError = RuntimeError("activation-failed", terminalException);
        var faultedSurface = CreateFaultedSurface(runtimeError);
        Volatile.Write(ref _activeSnapshot, null);
        Volatile.Write(ref _surface, faultedSurface);
        _activePlaybackOwnership = faultedSurface.PlaybackOwnership;
        Publish(
            WallpaperRuntimePhase.Faulted,
            exception.Message,
            attempt.Request.Revision);
        return RuntimeActivationResult.Failed(
            attempt.Request.Revision,
            faultedSurface,
            activeSnapshot: null,
            error: runtimeError);
    }

    public async Task<RuntimeActivationResult?> TryPromoteActiveSnapshotAsync(
        RuntimeActivationRequest request,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(request);
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await ReleaseRetainedAttemptCleanupAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var currentSnapshot = ActiveSnapshot;
            var currentSurface = Surface;
            if (currentSnapshot is null ||
                (_endpoint is not null && _processSource is ICodexProcessExitVerifier verifier &&
                 verifier.HasExited(_endpoint.Candidate)) ||
                (!request.IsOfficial && !request.SettingsSnapshot.AcceptedCdpRisk) ||
                !SettingsV3Comparer.RuntimeEquivalent(
                    currentSnapshot,
                    request.SettingsSnapshot))
            {
                return null;
            }

            if (request.UsesRegionSwitching)
            {
                return TryPromoteRegionSnapshot(request, currentSurface);
            }

            // A manual Apply that no longer needs observation must release
            // the observer retained through a temporary Global selection.
            if (currentSurface.Region is not null)
            {
                return null;
            }

            var promotedSnapshot = request.SettingsSnapshot.CreateSnapshot();
            RuntimeActivationResult result;
            if (request.IsOfficial)
            {
                if (currentSurface.Kind != WallpaperRuntimeSurfaceKind.Official ||
                    request.LaunchMode == RuntimeLaunchMode.EnhancedShortcut)
                {
                    return null;
                }

                Volatile.Write(ref _activeSnapshot, promotedSnapshot);
                _activeRevision = request.Revision;
                Publish(
                    WallpaperRuntimePhase.Idle,
                    "The official background snapshot is current.",
                    request.Revision);
                result = RuntimeActivationResult.Official(
                    request.Revision,
                    promotedSnapshot,
                    currentSurface);
            }
            else
            {
                if (currentSurface.Kind != WallpaperRuntimeSurfaceKind.MediaActive ||
                    currentSurface.Generation is not { } generation ||
                    currentSurface.PlaybackOwnership is not { } ownership ||
                    _activePlaybackOwnership != ownership ||
                    !IsActive)
                {
                    return null;
                }

                // Apply lets the user retry after a load spike. A shortcut or a
                // paused stream must keep its existing playback state.
                if (request.LaunchMode == RuntimeLaunchMode.ManualApply && !_paused &&
                    _playbackPool.ActiveLease is IDynamicWallpaperQualityStatus { IsBelowRequestedQuality: true })
                {
                    return null;
                }

                var promotedSurface = WallpaperRuntimeSurface.MediaActive(
                    generation,
                    request.Media!.MediaId,
                    ownership);
                Volatile.Write(ref _activeSnapshot, promotedSnapshot);
                Volatile.Write(ref _surface, promotedSurface);
                _activeRevision = request.Revision;
                Publish(
                    _paused
                        ? WallpaperRuntimePhase.Paused
                        : WallpaperRuntimePhase.Active,
                    _paused
                        ? "Wallpaper remains active and paused."
                        : "Wallpaper remains active.",
                    request.Revision);
                result = RuntimeActivationResult.MediaActive(
                    request.Revision,
                    promotedSnapshot,
                    promotedSurface);
            }

            return result;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task<RuntimeActivationResult> ApplyOfficialAsync(
        RuntimeActivationRequest request,
        CancellationToken cancellationToken)
    {
        if (request.LaunchMode == RuntimeLaunchMode.EnhancedShortcut)
        {
            var (_, security) = LocateVerifiedPackage();
            var identity = security.Identity!;
            Publish(
                WallpaperRuntimePhase.LaunchingCodex,
                "Launching the reviewed Codex MSIX app with its official background.",
                request.Revision);
            _ = _activationManager.Activate(identity);
        }

        Publish(
            WallpaperRuntimePhase.Stopping,
            "Removing owned wallpaper content.",
            request.Revision);
        await StopInjectedContentAndMediaAsync(cancellationToken).ConfigureAwait(false);

        var activeSnapshot = request.SettingsSnapshot.CreateSnapshot();
        var surface = WallpaperRuntimeSurface.Official();
        Volatile.Write(ref _activeSnapshot, activeSnapshot);
        Volatile.Write(ref _surface, surface);
        _activePlaybackOwnership = null;
        _paused = false;
        Publish(
            WallpaperRuntimePhase.Idle,
            "The official Codex background is selected.",
            request.Revision);
        return RuntimeActivationResult.Official(
            request.Revision,
            activeSnapshot,
            surface);
    }

    private (InstalledCodexPackage Package, CodexSecurityResult Security)
        LocateVerifiedPackage()
    {
        InstalledCodexPackage installedPackage;
        try
        {
            installedPackage = _packageLocator.Locate();
        }
        catch (CodexPackageDiscoveryException exception)
        {
            var discoveryFailure = CodexSecurityResult.Rejected(
                CodexSecurityStage.PackageIdentity,
                CodexSecurityFailureCode.PackageDiscoveryFailed,
                "The reviewed official Codex package could not be discovered.");
            _injectionMonitor.CaptureSecurity(discoveryFailure);
            throw new CodexSecurityValidationException(
                discoveryFailure,
                exception);
        }

        _injectionMonitor.CaptureCodexVersion(installedPackage.Descriptor.Version);
        var security = CodexSecurityValidator.Validate(
            installedPackage.Descriptor,
            CodexRuntimeDescriptor.Current);
        _injectionMonitor.CaptureSecurity(security);
        if (!security.IsVerified)
        {
            throw new CodexSecurityValidationException(security);
        }

        return (installedPackage, security);
    }

    public async Task SetPausedAsync(bool paused, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await ReleaseRetainedAttemptCleanupAsync().ConfigureAwait(false);
            if (!IsActive)
            {
                throw new WallpaperNotActiveException();
            }

            var activeLease = _playbackPool.ActiveLease;
            if (activeLease is IPausableActiveWallpaperLease pausable)
            {
                await pausable.SetPausedAsync(paused, cancellationToken).ConfigureAwait(false);
            }
            else if (activeLease is DirectMediaActiveWallpaperLease)
            {
                await _injectionSession
                    .SetPausedAsync(paused, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                throw new WallpaperSourceCapabilityException(
                    "The active wallpaper lifetime does not expose a pause contract.");
            }

            _paused = paused;
            Publish(
                paused ? WallpaperRuntimePhase.Paused : WallpaperRuntimePhase.Active,
                paused ? "Wallpaper video playback is paused." : "Wallpaper is active.",
                _activeRevision);
        }
        catch (Exception exception)
        {
            Publish(WallpaperRuntimePhase.Faulted, exception.Message, _activeRevision);
            throw;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<RuntimeActivationResult> RestoreOfficialAsync(
        long revision,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(revision);
        await EnterStopAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await ReleaseRetainedAttemptCleanupAsync().ConfigureAwait(false);
            Publish(
                WallpaperRuntimePhase.Stopping,
                "Removing owned wallpaper content.",
                revision);
            await StopInjectedContentAndMediaAsync(cancellationToken).ConfigureAwait(false);
            var surface = WallpaperRuntimeSurface.Official();
            Volatile.Write(ref _activeSnapshot, null);
            Volatile.Write(ref _surface, surface);
            _activePlaybackOwnership = null;
            _activeRevision = revision;
            Publish(
                WallpaperRuntimePhase.Idle,
                "The official Codex background has been restored.",
                revision);
            return RuntimeActivationResult.Canceled(revision, surface);
        }
        catch (Exception exception)
        {
            var error = RuntimeError("restore-official-failed", exception);
            var surface = CreateFaultedSurface(error);
            Volatile.Write(ref _surface, surface);
            _activePlaybackOwnership = surface.PlaybackOwnership;
            Publish(WallpaperRuntimePhase.Faulted, exception.Message, revision);
            return RuntimeActivationResult.Failed(
                revision,
                surface,
                ActiveSnapshot,
                error);
        }
        finally
        {
            _paused = false;
            _operationGate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeSync)
        {
            if (Volatile.Read(ref _disposeCompleted) != 0)
            {
                return ValueTask.CompletedTask;
            }

            if (_disposeAttemptTask is null || _disposeAttemptTask.IsCompleted)
            {
                _disposeAttemptTask = DisposeAttemptAsync();
            }

            return new ValueTask(_disposeAttemptTask);
        }
    }

    private async Task DisposeAttemptAsync()
    {
        Volatile.Write(ref _disposed, 1);
        var failures = new List<Exception>();
        if (!_disposeInjectionObservationStopped)
        {
            _disposeInjectionFaultTask ??= _injectionMonitor.StopObserving();
            try
            {
                await _disposeInjectionFaultTask.ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
            finally
            {
                _disposeInjectionObservationStopped = true;
            }
        }

        await EnterStopAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            Publish(WallpaperRuntimePhase.Stopping, "Removing owned wallpaper content.");
            try
            {
                await ReleaseRetainedAttemptCleanupAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }

            if (!_disposeRuntimeCleanupCompleted &&
                !_disposeInjectionSessionCompleted &&
                !_disposePlaybackPoolCompleted)
            {
                try
                {
                    await StopInjectedContentAndMediaAsync(CancellationToken.None)
                        .ConfigureAwait(false);
                    _disposeRuntimeCleanupCompleted = true;
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
            }

            if (!_disposeInjectionSessionCompleted)
            {
                try
                {
                    await _injectionSession.DisposeAsync().ConfigureAwait(false);
                    _disposeInjectionSessionCompleted = true;
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
            }

            if (!_disposePlaybackPoolCompleted)
            {
                try
                {
                    await _playbackPool.DisposeAsync().ConfigureAwait(false);
                    _disposePlaybackPoolCompleted = true;
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
            }

            if (_disposeInjectionSessionCompleted && _disposePlaybackPoolCompleted)
            {
                _disposeRuntimeCleanupCompleted = true;
            }

            if (!_disposeDynamicFactoryCompleted &&
                _retainedAttemptCleanup is null &&
                _disposeRuntimeCleanupCompleted)
            {
                try
                {
                    if (_ownedDynamicActivationFactory is not null)
                    {
                        await _ownedDynamicActivationFactory.DisposeAsync().ConfigureAwait(false);
                    }

                    _disposeDynamicFactoryCompleted = true;
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
            }

            if (!_disposeTransportCompleted &&
                _disposeDynamicFactoryCompleted &&
                _retainedAttemptCleanup is null)
            {
                try
                {
                    _ownedTransport?.Dispose();
                    _disposeTransportCompleted = true;
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
            }

            var cleanupCompleted =
                _retainedAttemptCleanup is null &&
                _disposeRuntimeCleanupCompleted &&
                _disposeInjectionSessionCompleted &&
                _disposePlaybackPoolCompleted &&
                _disposeDynamicFactoryCompleted &&
                _disposeTransportCompleted;
            if (failures.Count == 0 && !cleanupCompleted)
            {
                failures.Add(new InvalidOperationException(
                    "Wallpaper runtime disposal did not complete every ownership boundary."));
            }

            if (failures.Count == 0)
            {
                _hasActivationProcess = false;
                _activationProcessId = 0;
                _activationProcessStartTimeUtc = null;
                _endpoint = null;
                _paused = false;
                _activePlaybackOwnership = null;
                Volatile.Write(ref _activeSnapshot, null);
                Volatile.Write(
                    ref _surface,
                    WallpaperRuntimeSurface.Disconnected(
                        new WallpaperRuntimeError(
                            "runtime-disposed",
                            "Wallpaper runtime is disposed.")));
                Volatile.Write(ref _disposeCompleted, 1);
                Publish(WallpaperRuntimePhase.Disposed, "Wallpaper runtime is disposed.");
            }
            else
            {
                Publish(
                    WallpaperRuntimePhase.Faulted,
                    "Wallpaper runtime disposal is incomplete and retained resources will be retried.");
            }
        }
        finally
        {
            _operationGate.Release();
        }

        ThrowCollectedExceptions("One or more wallpaper resources could not be disposed.", failures);
    }

    private async ValueTask ReleaseRetainedAttemptCleanupAsync()
    {
        var retainedCleanup = _retainedAttemptCleanup;
        if (retainedCleanup is null)
        {
            return;
        }

        try
        {
            await retainedCleanup.DisposeAsync().ConfigureAwait(false);
            _retainedAttemptCleanup = null;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                "A retained wallpaper resource could not be released before the next operation.",
                exception);
        }
    }

    private async Task<VerifiedCdpEndpoint> DiscoverSingleEndpointAsync(
        VerifiedCodexIdentity identity,
        CancellationToken cancellationToken)
    {
        using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCancellation.CancelAfter(_options.DiscoveryTimeout);
        (CodexSecurityStage Stage, CodexSecurityFailureCode FailureCode)?
            lastDeterministicRejection = null;

        try
        {
            while (true)
            {
                var result = await _endpointDiscovery
                    .DiscoverAsync(identity, timeoutCancellation.Token)
                    .ConfigureAwait(false);
                var deterministicRejection = SelectDeterministicDiscoveryRejection(
                    result.Rejections);
                if (deterministicRejection is not null)
                {
                    lastDeterministicRejection = deterministicRejection;
                }

                var activatedMatches = result.Endpoints
                    .Where(endpoint =>
                        endpoint.Candidate.ProcessId == _activationProcessId &&
                        (_activationProcessStartTimeUtc is null ||
                         endpoint.Candidate.StartTimeUtc == _activationProcessStartTimeUtc))
                    .ToArray();
                if (activatedMatches.Length == 1)
                {
                    return activatedMatches[0];
                }

                if (activatedMatches.Length > 1)
                {
                    throw new AmbiguousCdpEndpointException();
                }

                await Task.Delay(_options.DiscoveryInterval, timeoutCancellation.Token)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw lastDeterministicRejection is { } rejection
                ? new CdpEndpointTimeoutException(
                    _options.DiscoveryTimeout,
                    rejection.Stage,
                    rejection.FailureCode)
                : new CdpEndpointTimeoutException(_options.DiscoveryTimeout);
        }
    }

    private (CodexSecurityStage Stage, CodexSecurityFailureCode FailureCode)?
        SelectDeterministicDiscoveryRejection(
            IReadOnlyList<CdpEndpointProbe> rejections)
    {
        ArgumentNullException.ThrowIfNull(rejections);
        // Prefer the rejection that reached the furthest security boundary. The secondary
        // typed-code ordering keeps the result deterministic when several ports fail at the
        // same boundary; free-form probe details never participate or leave the process.
        var mapped = rejections
            .Where(probe =>
                probe is not null &&
                probe.Candidate.ProcessId == _activationProcessId &&
                (_activationProcessStartTimeUtc is null ||
                 probe.Candidate.StartTimeUtc == _activationProcessStartTimeUtc))
            .Select(probe => MapDiscoveryRejection(probe.Rejection))
            .Where(rejection => rejection is not null)
            .Select(rejection => rejection!.Value)
            .OrderByDescending(rejection => rejection.Stage)
            .ThenByDescending(rejection => rejection.FailureCode)
            .ToArray();
        return mapped.Length == 0 ? null : mapped[0];
    }

    private static (CodexSecurityStage Stage, CodexSecurityFailureCode FailureCode)?
        MapDiscoveryRejection(CdpEndpointRejection rejection) => rejection switch
        {
            CdpEndpointRejection.NonLoopbackEndpoint => (
                CodexSecurityStage.LoopbackEndpoint,
                CodexSecurityFailureCode.NonLoopbackEndpoint),
            CdpEndpointRejection.ProcessIdentityMismatch => (
                CodexSecurityStage.ProcessIdentity,
                CodexSecurityFailureCode.ProcessIdentityMismatch),
            CdpEndpointRejection.Unreachable => (
                CodexSecurityStage.LoopbackEndpoint,
                CodexSecurityFailureCode.EndpointUnreachable),
            CdpEndpointRejection.MalformedResponse => (
                CodexSecurityStage.BrowserHandshake,
                CodexSecurityFailureCode.MalformedCdpResponse),
            CdpEndpointRejection.UnexpectedBrowser => (
                CodexSecurityStage.BrowserHandshake,
                CodexSecurityFailureCode.UnexpectedBrowser),
            CdpEndpointRejection.BrowserSocketMismatch => (
                CodexSecurityStage.BrowserHandshake,
                CodexSecurityFailureCode.BrowserSocketMismatch),
            CdpEndpointRejection.NoCodexTarget => (
                CodexSecurityStage.TargetValidation,
                CodexSecurityFailureCode.NoCodexTarget),
            CdpEndpointRejection.TargetSocketMismatch => (
                CodexSecurityStage.TargetValidation,
                CodexSecurityFailureCode.TargetSocketMismatch),
            _ => null,
        };

    private async Task StopInjectedContentAndMediaAsync(CancellationToken cancellationToken)
    {
        var failures = new List<Exception>();
        StopRegionSwitching();
        StopObservingActiveDynamicCompatibility();
        _injectionMonitor.ClearActive();
        _endpoint = null;
        try
        {
            await _injectionSession.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        try
        {
            // The page must stop consuming the uploaded file before its pinned read lease is
            // released. Caller cancellation cannot interrupt the second half of that sequence.
            if (_activePlaybackOwnership is { } ownership)
            {
                _ = await _playbackPool
                    .ReleaseOwnedAsync(ownership, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            else
            {
                await _playbackPool.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        _paused = false;
        _activePlaybackOwnership = _playbackPool.ActiveOwnership;
        ThrowCollectedExceptions("Wallpaper cleanup failed.", failures);
    }

    private static bool IsReviewedCodexProcess(
        CodexProcessSnapshot process,
        VerifiedCodexIdentity identity) =>
        process.ProcessId > 0 &&
        identity.IsKnownExecutable(process.ExecutableName) &&
        string.Equals(process.PackageFamilyName, identity.PackageFamilyName, StringComparison.Ordinal) &&
        string.Equals(process.PackageFullName, identity.PackageFullName, StringComparison.Ordinal) &&
        process.StartTimeUtc != default &&
        process.SessionId == WindowsCodexProcessSnapshotSource.CurrentSessionId;

    private async Task HandleInjectionHealthFaultAsync(long generation)
    {
        var gateAcquired = false;
        try
        {
            if (_regionRun is { } run && run.Generation == generation)
            {
                run.Interrupt(targetLost: true);
            }

            await _operationGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            gateAcquired = true;
            if (Volatile.Read(ref _disposed) != 0 ||
                !_injectionMonitor.IsActiveGeneration(generation))
            {
                return;
            }

            var interrupted = CaptureInterruptedSession();
            var security = _injectionMonitor.Compatibility.Security;
            if (security.Identity is { } identity)
            {
                _injectionMonitor.CaptureSecurity(CodexSecurityResult.Rejected(
                    CodexSecurityStage.TargetValidation,
                    CodexSecurityFailureCode.TargetRevalidationFailed,
                    "The active Codex target or debugging connection failed revalidation.",
                    identity));
            }

            try
            {
                await StopInjectedContentAndMediaAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception cleanupException)
            {
                // The in-page lease remains the final restoration path after a broken CDP link.
                var cleanupError = RuntimeError("health-cleanup-failed", cleanupException);
                var surface = CreateFaultedSurface(cleanupError);
                Volatile.Write(ref _surface, surface);
                Volatile.Write(ref _activeSnapshot, null);
                _activePlaybackOwnership = surface.PlaybackOwnership;
                Publish(
                    WallpaperRuntimePhase.Faulted,
                    "The wallpaper heartbeat stopped and cleanup could not be confirmed.",
                    _activeRevision,
                    interrupted);
                return;
            }

            _paused = false;
            _activePlaybackOwnership = null;
            Volatile.Write(ref _activeSnapshot, null);
            Volatile.Write(
                ref _surface,
                WallpaperRuntimeSurface.Disconnected(
                    new WallpaperRuntimeError(
                        "runtime-disconnected",
                        "The active Codex target or debugging connection was lost.")));
            Publish(
                WallpaperRuntimePhase.Faulted,
                "The wallpaper heartbeat stopped after repeated target or connection failures.",
                _activeRevision,
                interrupted);
        }
        catch (ObjectDisposedException)
        {
            // Explicit disposal won the race with this background health transition.
        }
        finally
        {
            if (gateAcquired)
            {
                try
                {
                    _operationGate.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Explicit disposal completed after this task acquired the gate.
                }
            }
        }
    }

    private static WallpaperInjectionOptions CreateInjectionOptions(
        long generation,
        IDirectMediaLease mediaLease,
        WallpaperProfile profile,
        bool automaticReadability) => new(
            generation,
            mediaLease.ResolvedPath,
            mediaLease.Metadata.ContentLength,
            mediaLease.Metadata.Kind switch
            {
                MediaKind.Image => WallpaperMediaKind.Image,
                MediaKind.Video => WallpaperMediaKind.Video,
                _ => throw new InvalidOperationException("The validated media has no injectable kind."),
            },
            profile.Fit switch
            {
                WallpaperFit.Cover => WallpaperObjectFit.Cover,
                WallpaperFit.Contain => WallpaperObjectFit.Contain,
                WallpaperFit.Stretch => WallpaperObjectFit.Fill,
                _ => throw new InvalidOperationException("The validated wallpaper fit is not injectable."),
            },
            mediaOpacity: 1,
            glass: new GlassEffectOptions(
                opacity: profile.PanelOpacity,
                blurPixels: profile.BlurPx,
                appearance: profile.Appearance,
                automaticReadability: automaticReadability),
            composition: new WallpaperCompositionOptions(
                profile.FocusX,
                profile.FocusY,
                Math.Min(
                    profile.DarkOverlay,
                    WallpaperCompositionOptions.MaximumOverlayOpacity),
                Math.Min(
                    profile.LightOverlay,
                    WallpaperCompositionOptions.MaximumOverlayOpacity)));

    private void CaptureTerminalSecurityResult(
        Exception exception,
        VerifiedCodexIdentity? identity = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var currentSecurity = _injectionMonitor.Compatibility.Security;
        // Already-terminal results are retained. This also prevents failures after target
        // validation (for example, transferring the validated lease into the playback pool)
        // from rewriting successful security evidence.
        if (currentSecurity.Status != CodexSecurityStatus.InProgress)
        {
            return;
        }

        identity ??= currentSecurity.Identity;
        if (identity is null)
        {
            return;
        }

        var result = exception switch
        {
            OperationCanceledException => CodexSecurityResult.Rejected(
                currentSecurity.Stage,
                CodexSecurityFailureCode.ValidationCanceled,
                "Security validation was canceled before the current stage completed.",
                identity),
            AmbiguousCdpEndpointException => CodexSecurityResult.Rejected(
                CodexSecurityStage.LoopbackEndpoint,
                CodexSecurityFailureCode.AmbiguousEndpoint,
                "More than one verified Codex loopback endpoint was discovered.",
                identity),
            CdpEndpointTimeoutException timeoutException => CodexSecurityResult.Rejected(
                timeoutException.SecurityStage,
                timeoutException.FailureCode,
                timeoutException.FailureCode ==
                    CodexSecurityFailureCode.EndpointDiscoveryTimedOut
                    ? "Codex did not publish one verified loopback endpoint before the timeout."
                    : "Codex endpoint discovery ended with a typed security rejection.",
                identity),
            WallpaperBrowserHandshakeException => CodexSecurityResult.Rejected(
                CodexSecurityStage.BrowserHandshake,
                CodexSecurityFailureCode.EndpointUnreachable,
                "The verified Codex browser WebSocket could not be connected.",
                identity),
            WallpaperTargetAmbiguityException => CodexSecurityResult.Rejected(
                CodexSecurityStage.TargetValidation,
                CodexSecurityFailureCode.AmbiguousTarget,
                "More than one verified Codex work-page target was present.",
                identity),
            FinalPageApplyTimeoutException or
            WallpaperPresentationContractException or
            WallpaperMediaLoadException =>
                CodexSecurityResult.Verified(
                    identity,
                    CodexSecurityStage.TargetValidation,
                    "The unique Codex target passed security validation."),
            WallpaperInjectionException => CodexSecurityResult.Rejected(
                CodexSecurityStage.TargetValidation,
                CodexSecurityFailureCode.NoVerifiedTarget,
                "The verified endpoint did not expose one usable Codex work-page target.",
                identity),
            _ => RejectAtCurrentSecurityStage(identity),
        };

        _injectionMonitor.CaptureSecurity(result);
    }

    private void ObserveActiveWallpaperHealth(
        IActiveWallpaperLease lease,
        PlaybackOwnershipToken ownership)
    {
        if (lease is IActiveWallpaperHealthSource healthSource)
        {
            _ = HandleActiveWallpaperHealthAsync(lease, ownership, healthSource.Completion);
        }
    }

    private void ObserveActiveDynamicCompatibility(
        IActiveWallpaperLease lease,
        DynamicWallpaperActivationResult activation,
        long generation)
    {
        StopObservingActiveDynamicCompatibility();
        var capabilitySource = lease as IWallpaperInjectionCapabilitySource;
        if (capabilitySource is not null)
        {
            Interlocked.Exchange(ref _activeDynamicCapabilitySource, capabilitySource);
            capabilitySource.CapabilitiesChanged += ActiveDynamicWallpaper_CapabilitiesChanged;
        }

        if (!_injectionMonitor.TryCaptureCompatibility(
                generation,
                activation.Presentation,
                activation.Capabilities))
        {
            StopObservingActiveDynamicCompatibility();
            throw new InvalidOperationException(
                "The dynamic wallpaper compatibility observation was superseded before publication.");
        }

        if (capabilitySource is not null &&
            !_injectionMonitor.TryCaptureCompatibility(
                generation,
                capabilitySource.PresentationContract,
                capabilitySource.Capabilities))
        {
            StopObservingActiveDynamicCompatibility();
            throw new InvalidOperationException(
                "The active dynamic compatibility observation was superseded before publication.");
        }
    }

    private void StopObservingActiveDynamicCompatibility()
    {
        var capabilitySource = Interlocked.Exchange(
            ref _activeDynamicCapabilitySource,
            null);
        if (capabilitySource is not null)
        {
            capabilitySource.CapabilitiesChanged -= ActiveDynamicWallpaper_CapabilitiesChanged;
        }
    }

    private void ActiveDynamicWallpaper_CapabilitiesChanged(
        object? sender,
        WallpaperInjectionCapabilitiesChangedEventArgs eventArgs)
    {
        if (!ReferenceEquals(sender, Volatile.Read(ref _activeDynamicCapabilitySource)))
        {
            return;
        }

        _ = _injectionMonitor.TryCaptureCompatibility(
            eventArgs.Generation,
            eventArgs.PresentationContract,
            eventArgs.Current);
    }

    private async Task HandleActiveWallpaperHealthAsync(
        IActiveWallpaperLease lease,
        PlaybackOwnershipToken ownership,
        Task completion)
    {
        Exception failure;
        try
        {
            await completion.ConfigureAwait(false);
            failure = new EndOfStreamException(
                "The active dynamic wallpaper stream ended unexpectedly.");
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        var gateAcquired = false;
        try
        {
            await _operationGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            gateAcquired = true;
            if (Volatile.Read(ref _disposed) != 0 ||
                _playbackPool.ActiveOwnership != ownership ||
                !ReferenceEquals(_playbackPool.ActiveLease, lease))
            {
                return;
            }

            var interrupted = CaptureInterruptedSession(failure);
            try
            {
                await StopInjectedContentAndMediaAsync(CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception cleanupFailure)
            {
                if (interrupted is not null)
                {
                    interrupted = interrupted.RetryPage is not null &&
                        cleanupFailure is DynamicWallpaperPageSessionException { IsCleanupTimeout: true } &&
                        _playbackPool.ActiveOwnership == ownership && ReferenceEquals(_playbackPool.ActiveLease, lease)
                            ? interrupted with { PendingRelease = ownership }
                            : interrupted with { RetryPage = null };
                }

                failure = new AggregateException(
                    "The dynamic wallpaper failed and cleanup could not be confirmed.",
                    failure,
                    cleanupFailure);
            }

            var error = RuntimeError("dynamic-wallpaper-health-failed", failure);
            var surface = CreateFaultedSurface(error);
            Volatile.Write(ref _activeSnapshot, null);
            Volatile.Write(ref _surface, surface);
            _activePlaybackOwnership = surface.PlaybackOwnership;
            _paused = false;
            Publish(
                WallpaperRuntimePhase.Faulted,
                "The dynamic wallpaper stream stopped.",
                _activeRevision,
                interrupted);
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (gateAcquired)
            {
                try
                {
                    _operationGate.Release();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    private CodexSecurityResult RejectAtCurrentSecurityStage(
        VerifiedCodexIdentity identity)
    {
        var stage = _injectionMonitor.Compatibility.Security.Stage;
        return stage switch
        {
            CodexSecurityStage.LoopbackEndpoint or CodexSecurityStage.BrowserHandshake =>
                CodexSecurityResult.Rejected(
                    stage,
                    CodexSecurityFailureCode.EndpointUnreachable,
                    "The verified Codex debugging endpoint could not be used.",
                    identity),
            CodexSecurityStage.TargetValidation => CodexSecurityResult.Rejected(
                stage,
                CodexSecurityFailureCode.TargetRevalidationFailed,
                "The Codex target could not be revalidated.",
                identity),
            _ => CodexSecurityResult.Rejected(
                CodexSecurityStage.ProcessIdentity,
                CodexSecurityFailureCode.NoVerifiedProcess,
                "The activated Codex process could not be verified.",
                identity),
        };
    }

    private static WallpaperRuntimeError RuntimeError(
        string code,
        Exception exception) =>
        WallpaperRuntimeError.FromException(code, exception);

    private WallpaperRuntimeSurface CreateFaultedSurface(
        WallpaperRuntimeError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var activeLease = _playbackPool.ActiveLease;
        var ownership = _playbackPool.ActiveOwnership;
        var mediaId = activeLease switch
        {
            DirectMediaActiveWallpaperLease direct =>
                direct.MediaLease.Reference.MediaId,
            IActiveWallpaperMediaIdentity dynamic => dynamic.MediaId,
            _ => null,
        };
        if (activeLease is null)
        {
            ownership = null;
        }

        var ownsInjection = _injectionSession.IsActive;
        return WallpaperRuntimeSurface.Faulted(
            error,
            generation: ownsInjection && _generation > 0
                ? _generation
                : null,
            mediaId: ownership is not null ? mediaId : null,
            playbackOwnership: ownership,
            ownsInjection);
    }

    private void Publish(
        WallpaperRuntimePhase phase,
        string detail,
        long revision = 0,
        InterruptedCodexSession? interrupted = null)
    {
        var status = new WallpaperRuntimeStatusChangedEventArgs(phase, detail, revision)
        {
            InterruptedSession = interrupted,
        };
        Status = status;
        var handlers = StatusChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (EventHandler<WallpaperRuntimeStatusChangedEventArgs> handler in
                 handlers.GetInvocationList())
        {
            try
            {
                handler(this, status);
            }
            catch (Exception)
            {
                // Status observers cannot be allowed to interrupt lifecycle or safety cleanup.
            }
        }
    }

    private static void ThrowCollectedExceptions(string message, List<Exception> failures)
    {
        if (failures.Count == 0)
        {
            return;
        }

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        throw new AggregateException(message, failures);
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}

public sealed class CdpRiskNotAcceptedException : InvalidOperationException
{
    public CdpRiskNotAcceptedException()
        : base("The local Chromium debugging risk acknowledgement is required.")
    {
    }
}

public sealed class WallpaperNotActiveException : InvalidOperationException
{
    public WallpaperNotActiveException()
        : base("The wallpaper is not active.")
    {
    }
}

public sealed class CodexAlreadyRunningException : InvalidOperationException
{
    public CodexAlreadyRunningException()
        : base("The running Codex instance could not be matched to a verified debugging endpoint.")
    {
    }
}

public sealed class CodexSecurityValidationException : InvalidOperationException
{
    public CodexSecurityValidationException(
        CodexSecurityResult result,
        Exception? innerException = null)
        : base(result?.Reason, innerException)
    {
        Result = result ?? throw new ArgumentNullException(nameof(result));
    }

    public CodexSecurityResult Result { get; }
}

public sealed class AmbiguousCdpEndpointException : InvalidOperationException
{
    public AmbiguousCdpEndpointException()
        : base("More than one verified Codex debugging endpoint was discovered.")
    {
    }
}

public sealed class CdpEndpointTimeoutException : TimeoutException
{
    public CdpEndpointTimeoutException(TimeSpan timeout)
        : this(
            timeout,
            CodexSecurityStage.LoopbackEndpoint,
            CodexSecurityFailureCode.EndpointDiscoveryTimedOut)
    {
    }

    public CdpEndpointTimeoutException(
        TimeSpan timeout,
        CodexSecurityStage securityStage,
        CodexSecurityFailureCode failureCode)
        : base($"Codex did not publish a verified debugging endpoint within {timeout.TotalSeconds:N0} seconds.")
    {
        if (!Enum.IsDefined(securityStage) ||
            securityStage == CodexSecurityStage.None)
        {
            throw new ArgumentOutOfRangeException(nameof(securityStage));
        }

        if (!Enum.IsDefined(failureCode) ||
            failureCode == CodexSecurityFailureCode.None)
        {
            throw new ArgumentOutOfRangeException(nameof(failureCode));
        }

        SecurityStage = securityStage;
        FailureCode = failureCode;
    }

    public CodexSecurityStage SecurityStage { get; }

    public CodexSecurityFailureCode FailureCode { get; }
}

public sealed class SettingsRecoveryRequiredException : InvalidOperationException
{
    public SettingsRecoveryRequiredException(
        SettingsRecoveryReason reason,
        bool hasVersion1Backup)
        : base("Wallpaper settings require explicit recovery before they can be changed.")
    {
        Reason = reason;
        HasVersion1Backup = hasVersion1Backup;
    }

    public SettingsRecoveryReason Reason { get; }

    public bool HasVersion1Backup { get; }
}

public sealed class FutureSettingsVersionException : InvalidOperationException
{
    public FutureSettingsVersionException(
        int schemaVersion,
        bool hasVersion1Backup = false)
        : base($"Settings schema {schemaVersion} is newer than this application can safely edit.")
    {
        SchemaVersion = schemaVersion;
        HasVersion1Backup = hasVersion1Backup;
    }

    public int SchemaVersion { get; }

    public bool HasVersion1Backup { get; }
}
