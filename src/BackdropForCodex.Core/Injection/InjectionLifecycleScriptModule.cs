using System.Text.Json;

namespace BackdropForCodex.Core.Injection;

/// <summary>
/// Builds generation-scoped maintenance expressions for the injected DOM graph. Lease renewal
/// and cleanup both require proof that the graph still belongs to the expected generation.
/// </summary>
internal static class InjectionLifecycleScriptModule
{
    // The renderer-side lease spans several host ticks so a transient CDP delay does not remove a
    // healthy wallpaper, while an abandoned controller still causes bounded self-cleanup.
    internal static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan LeaseTimeout = TimeSpan.FromSeconds(10);

    // A heartbeat is also an ownership check: renewing a partially replaced or detached graph
    // would keep foreign or stale nodes alive under this component's lease.
    internal static string BuildHeartbeat(long generation)
    {
        EnsureGeneration(generation);
        return $$"""
            (() => {
              "use strict";
              const state = globalThis[{{JsonSerializer.Serialize(InjectionOwnershipContract.StateProperty)}}];
              if (!state || state.generation !== {{generation}} || state.cleaned ||
                  (!state.mediaReady && !state.activationPending) ||
                  !state.root?.isConnected || !state.style?.isConnected ||
                  !state.media?.isConnected || !state.overlay?.isConnected ||
                  state.root.id !== {{JsonSerializer.Serialize(InjectionOwnershipContract.RootElementId)}} ||
                  state.style.id !== {{JsonSerializer.Serialize(InjectionOwnershipContract.StyleElementId)}} ||
                  document.getElementById({{JsonSerializer.Serialize(InjectionOwnershipContract.RootElementId)}}) !== state.root ||
                  document.getElementById({{JsonSerializer.Serialize(InjectionOwnershipContract.StyleElementId)}}) !== state.style ||
                  state.root.dataset.codexWallpaperOwner !== {{JsonSerializer.Serialize(InjectionOwnershipContract.Owner)}} ||
                  state.root.dataset.codexWallpaperGeneration !== {{JsonSerializer.Serialize(generation.ToString(System.Globalization.CultureInfo.InvariantCulture))}} ||
                  state.style.dataset.codexWallpaperOwner !== {{JsonSerializer.Serialize(InjectionOwnershipContract.Owner)}} ||
                  state.style.dataset.codexWallpaperGeneration !== {{JsonSerializer.Serialize(generation.ToString(System.Globalization.CultureInfo.InvariantCulture))}} ||
                  state.media.dataset.codexWallpaperOwner !== {{JsonSerializer.Serialize(InjectionOwnershipContract.Owner)}} ||
                  state.media.dataset.codexWallpaperGeneration !== {{JsonSerializer.Serialize(generation.ToString(System.Globalization.CultureInfo.InvariantCulture))}} ||
                  state.overlay.dataset.codexWallpaperOwner !== {{JsonSerializer.Serialize(InjectionOwnershipContract.Owner)}} ||
                  state.overlay.dataset.codexWallpaperGeneration !== {{JsonSerializer.Serialize(generation.ToString(System.Globalization.CultureInfo.InvariantCulture))}} ||
                  state.media.parentElement !== state.root ||
                  state.overlay.parentElement !== state.root || !state.blobUrl ||
                  (state.activationPending ? state.media.src : state.media.currentSrc) !== state.blobUrl ||
                  state.media.error) {
                return false;
              }
              // Looping videos briefly drop to HAVE_METADATA while Chromium seeks
              // back to the start. Short loops can hit this on consecutive ticks.
              const loopSeek = state.mediaKind === "video" && state.media.loop &&
                state.media.seeking && state.media.readyState === state.media.HAVE_METADATA;
              const dimensionsReady = state.mediaKind === "video"
                ? (state.media.readyState >= state.media.HAVE_CURRENT_DATA || loopSeek) &&
                  state.media.videoWidth > 0 && state.media.videoHeight > 0
                : state.media.naturalWidth > 0 && state.media.naturalHeight > 0;
              if (!state.activationPending && !dimensionsReady) {
                return false;
              }
              if (loopSeek && state.mediaReady) {
                const frames = state.media.getVideoPlaybackQuality().totalVideoFrames;
                if (state.lastLoopSeekFrames === frames) return false;
                state.lastLoopSeekFrames = frames;
              }
              state.lastHeartbeat = Date.now();
              state.hostHeartbeatSeen = true;
              state.refreshWorkspace?.();
              return true;
            })()
            """;
    }

