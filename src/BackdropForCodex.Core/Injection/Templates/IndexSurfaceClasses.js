state => {
  const app = document.getElementById("root");
  const style = state.style;
  const sheet = style?.sheet;
  if (!app || !sheet || !state.mediaReady || state.stopModuleIndex) return;

  // A [class] test in any :has() makes an unrelated badge's class change
  // invalidate ancestors across the window in Blink. Substitute exact names
  // only in the owned CSSOM. The original style text remains the fallback.
  const pair = /\[class\^="(_(?:[tT]able(?:Container|WideBlock|Scroller|Wrapper)?|markdownContent)_)"], \[class\*=" \1"]/g;
  const names = new Map();
  const targets = [];
  const owns = () => !state.cleaned && globalThis.__codexWallpaperOwnedState_v1 === state &&
    state.style === style && style.sheet === sheet && style.isConnected &&
    document.getElementById("codex-wallpaper-owned-style") === style &&
    style.dataset.codexWallpaperOwner === "codex-wallpaper" &&
    style.dataset.codexWallpaperGeneration === String(state.generation);

  let observer;
  const stop = () => {
    observer?.disconnect();
    if (state.stopModuleIndex === stop) state.stopModuleIndex = null;
  };
  const restore = () => {
    stop();
    if (!owns()) return;
    for (const [rule, original] of targets) rule.selectorText = original;
  };
  const render = () => {
    for (const [rule, original] of targets) {
      const selector = original.replace(pair, (_, prefix) => {
        const set = names.get(prefix);
        return set.size ? Array.from(set).join(", ") : ":not(*)";
      });
      if (rule.selectorText !== selector) rule.selectorText = selector;
    }
  };

  try {
    if (!owns()) return;
    // Table rules live inside @scope while previews are directly in @media.
    // Walk the owned grouping rules once, including on a capability downgrade.
    const collect = rules => {
      for (const rule of rules) {
        const selector = rule.selectorText;
        if (!selector && rule.cssRules) collect(rule.cssRules);
        if (!selector?.includes(":has(")) continue;
        const matches = [...selector.matchAll(pair)];
        if (!matches.length) continue;
        for (const [, prefix] of matches) names.set(prefix, new Set());
        targets.push([rule, selector]);
      }
    };
    collect(sheet.cssRules);
    if (!targets.length) return;
    if (!state.advancedSurfacesEnabled) {
      // Startup can retain guarded, inactive rules. Drop the wildcard tests
      // without scanning or observing a page with advanced surfaces disabled.
      render();
      return;
    }

    const possible = '[class*="_table"], [class*="_Table"], [class*="_markdownContent_"]';
    let changed = false;
    const read = element => {
      if (!element.matches(possible)) return;
      for (const token of element.classList) {
        const prefix = token.slice(0, token.indexOf("_", 1) + 1);
        const set = names.get(prefix);
        if (!set || set.has("." + token)) continue;
        // Never interpolate arbitrary selectors or grow a list without bound.
        if (set.size >= 4 || !/^_[a-zA-Z]+_[a-zA-Z0-9_-]{1,80}$/.test(token)) {
          throw new Error("Unsupported surface class");
        }
        set.add("." + CSS.escape(token));
        changed = true;
      }
    };
    const scan = element => {
      read(element);
      if (!element.childElementCount) return;
      for (const child of element.querySelectorAll(possible)) read(child);
    };
    scan(app);
    render();

    // React loads some modules lazily. Removal and reuse of known classes
    // are already handled by the browser. Only new names need a rule edit.
    observer = new MutationObserver(records => {
      try {
        if (!owns()) return stop();
        if (!app.isConnected) return restore();
        changed = false;
        for (const record of records) {
          if (record.target === app.parentElement) continue;
          if (record.type === "attributes") {
            read(record.target);
          } else {
            for (const node of record.addedNodes) {
              if (node.nodeType === 1 && node.isConnected) scan(node);
            }
          }
        }
        if (changed) render();
      } catch {
        restore();
      }
    });
    observer.observe(app, { subtree: true, childList: true, attributeFilter: ["class"] });
    if (app.parentElement) observer.observe(app.parentElement, { childList: true });
    state.stopModuleIndex = stop;
  } catch {
    restore();
  }
}
