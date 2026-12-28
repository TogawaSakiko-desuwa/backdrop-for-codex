using System.Globalization;
using System.Text.Json;
using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.Core.Injection;

internal static class InjectionInstallScriptModule
{
    internal const string PayloadToken = "__BACKDROP_FOR_CODEX_PAYLOAD_JSON__";

    private const string UnresolvedStyleTokenPrefix = "__BFC_";
    private const string UnresolvedInstallTokenPrefix = "__BACKDROP_FOR_CODEX_";

    private static readonly TimeSpan MediaLoadTimeout =
        InjectionLifecycleScriptModule.LeaseTimeout;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    internal static string Build(
        WallpaperInjectionOptions options,
        CompatibilityCapabilities capabilities,
        WallpaperTransition? transition = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(capabilities);
        var styleCapabilities = InjectionStyleScriptModule.Resolve(capabilities);
        var styleSheet = BuildStyleSheet(options, styleCapabilities);
        return BuildWithStyleSheet(options, styleCapabilities, styleSheet, transition);
    }

    internal static string BuildWithStyleSheet(
        WallpaperInjectionOptions options,
        CompatibilityCapabilities capabilities,
        string styleSheet)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(styleSheet);
        return BuildWithStyleSheet(
            options,
            InjectionStyleScriptModule.Resolve(capabilities),
            styleSheet);
    }

    private static string BuildWithStyleSheet(
        WallpaperInjectionOptions options,
        InjectionStyleCapabilities styleCapabilities,
        string styleSheet,
        WallpaperTransition? transition = null)
    {
        var payload = JsonSerializer.Serialize(
            new ScriptPayload(
                InjectionOwnershipContract.Owner,
                InjectionOwnershipContract.RootElementId,
                InjectionOwnershipContract.StyleElementId,
                InjectionOwnershipContract.FileInputElementId,
                InjectionOwnershipContract.StateProperty,
                options.Generation,
                options.ExpectedContentLength,
                options.MediaKind == WallpaperMediaKind.Video ? "video" : "image",
                checked((int)InjectionLifecycleScriptModule.HeartbeatInterval.TotalMilliseconds),
                checked((int)InjectionLifecycleScriptModule.LeaseTimeout.TotalMilliseconds),
                checked((int)MediaLoadTimeout.TotalMilliseconds),
                styleCapabilities.GlassEnabled,
                styleCapabilities.AdvancedSurfacesEnabled,
                transition?.Mode == WallpaperTransitionMode.Fade,
                transition is { Mode: not WallpaperTransitionMode.Off } ? transition.DurationMs : 0,
                styleSheet),
            SerializerOptions);

        var script = ReplaceSingleRequiredToken(
            InjectionTemplateResources.InstallScriptTemplate,
            PayloadToken,
            payload);
        if (script.Contains(UnresolvedInstallTokenPrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The install template contains an unresolved token.");
        }

        return script;
    }

    internal static string BuildStyleSheet(
        WallpaperInjectionOptions options,
        CompatibilityCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(capabilities);
        return BuildStyleSheet(options, InjectionStyleScriptModule.Resolve(capabilities));
    }

    internal static string BuildStyleSheet(
        DynamicWallpaperInjectionOptions options,
        CompatibilityCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(capabilities);
        return BuildStyleSheet(
            options.ObjectFit,
            options.MediaOpacity,
            options.Glass,
            options.Composition,
            InjectionStyleScriptModule.Resolve(capabilities));
    }

    private static string BuildStyleSheet(
        WallpaperInjectionOptions options,
        InjectionStyleCapabilities capabilities) =>
        BuildStyleSheet(
            options.ObjectFit,
            options.MediaOpacity,
            options.Glass,
            options.Composition,
            capabilities);

    private static string BuildStyleSheet(
        WallpaperObjectFit objectFitValue,
        double mediaOpacity,
        GlassEffectOptions glass,
        WallpaperCompositionOptions composition,
        InjectionStyleCapabilities capabilities)
    {
        var objectFit = InjectionMediaScriptModule.ToCss(objectFitValue);
        var focusX = objectFitValue == WallpaperObjectFit.Cover
            ? composition.FocusX * 100
            : 50;
        var focusY = objectFitValue == WallpaperObjectFit.Cover
            ? composition.FocusY * 100
            : 50;
        var glassBodySelector = capabilities.GlassEnabled
            ? "body"
            : "body[data-codex-wallpaper-glass-disabled]";
        var advancedBodySelector = capabilities.AdvancedSurfacesEnabled
            ? "body"
            : "body[data-codex-wallpaper-advanced-disabled]";

        var appearance = glass.Appearance;
        string Overlay(string theme, double amount) => glass.AutomaticReadability
            ? $"var(--codex-wallpaper-auto-{theme}, {Format(amount)})" : Format(amount);
        var replacements = new (string Token, string Value)[]
        {
            ("__BFC_ROOT_ID__", InjectionOwnershipContract.RootElementId),
            ("__BFC_MAIN_VIEWPORT_SELECTOR__", PresentationEvidenceScriptBuilder.MainViewportSelector),
            ("__BFC_EXCLUDED_AREAS__", PresentationEvidenceScriptBuilder.ExcludedAreasSelector),
            ("__BFC_SHARED_PAGE_BACKING__", PresentationEvidenceScriptBuilder.SharedPageBackingSelector),
            ("__BFC_THREAD_COMPOSER_SELECTOR__", PresentationEvidenceScriptBuilder.ThreadComposerSelector),
            ("__BFC_OBJECT_FIT__", objectFit),
            ("__BFC_FOCUS_X_PERCENT__", Format(focusX)),
            ("__BFC_FOCUS_Y_PERCENT__", Format(focusY)),
            ("__BFC_MEDIA_OPACITY__", Format(mediaOpacity)),
            ("__BFC_AUTO_MARKER__", glass.AutomaticReadability ? "--codex-wallpaper-auto: 1;" : string.Empty),
            ("__BFC_LIGHT_TINT__", CssRgb(appearance?.LightTint ?? 0xffffff)),
            ("__BFC_DARK_TINT__", CssRgb(appearance?.DarkTint ?? 0)),
            ("__BFC_DARK_OVERLAY__", Overlay("dark", composition.DarkOverlay)),
            ("__BFC_LIGHT_OVERLAY__", Overlay("light", composition.LightOverlay)),
            ("__BFC_MESSAGE_GLASS__", PanelCss(appearance?.Conversation)),
            ("__BFC_SIDEBAR_RULE__", appearance?.Sidebar is { } sidebar
                ? $"{glassBodySelector} aside:not([data-app-shell-focus-area=\"right-panel\"]):not([aria-hidden=\"true\"]) {{ {PanelCss(sidebar)} }}"
                : string.Empty),
            ("__BFC_COMPOSER_GLASS__", PanelCss(appearance?.Composer)),
            ("__BFC_GLASS_RED__", glass.Red.ToString(CultureInfo.InvariantCulture)),
            ("__BFC_GLASS_GREEN__", glass.Green.ToString(CultureInfo.InvariantCulture)),
            ("__BFC_GLASS_BLUE__", glass.Blue.ToString(CultureInfo.InvariantCulture)),
            ("__BFC_GLASS_OPACITY__", Format(glass.Opacity)),
            ("__BFC_GLASS_OPACITY_PERCENT__", Format(glass.Opacity * 100)),
            ("__BFC_HOME_HOVER_OPACITY_PERCENT__", Format(
                Math.Min(glass.Opacity + 0.08, 1) * 100)),
            ("__BFC_GLASS_BLUR_PIXELS__", Format(glass.BlurPixels)),
            ("__BFC_GLASS_SATURATION__", Format(glass.Saturation)),
            ("__BFC_GLASS_BODY_SELECTOR__", glassBodySelector),
            ("__BFC_ADVANCED_BODY_SELECTOR__", advancedBodySelector),
        };

        var styleSheet = InjectionTemplateResources.WallpaperStyleTemplate;
        foreach (var (token, value) in replacements)
        {
            if (!styleSheet.Contains(token, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The wallpaper stylesheet is missing required token '{token}'.");
            }

            styleSheet = styleSheet.Replace(token, value, StringComparison.Ordinal);
        }

        if (styleSheet.Contains(UnresolvedStyleTokenPrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The wallpaper stylesheet contains an unresolved token.");
        }

        return styleSheet;
    }

    private static string CssRgb(int rgb) =>
        FormattableString.Invariant($"{rgb >> 16} {(rgb >> 8) & 255} {rgb & 255}");

    private static string PanelCss(PanelAppearance? panel)
    {
        var color = panel is null ? "var(--codex-wallpaper-glass)"
            : $"color-mix(in srgb, var(--codex-wallpaper-panel-ink) {Format(panel.Opacity * 100)}%, transparent)";
        var blur = panel is null ? "var(--codex-wallpaper-blur)" : Format(panel.BlurPx) + "px";
        var filter = $"blur({blur}) saturate(var(--codex-wallpaper-saturation))";
        return $"background-color: {color} !important; -webkit-backdrop-filter: {filter}; backdrop-filter: {filter};";
    }

    private static string ReplaceSingleRequiredToken(
        string template,
        string token,
        string value)
    {
        var tokenIndex = template.IndexOf(token, StringComparison.Ordinal);
        if (tokenIndex < 0 ||
            template.IndexOf(token, tokenIndex + token.Length, StringComparison.Ordinal) >= 0)
        {
            throw new InvalidOperationException(
                $"The injection template must contain token '{token}' exactly once.");
        }

        return string.Concat(
            template.AsSpan(0, tokenIndex),
            value,
            template.AsSpan(tokenIndex + token.Length));
    }

    private static string Format(double value) =>
        value.ToString("R", CultureInfo.InvariantCulture);

    private sealed record ScriptPayload(
        string Owner,
        string RootId,
        string StyleId,
        string FileInputId,
        string StateProperty,
        long Generation,
        long ExpectedContentLength,
        string MediaKind,
        int HeartbeatIntervalMs,
        int LeaseTimeoutMs,
        int MediaLoadTimeoutMs,
        bool GlassEnabled,
        bool AdvancedSurfacesEnabled,
        bool FadeThrough,
        int TransitionMs,
        string StyleSheet);
}