    internal static string BuildSetPaused(long generation, bool paused)
    {
        EnsureGeneration(generation);
        return $$"""
            (() => {
              "use strict";
              const state = globalThis[{{JsonSerializer.Serialize(InjectionOwnershipContract.StateProperty)}}];
              if (!state || state.generation !== {{generation}}) {
                return false;
              }
              state.hostPaused = {{(paused ? "true" : "false")}};
              state.updatePlayback?.();
              return true;
            })()
            """;
    }

    internal static string BuildCleanup(long generation)
    {
        EnsureGeneration(generation);
        // A stale host callback must not remove a newer generation. The fallback path is needed
        // when page state is damaged, but it still removes only exact owner/generation matches.
        return $$"""
            (() => {
              "use strict";
              const key = {{JsonSerializer.Serialize(InjectionOwnershipContract.StateProperty)}};
              const owner = {{JsonSerializer.Serialize(InjectionOwnershipContract.Owner)}};
              const generation = {{JsonSerializer.Serialize(generation.ToString(System.Globalization.CultureInfo.InvariantCulture))}};
              const state = globalThis[key];
              if (state && state.generation > {{generation}}) {
                return false;
              }
              if (state && typeof state.cleanup === "function") {
                return state.cleanup("host-cleanup");
              }
              const isExactOwned = (node, id, tagName) =>
                node?.id === id && node.tagName === tagName &&
                node.dataset.codexWallpaperOwner === owner &&
                node.dataset.codexWallpaperGeneration === generation;
              const root = document.getElementById({{JsonSerializer.Serialize(InjectionOwnershipContract.RootElementId)}});
              const style = document.getElementById({{JsonSerializer.Serialize(InjectionOwnershipContract.StyleElementId)}});
              const fileInput = document.getElementById({{JsonSerializer.Serialize(InjectionOwnershipContract.FileInputElementId)}});
              if (isExactOwned(fileInput, {{JsonSerializer.Serialize(InjectionOwnershipContract.FileInputElementId)}}, "INPUT") &&
                  fileInput.type === "file") {
                fileInput.value = "";
                fileInput.remove();
              }
              if (isExactOwned(root, {{JsonSerializer.Serialize(InjectionOwnershipContract.RootElementId)}}, "DIV")) {
                Array.from(root.children).forEach(media => {
                  const tagName = media.tagName?.toLowerCase();
                  if ((tagName !== "img" && tagName !== "video") ||
                      media.parentElement !== root ||
                      media.dataset.codexWallpaperOwner !== owner ||
                      media.dataset.codexWallpaperGeneration !== generation) {
                    return;
                  }
                  const sources = new Set([media.currentSrc, media.getAttribute("src")]);
                  if (tagName === "video") media.pause();
                  media.removeAttribute("src");
                  if (tagName === "video") media.load();
                  sources.forEach(source => {
                    if (source?.startsWith("blob:")) URL.revokeObjectURL(source);
                  });
                });
                root.remove();
              }
              if (isExactOwned(style, {{JsonSerializer.Serialize(InjectionOwnershipContract.StyleElementId)}}, "STYLE")) {
                style.remove();
              }
              if (globalThis[key] === state) delete globalThis[key];
              return true;
            })()
            """;
    }

    internal static void EnsureGeneration(long generation)
    {
        if (generation <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(generation),
                "Generation must be positive.");
        }
    }
}
