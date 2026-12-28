(function applyReadability(state) {
  // Only the owned wallpaper is sampled, once at activation. No workspace pixels,
  // text or colors leave the page, and the frame is never attached to the DOM.
  try {
    const root = state.style.sheet?.cssRules[0];
    if (root?.selectorText !== ":root" ||
        root.style.getPropertyValue("--codex-wallpaper-auto").trim() !== "1") return;
    const media = state.media;
    if (state.cleaned || media?.parentElement !== state.root ||
        !state.blobUrl?.startsWith("blob:") || media.src !== state.blobUrl) return;

    const apply = ({ dark, light, opacity, blur }) => {
      const set = (key, value) => root.style.setProperty("--codex-wallpaper-" + key, String(value));
      set("auto-dark", dark);
      set("auto-light", light);
      set("glass-dark", "rgb(16 18 24 / " + opacity + "%)");
      set("glass-light", "color-mix(in srgb, var(--color-token-main-surface-primary, white) " + opacity + "%, transparent)");
      set("home-suggestion-opacity", opacity + "%");
      set("home-suggestion-hover-opacity", (opacity + 8) + "%");
      set("blur", blur + "px");
    };
    // A capability downgrade replaces the stylesheet. Restore the four computed
    // values without reading a later video frame or retrying a failed sample.
    if (state.readability !== undefined) {
      if (state.readability) apply(state.readability);
      return;
    }
    if (media instanceof HTMLVideoElement && media.readyState < media.HAVE_CURRENT_DATA) {
      // MediaSource can acknowledge the first key frame before decoding finishes.
      if (state.mediaSource && !state.onReadabilityFrame) {
        state.onReadabilityFrame = () => {
          state.onReadabilityFrame = null;
          applyReadability(state);
        };
        media.addEventListener("loadeddata", state.onReadabilityFrame, { once: true });
      }
      return;
    }
    if (media.currentSrc !== state.blobUrl) return;

    state.readability = null;
    const canvas = document.createElement("canvas");
    canvas.width = 32;
    canvas.height = 18;
    const ctx = canvas.getContext("2d", { willReadFrequently: true });
    if (!ctx) return;
    ctx.drawImage(media, 0, 0, 32, 18);
    const pixels = ctx.getImageData(0, 0, 32, 18).data;
    let sum = 0, squares = 0, color = 0, highlights = 0, shadows = 0, weight = 0;
    for (let i = 0; i < pixels.length; i += 4) {
      const r = pixels[i] / 255, g = pixels[i+1] / 255, b = pixels[i+2] / 255;
      const alpha = pixels[i+3] / 255;
      const y = .2126*r + .7152*g + .0722*b;
      weight += alpha;
      sum += y * alpha;
      squares += y * y * alpha;
      color += (Math.max(r,g,b) - Math.min(r,g,b)) * alpha;
      highlights += Math.max(0, y - .65) * alpha;
      shadows += Math.max(0, .35 - y) * alpha;
    }
    if (!weight) return;
    const mean = sum / weight;
    const contrast = Math.sqrt(Math.max(0, squares / weight - mean*mean));
    const detail = Math.min(1, 2.2*contrast + .35*color/weight);
    const percent = x => Math.round(Math.min(.60, x)*100) / 100;
    state.readability = {
      dark: percent(.08 + .34*mean + .40*highlights/weight + .17*detail),
      light: percent(.08 + .34*(1-mean) + .40*shadows/weight + .17*detail),
      opacity: Math.round(65 + 23*detail),
      blur: Math.round(4 + 20*detail)
    };
    apply(state.readability);
  } catch {
    // An unavailable decoded frame leaves the profile's manual values intact.
  }
})
