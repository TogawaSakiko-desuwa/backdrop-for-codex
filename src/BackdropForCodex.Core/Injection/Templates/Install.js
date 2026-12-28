(() => {
  "use strict";
  const cfg = __BACKDROP_FOR_CODEX_PAYLOAD_JSON__;
  const globalObject = globalThis;
  const previous = globalObject[cfg.stateProperty];

  if (previous && Number.isSafeInteger(previous.generation) &&
      previous.generation > cfg.generation) {
    return { prepared: false, reason: "stale-generation", generation: previous.generation };
  }

  const motionAllowed = () => !document.hidden &&
    !globalObject.matchMedia?.("(prefers-reduced-motion: reduce)")?.matches &&
    !globalObject.matchMedia?.("(forced-colors: active)")?.matches;
  let frame = null;
  if (previous && typeof previous.cleanup === "function") {
    if (cfg.transitionMs && motionAllowed() && typeof previous.takeTransitionFrame === "function") {
      try {
        const snapshot = previous.takeTransitionFrame();
        if (snapshot instanceof HTMLCanvasElement && !snapshot.isConnected &&
            snapshot.dataset.codexWallpaperOwner === cfg.owner &&
            snapshot.dataset.codexWallpaperGeneration === String(previous.generation)) {
          frame = snapshot;
        }
      } catch { /* Transition effects must never block an ordinary replacement. */ }
    }
    previous.cleanup("superseded");
  } else {
    const isOwnedNode = node => node instanceof Element &&
      node.dataset.codexWallpaperOwner === cfg.owner &&
      /^[1-9]\d*$/.test(node.dataset.codexWallpaperGeneration || "");
    const fallbackRoot = document.getElementById(cfg.rootId);
    const fallbackStyle = document.getElementById(cfg.styleId);
    const fallbackInput = document.getElementById(cfg.fileInputId);
    if (isOwnedNode(fallbackInput) && fallbackInput.tagName === "INPUT" &&
        fallbackInput.type === "file") {
      fallbackInput.value = "";
      fallbackInput.remove();
    }
    if (isOwnedNode(fallbackRoot) && fallbackRoot.tagName === "DIV") {
      const rootGeneration = fallbackRoot.dataset.codexWallpaperGeneration;
      Array.from(fallbackRoot.children).forEach(media => {
        const tagName = media.tagName?.toLowerCase();
        if ((tagName !== "img" && tagName !== "video") ||
            media.dataset.codexWallpaperOwner !== cfg.owner ||
            media.dataset.codexWallpaperGeneration !== rootGeneration ||
            media.parentElement !== fallbackRoot) {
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
      fallbackRoot.remove();
    }
    if (isOwnedNode(fallbackStyle) && fallbackStyle.tagName === "STYLE") {
      fallbackStyle.remove();
    }
  }

  const style = document.createElement("style");
  style.id = cfg.styleId;
  style.dataset.codexWallpaperOwner = cfg.owner;
  style.dataset.codexWallpaperGeneration = String(cfg.generation);
  style.textContent = cfg.styleSheet;

  const root = document.createElement("div");
  root.id = cfg.rootId;
  root.setAttribute("aria-hidden", "true");
  root.dataset.codexWallpaperOwner = cfg.owner;
  root.dataset.codexWallpaperGeneration = String(cfg.generation);
  if (!cfg.glassEnabled) {
    root.dataset.codexWallpaperContrastFallback = "true";
  }

  const media = document.createElement(cfg.mediaKind === "video" ? "video" : "img");
  media.dataset.codexWallpaperOwner = cfg.owner;
  media.dataset.codexWallpaperGeneration = String(cfg.generation);
  media.draggable = false;
  if (cfg.mediaKind === "video") {
    media.autoplay = true;
    media.loop = true;
    media.muted = true;
    media.playsInline = true;
    media.preload = "auto";
    media.disablePictureInPicture = true;
  } else {
    media.alt = "";
    media.decoding = "async";
  }

  const overlay = document.createElement("div");
  overlay.setAttribute("aria-hidden", "true");
  overlay.dataset.codexWallpaperOverlay = "";
  overlay.dataset.codexWallpaperOwner = cfg.owner;
  overlay.dataset.codexWallpaperGeneration = String(cfg.generation);

  const fileInput = document.createElement("input");
  fileInput.id = cfg.fileInputId;
  fileInput.type = "file";
  fileInput.tabIndex = -1;
  fileInput.hidden = true;
  fileInput.setAttribute("aria-hidden", "true");
  fileInput.dataset.codexWallpaperOwner = cfg.owner;
  fileInput.dataset.codexWallpaperGeneration = String(cfg.generation);

  root.append(media, overlay, fileInput);
  if (frame) {
    frame.dataset.codexWallpaperGeneration = String(cfg.generation);
    root.insertBefore(frame, overlay);
    media.style.visibility = "hidden";
  }
  (document.head || document.documentElement).appendChild(style);
  (document.body || document.documentElement).appendChild(root);

  let fadeOut = null;
  let fadeIn = null;
  let endTimer = 0;
  let frozen = false;
  const finishTransition = () => {
    if (endTimer) clearTimeout(endTimer);
    endTimer = 0;
    if (fadeOut) fadeOut.onfinish = fadeOut.oncancel = null;
    fadeOut?.cancel();
    fadeIn?.cancel();
    fadeIn = fadeOut = null;
    if (frame) {
      frame.remove();
      frame.width = frame.height = 0;
      frame = null;
    }
    media.style.removeProperty("visibility");
  };

  const state = {
    generation: cfg.generation,
    expectedContentLength: cfg.expectedContentLength,
    mediaKind: cfg.mediaKind,
    lastHeartbeat: 0,
    watchdog: 0,
    hostPaused: false,
    hostHeartbeatSeen: false,
    mediaReady: false,
    activationPending: false,
    activationTask: null,
    blobUrl: null,
    cleaned: false,
    activation: 0,
    cancelActivation: null,
    media,
    overlay,
    root,
    style,
    fileInput,
    mediaLoadTimeoutMs: cfg.mediaLoadTimeoutMs,
    glassEnabled: cfg.glassEnabled,
    advancedSurfacesEnabled: cfg.advancedSurfacesEnabled,
    motionQuery: globalObject.matchMedia?.("(prefers-reduced-motion: reduce)") || null,
    onPlaybackPolicyChanged: null,
    onMediaError: null,
    cleanupReason: null,
    // Capture just the owned image or muted video. No page screenshot, pixel readback,
    // encoded string, file path or second decoder crosses the handoff.
    freezeTransition() {
      if (state.cleaned || state.hostPaused || !motionAllowed() ||
          globalObject[cfg.stateProperty] !== state || !root.isConnected ||
          document.getElementById(cfg.rootId) !== root ||
          root.dataset.codexWallpaperOwner !== cfg.owner ||
          root.dataset.codexWallpaperGeneration !== String(cfg.generation)) return false;
      if (frozen) return frame?.parentElement === root;
      if (!state.mediaReady || !state.blobUrl || media.currentSrc !== state.blobUrl ||
          !state.blobUrl.startsWith("blob:") || media.parentElement !== root ||
          media.dataset.codexWallpaperOwner !== cfg.owner ||
          media.dataset.codexWallpaperGeneration !== String(cfg.generation) ||
          (cfg.mediaKind === "video" && (!media.muted || media.readyState < media.HAVE_CURRENT_DATA))) return false;
      const width = media.videoWidth || media.naturalWidth;
      const height = media.videoHeight || media.naturalHeight;
      if (!width || !height) return false;
      const scale = Math.min(1, 1920 / width, 1080 / height);
      const canvas = document.createElement("canvas");
      canvas.width = Math.max(1, Math.round(width * scale));
      canvas.height = Math.max(1, Math.round(height * scale));
      const ctx = canvas.getContext("2d");
      if (!ctx) return false;
      ctx.drawImage(media, 0, 0, canvas.width, canvas.height);
      finishTransition();
      const css = getComputedStyle(media);
      Object.assign(canvas.style, {
        position: "absolute", inset: "0", width: "100%", height: "100%",
        pointerEvents: "none", objectFit: css.objectFit, objectPosition: css.objectPosition,
        opacity: css.opacity
      });
      canvas.dataset.codexWallpaperOwner = cfg.owner;
      canvas.dataset.codexWallpaperGeneration = String(cfg.generation);
      root.insertBefore(canvas, overlay);
      frame = canvas;
      frozen = true;
      state.mediaReady = false;
      state.releaseMedia();
      media.remove();
      return true;
    },
    takeTransitionFrame() {
      if (!state.freezeTransition()) return null;
      const outgoing = frame;
      frame = null;
      outgoing.remove();
      return outgoing;
    },
    startTransition() {
      if (!frame) return;
      if (!motionAllowed() || state.hostPaused || !frame.animate) {
        finishTransition();
        return;
      }
      try {
        media.style.removeProperty("visibility");
        const timing = { duration: cfg.transitionMs, easing: "ease-in-out", fill: "both" };
        const opacity = frame.style.opacity;
        const outgoing = cfg.fadeThrough
          ? [opacity, "0", "0"] : [opacity, "0"];
        const incoming = getComputedStyle(media).opacity;
        if (cfg.fadeThrough) {
          fadeIn = media.animate({ opacity: ["0", "0", incoming] }, timing);
        } else if (CSS.supports("mix-blend-mode", "plus-lighter")) {
          // Sum complementary alpha values inside the isolated wallpaper root so
          // partially transparent profiles keep their opacity during a crossfade.
          frame.style.mixBlendMode = "plus-lighter";
          fadeIn = media.animate({ opacity: ["0", incoming] }, timing);
        }
        fadeOut = frame.animate({ opacity: outgoing }, timing);
        fadeOut.onfinish = fadeOut.oncancel = finishTransition;
        endTimer = setTimeout(finishTransition, cfg.transitionMs + 150);
      } catch {
        finishTransition();
      }
    },
    updatePlayback() {
      const shouldPause = state.hostPaused || document.hidden || state.motionQuery?.matches;
      if (shouldPause && frame) finishTransition();
      if (cfg.mediaKind !== "video" || !state.mediaReady) return;
      if (shouldPause) {
        media.pause();
      } else {
        media.play().catch(() => {});
      }
    },
    startWatchdog() {
      if (!state.watchdog) {
        state.watchdog = setInterval(() => {
          // Decoding may consume the full media timeout before the host starts its heartbeat.
          const leaseTimeout = state.activationPending && !state.hostHeartbeatSeen
            ? cfg.mediaLoadTimeoutMs + cfg.leaseTimeoutMs : cfg.leaseTimeoutMs;
          if (Date.now() - state.lastHeartbeat >= leaseTimeout) {
            state.cleanup("lease-expired");
          }
        }, cfg.heartbeatIntervalMs);
      }
    },
    startRuntime() {
      if (!state.onPlaybackPolicyChanged) {
        state.onPlaybackPolicyChanged = () => state.updatePlayback();
        document.addEventListener("visibilitychange", state.onPlaybackPolicyChanged);
        state.motionQuery?.addEventListener?.("change", state.onPlaybackPolicyChanged);
      }
      if (!state.onMediaError) {
        state.onMediaError = () => state.cleanup("media-runtime-error");
        media.addEventListener("error", state.onMediaError);
      }
      state.updatePlayback();
      state.startWatchdog();
    },
    releaseMedia() {
      if (state.onMediaError) {
        media.removeEventListener("error", state.onMediaError);
        state.onMediaError = null;
      }
      if (cfg.mediaKind === "video") media.pause();
      media.removeAttribute("src");
      if (cfg.mediaKind === "video") media.load();
      if (state.blobUrl) {
        URL.revokeObjectURL(state.blobUrl);
        state.blobUrl = null;
      }
    },
    cleanup(reason) {
      const current = globalObject[cfg.stateProperty];
      if (state.cleaned || (current && current !== state)) {
        return false;
      }
      state.cleaned = true;
      finishTransition();
      state.stopModuleIndex?.();
      state.stopWorkspace?.();
      state.mediaReady = false;
      state.activationPending = false;
      state.cleanupReason = reason || "requested";
      state.activation += 1;
      state.cancelActivation?.(state.cleanupReason);
      state.cancelActivation = null;
      if (state.watchdog) {
        clearInterval(state.watchdog);
        state.watchdog = 0;
      }
      if (state.onPlaybackPolicyChanged) {
        document.removeEventListener("visibilitychange", state.onPlaybackPolicyChanged);
        state.motionQuery?.removeEventListener?.("change", state.onPlaybackPolicyChanged);
        state.onPlaybackPolicyChanged = null;
      }
      if (!frozen) state.releaseMedia();
      if (state.fileInput) {
        state.fileInput.value = "";
        if (state.fileInput.isConnected) state.fileInput.remove();
        state.fileInput = null;
      }
      if (root.isConnected) root.remove();
      if (style.isConnected) style.remove();
      if (globalObject[cfg.stateProperty] === state) {
        delete globalObject[cfg.stateProperty];
      }
      return true;
    }
  };

  globalObject[cfg.stateProperty] = state;
  state.lastHeartbeat = Date.now();
  state.startWatchdog();
  return fileInput;
})()
