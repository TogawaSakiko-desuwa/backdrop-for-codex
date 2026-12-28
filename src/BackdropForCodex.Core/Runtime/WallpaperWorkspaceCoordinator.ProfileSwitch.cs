using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.Core.Runtime;

// A runtime must explicitly support switching on the current verified endpoint.
// Ordinary ActivateAsync can launch an application, so it is never a fallback.
internal interface IActiveProfileSwitcher
{
    Task<RuntimeActivationResult> SwitchAsync(
        RuntimeActivationRequest request, ActiveProfileSession previous, CancellationToken cancellationToken);
}

internal sealed record ActiveProfileSession(SettingsV3 Snapshot, long Generation);

public sealed partial class WallpaperWorkspaceCoordinator
{
    private Guid? _appliedGlobalBeforeSwitch;

    /// <summary>
    /// Change only the live Global binding, using the profiles from the last Apply.
    /// The draft, saved settings, recent list and activation revision remain untouched.
    /// </summary>
    public Task<RuntimeActivationResult> SwitchSavedProfileAsync(
        Guid profileId, CancellationToken cancellationToken = default)
    {
        EnsureInitialized();
        var submitted = State;
        // A failed or canceled Apply can advance the command queue without
        // ever reaching the runtime. Keep using the live activation's revision.
        var revision = _runtime.Status.Revision;
        if (_runtime is not IActiveProfileSwitcher switcher ||
            revision <= 0 || revision > submitted.LatestRevision ||
            submitted.RuntimeSurface.Generation is not { } generation ||
            submitted.Phase != WallpaperWorkspacePhase.Idle ||
            submitted.ActiveSnapshot is not { AcceptedCdpRisk: true } active ||
            !submitted.SavedDesired.AcceptedCdpRisk || !_runtime.IsActive || _runtime.IsPaused ||
            !RegionWallpaperPlan.CanBind(active, active.ResolveProfile(SemanticRegion.Global)) ||
            active.Profiles.FirstOrDefault(profile => profile.ProfileId == profileId) is not { MediaId: { } id } target ||
            !RegionWallpaperPlan.CanBind(active, target))
        {
            return Task.FromResult(RuntimeActivationResult.Failed(Math.Max(1, submitted.LatestRevision),
                submitted.RuntimeSurface, submitted.ActiveSnapshot,
                new WallpaperRuntimeError("profile-switch-unavailable", "No eligible active session or media profile.")));
        }

        return EnqueueControlAsync(
            async token =>
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                lock (_mailboxLock)
                {
                    var current = State;
                    if (!_acceptingCommands || _mailbox.Count != 0 || current.LatestRevision != submitted.LatestRevision ||
                        current.RuntimeSurface.Generation != generation ||
                        current.Phase != WallpaperWorkspacePhase.Idle || !current.SavedDesired.AcceptedCdpRisk ||
                        !SettingsV3Comparer.DurableEquals(active, current.ActiveSnapshot))
                    {
                        return RuntimeActivationResult.Superseded(revision, current.RuntimeSurface, current.ActiveSnapshot);
                    }

                    // Apply, Restore and shutdown can interrupt the transfer. Settings-only writes wait.
                    _profileSwitch = deadline;
                }

                try
                {
                    var media = active.FindMedia(id)!;
                    // A Save queued just before this command may have deleted or
                    // relinked the target. Its new source needs a fresh Apply.
                    var saved = State.SavedDesired;
                    if (!saved.Profiles.Any(profile => profile.ProfileId == profileId && profile.MediaId == id) ||
                        saved.FindMedia(id) is not { } savedMedia ||
                        savedMedia.SourceKind != media.SourceKind ||
                        savedMedia.LastKnownContentKind != media.LastKnownContentKind ||
                        !WallpaperSourceIdentifier.AreEqual(media.SourceKind, media.SourceIdentifier, savedMedia.SourceIdentifier))
                    {
                        throw new WallpaperSourceCapabilityException("The selected profile is no longer available.");
                    }

                    var resolution = await _sourceRegistry.ResolveRequiredAsync(media, deadline.Token)
                        .ConfigureAwait(false);
                    deadline.Token.ThrowIfCancellationRequested();
                    if (!WallpaperCoordinator.IsSameDirectSource(media, resolution))
                    {
                        throw new WallpaperSourceCapabilityException("The selected wallpaper changed after Apply.");
                    }

                    _ = RequireDirectMediaMetadata(_sourceRegistry, resolution);
                    var request = RuntimeActivationRequest.Create(revision, WithGlobal(active, profileId));
                    var result = await switcher.SwitchAsync(request, new(active, generation), deadline.Token)
                        .ConfigureAwait(false);
                    if (result.Outcome is RuntimeActivationOutcome.MediaActive or RuntimeActivationOutcome.Official)
                    {
                        _appliedGlobalBeforeSwitch ??= active.RegionBindings[SemanticRegion.Global];
                    }

                    // CommitActive is reserved for the durable Apply path. A temporary
                    // selection may differ from SavedDesired even after a later Save.
                    ReconcileRuntimeTruth(revision, WallpaperWorkspacePhase.Idle, ToWorkspaceError(result.Error));
                    return result;
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested)
                {
                    return RuntimeActivationResult.Canceled(revision, _runtime.Surface, _runtime.ActiveSnapshot);
                }
                catch (Exception exception)
                {
                    return RuntimeActivationResult.Failed(revision, _runtime.Surface, _runtime.ActiveSnapshot,
                        WallpaperRuntimeError.FromException("profile-switch-failed", exception));
                }
                finally
                {
                    lock (_mailboxLock)
                    {
                        _profileSwitch = null;
                    }
                }
            },
            cancellationToken);
    }

    private bool CanRecoverActiveSnapshot(SettingsV3 active, SettingsV3 saved) =>
        SettingsV3Comparer.DurableEquals(active, saved) ||
        (_appliedGlobalBeforeSwitch is { } original &&
         SettingsV3Comparer.DurableEquals(WithGlobal(active, original), saved));

    private static SettingsV3 WithGlobal(SettingsV3 settings, Guid profileId) => settings with
    {
        RegionBindings = new Dictionary<SemanticRegion, Guid>(settings.RegionBindings)
        {
            [SemanticRegion.Global] = profileId,
        },
    };
}
