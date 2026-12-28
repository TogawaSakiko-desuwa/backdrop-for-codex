using BackdropForCodex.Core.Codex;
using System.Text.Json;

namespace BackdropForCodex.Core.Injection;

/// <summary>
/// Resolves reviewed style capabilities and emits monotonic, ownership-checked downgrades for an
/// installed generation.
/// </summary>
internal static class InjectionStyleScriptModule
{
    // Optional blocks are delimited so a capability downgrade can remove only the affected rules
    // without regenerating the global baseline or disturbing unrelated page styles.
    private const string GlassStartMarker = "/* codex-wallpaper-glass:start */";
    private const string GlassEndMarker = "/* codex-wallpaper-glass:end */";
    private const string AdvancedStartMarker = "/* codex-wallpaper-advanced:start */";
    private const string AdvancedEndMarker = "/* codex-wallpaper-advanced:end */";

    // Run only after the media is published. Both delivery paths use the same
    // shell selection as the host, and only edit the generation's own CSSOM.
    internal static string StartSurfaceTracking { get; } = $$"""
        ({{InjectionTemplateResources.ReadabilityScript}})(state);
        ({{InjectionTemplateResources.SurfaceClassScript}})(state);
        ({{InjectionTemplateResources.AdaptWorkspaceScript}})(state, () => {
          {{PresentationEvidenceScriptBuilder.ShellSelection}}
          return shellStructure
            ? { main: shellCandidates[0].candidate, viewport: probe.mainViewportSelector,
                excluded: '{{PresentationEvidenceScriptBuilder.ExcludedAreasSelector}}', isDisplayed }
            : null;
        });
        """;

    internal static InjectionStyleCapabilities Resolve(
        CompatibilityCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        if (!capabilities.Global.IsAvailable)
        {
            throw new ArgumentException(
                "Global wallpaper capability is required to build the base style.",
                nameof(capabilities));
        }

        return new InjectionStyleCapabilities(
            capabilities.Glass.IsAvailable,
            capabilities.Advanced.IsAvailable);
    }

    internal static string BuildCapabilityDowngrade(
        long generation,
        CompatibilityCapabilities capabilities)
    {
        InjectionMediaScriptModule.EnsureGeneration(generation);
        ArgumentNullException.ThrowIfNull(capabilities);
        // Capability recovery requires a new generation. The exact style ownership guard keeps a
        // stale observation from editing the replacement generation while removing optional rules.
        return $$"""
            (() => {
              "use strict";
              const state = globalThis[{{JsonSerializer.Serialize(InjectionOwnershipContract.StateProperty)}}];
              if (!state || state.cleaned || state.generation !== {{generation}} ||
                  !(state.style instanceof HTMLStyleElement) ||
                  !state.style.isConnected ||
                  state.style.id !== {{JsonSerializer.Serialize(InjectionOwnershipContract.StyleElementId)}} ||
                  document.getElementById({{JsonSerializer.Serialize(InjectionOwnershipContract.StyleElementId)}}) !== state.style ||
                  state.style.dataset.codexWallpaperOwner !== {{JsonSerializer.Serialize(InjectionOwnershipContract.Owner)}} ||
                  state.style.dataset.codexWallpaperGeneration !== {{JsonSerializer.Serialize(generation.ToString(System.Globalization.CultureInfo.InvariantCulture))}}) {
                return false;
              }
              const ownsRoot = state.root instanceof HTMLDivElement &&
                state.root.ownerDocument === document &&
                state.root.isConnected &&
                state.root.id === {{JsonSerializer.Serialize(InjectionOwnershipContract.RootElementId)}} &&
                document.getElementById({{JsonSerializer.Serialize(InjectionOwnershipContract.RootElementId)}}) === state.root &&
                state.root.dataset.codexWallpaperOwner === {{JsonSerializer.Serialize(InjectionOwnershipContract.Owner)}} &&
                state.root.dataset.codexWallpaperGeneration === {{JsonSerializer.Serialize(generation.ToString(System.Globalization.CultureInfo.InvariantCulture))}};
              const ownsOverlay = ownsRoot &&
                state.overlay instanceof HTMLDivElement &&
                state.overlay.ownerDocument === document &&
                state.overlay.isConnected &&
                state.overlay.parentElement === state.root &&
                state.overlay.hasAttribute("data-codex-wallpaper-overlay") &&
                state.overlay.dataset.codexWallpaperOwner === {{JsonSerializer.Serialize(InjectionOwnershipContract.Owner)}} &&
                state.overlay.dataset.codexWallpaperGeneration === {{JsonSerializer.Serialize(generation.ToString(System.Globalization.CultureInfo.InvariantCulture))}};
              if (!ownsRoot || !ownsOverlay) {
                return false;
              }
              const removeBlocks = (css, start, end) => {
                let result = css;
                while (true) {
                  const startIndex = result.indexOf(start);
                  if (startIndex < 0) return result;
                  const endIndex = result.indexOf(end, startIndex + start.length);
                  if (endIndex < 0) return null;
                  result = result.slice(0, startIndex) +
                    result.slice(endIndex + end.length);
                }
              };
              let css = state.style.textContent || "";
              if (!{{(capabilities.Glass.IsAvailable ? "true" : "false")}} &&
                  state.glassEnabled) {
                css = removeBlocks(
                  css,
                  {{JsonSerializer.Serialize(GlassStartMarker)}},
                  {{JsonSerializer.Serialize(GlassEndMarker)}});
                if (css === null) return false;
                state.glassEnabled = false;
                state.root.dataset.codexWallpaperContrastFallback = "true";
              }
              if (!{{(capabilities.Advanced.IsAvailable ? "true" : "false")}} &&
                  state.advancedSurfacesEnabled) {
                css = removeBlocks(
                  css,
                  {{JsonSerializer.Serialize(AdvancedStartMarker)}},
                  {{JsonSerializer.Serialize(AdvancedEndMarker)}});
                if (css === null) return false;
                state.advancedSurfacesEnabled = false;
              }
              state.stopModuleIndex?.();
              state.stopWorkspace?.();
              state.style.textContent = css;
              {{StartSurfaceTracking}}
              return true;
            })()
            """;
    }
}

internal readonly record struct InjectionStyleCapabilities(
    bool GlassEnabled,
    bool AdvancedSurfacesEnabled);
