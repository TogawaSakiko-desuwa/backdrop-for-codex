(state, selectMain) => {
  const { style, root, generation } = state;
  const sheet = style?.sheet;
  if (!sheet || !state.mediaReady || state.refreshWorkspace) return;

  // Native CSS handles reviewed surfaces immediately. If the shell moves its
  // paint elsewhere, inspect the short path from #root through the displayed
  // main to its viewport, plus passive backings preceding that path. Never
  // rewrite app nodes or interpolate a page-provided string.
  const typedMain = 'main[data-app-shell-main-surface="default"]';
  const untypedMain = 'main:not([data-app-shell-main-surface])';
  const wrapper = ':is(div,section):not([role],[tabindex],[contenteditable],[hidden],[inert],[aria-hidden="true"])';
  const decoration = 'div[aria-hidden="true"]:empty:not([role],[tabindex],[contenteditable],[hidden],[inert])';
  const owned = (node, id) => node?.isConnected && document.getElementById(id) === node &&
    node.dataset.codexWallpaperOwner === "codex-wallpaper" &&
    node.dataset.codexWallpaperGeneration === String(generation);
  const owns = () => !state.cleaned && globalThis.__codexWallpaperOwnedState_v1 === state &&
    state.generation === generation && state.style === style && style.sheet === sheet &&
    state.root === root && owned(root, "codex-wallpaper-owned-root") && owned(style, "codex-wallpaper-owned-style");

  // A descendant :has() on the frame or backing owner can walk the entire
  // retained thread whenever the editor replaces a text node. Try the current
  // depths first. Each new path implies an existing descendant alternative;
  // the original alternatives still handle a remount before the next probe.
  const direct = (ancestor, node, selector) => {
    let path = "> " + selector;
    for (let i = 0; node && i < 12; i++) {
      node = node.parentElement;
      if (node === ancestor) return path;
      path = "> * " + path;
    }
    return null;
  };
  let hints;
  const preferDepth = (main, pane, viewport, route, excluded) => {
    if (!main.matches(typedMain)) return;
    try {
      if (!hints) {
        hints = [];
        for (const group of sheet.cssRules) {
          for (const target of group.cssRules || []) {
            const original = target.selectorText;
            if (!original?.includes(typedMain)) continue;
            const backing = original.includes("[data-app-shell-surface-backing=");
            if (!backing && !original.includes("[data-app-shell-workspace-tab-chrome]")) continue;
            const has = ":has(";
            const at = original.lastIndexOf(has);
            if (at < 0 || !original.slice(at).includes(typedMain + " :is(")) continue;
            hints.push({ target, backing, ownerSelector: original.slice(0, at),
              prefix: original.slice(0, at + has.length), fallback: original.slice(at + has.length) });
          }
        }
      }
      const canvas = direct(main, pane, viewport);
      if (!canvas) return;
      for (const hint of hints) {
        const owner = main.closest(hint.ownerSelector);
        if (!owner) continue;
        const start = direct(owner, main, typedMain);
        const end = hint.backing ? direct(pane, route,
          '[data-app-shell-active-page="true"]:not(:is(' + excluded + ') *)') : "";
        if (!start || end === null) continue;
        const path = start + " " + canvas + (end ? " " + end : "");
        if (hint.path === path) continue;
        hint.target.selectorText = hint.prefix + path + ", " + hint.fallback;
        hint.path = path;
      }
    } catch {
      // An unsupported CSSOM representation must not disable measured paint.
      hints = [];
    }
  };

  let rule;
  let current = new Map();
  let observer;
  const replace = next => {
    if (next.size === current.size && [...next].every(([s, kind]) => current.get(s) === kind)) return;
    if (rule) {
      const index = Array.from(sheet.cssRules).indexOf(rule);
      if (index !== -1) sheet.deleteRule(index);
      rule = null;
    }
    current = new Map();
    if (!next.size) return;
    const css = '@media (forced-colors: none) { ' + [...next].map(([selector, gradient]) =>
      selector + ' { background-color: transparent !important;' +
        (gradient ? ' background-image: none !important;' : '') + ' }').join(' ') + ' }';
    rule = sheet.cssRules[sheet.insertRule(css, sheet.cssRules.length)];
    current = next;
  };

  const inspect = (next, watch, gradients) => {
    if (document.hidden || !matchMedia("(forced-colors: none)").matches) return;
    const selection = selectMain();
    if (!selection) return;
    const { main, viewport, excluded, isDisplayed } = selection;
    const eligible = ":not(:is(" + excluded + ") *)";
    const mainSelector = main.hasAttribute("data-app-shell-main-surface") ? typedMain : untypedMain;
    if (!main.matches(mainSelector) || main.closest(excluded)) return;
    const app = document.getElementById("root");
    const area = main.getBoundingClientRect();
    if (area.width < innerWidth / 4 || area.height < innerHeight / 2 || !main.checkVisibility()) return;
    const routes = main.querySelectorAll("[data-app-shell-active-page]");
    const route = Array.from(routes).find(node =>
      node.matches('[data-app-shell-active-page="true"]') && !node.closest(excluded) &&
      node.closest("main") === main && isDisplayed(node));
    if (routes.length && !route && !main.closest('[data-app-shell-active-page="true"]')) return;

    const covers = node => {
      const box = node.getBoundingClientRect();
      return box.left <= area.left + 2 && box.right >= area.right - 2 &&
        box.top <= area.top + 2 && box.bottom >= area.bottom - 2;
    };
    const consider = (node, selector, passive) => {
      if (!covers(node)) return;
      selector += eligible;
      const base = getComputedStyle(node);
      if (base.visibility !== "visible") return;
      if (passive && (base.position !== "absolute" || base.pointerEvents !== "none" ||
          Number(base.zIndex) > 0)) return;
      const paints = [];
      for (const pseudo of ["", "::before", "::after"]) {
        const paint = pseudo ? getComputedStyle(node, pseudo) : base;
        if (pseudo && (paint.content !== '""' || paint.position !== "absolute" ||
            paint.pointerEvents !== "none" || (!passive && !(Number(paint.zIndex) < 0)) ||
            parseFloat(paint.width) < node.clientWidth - 2 || parseFloat(paint.height) < node.clientHeight - 2 ||
            ![paint.top, paint.right, paint.bottom, paint.left].every(v => v === "0px"))) continue;
        // Do not suppress artwork, icons or a host's media surface.
        const gradient = paint.backgroundImage.startsWith("linear-gradient(");
        if (paint.backgroundImage !== "none" && (!gradient || paint.backgroundImage.includes("url("))) continue;
        const target = "body > #root " + selector + pseudo;
        // Our own rule makes a measured surface transparent on the next
        // heartbeat. Keep it only while all structural checks still hold.
        if (current.has(target) || paint.backgroundColor !== "rgba(0, 0, 0, 0)" || gradient) {
          paints.push([target, gradient || current.get(target) === true]);
        }
      }
      if (!paints.length) return;
      const matches = app.querySelectorAll(selector);
      if (matches.length !== 1 || matches[0] !== node) return;
      for (const [target, gradient] of paints) next.set(target, gradient);
      watch.add(node);
      if (paints.some(([, gradient]) => gradient)) gradients.add(node);
    };

    const backings = (branch, owner) => {
      let sibling = branch.previousElementSibling;
      for (let i = 0; sibling && i < 12; i++, sibling = sibling.previousElementSibling) {
        if (sibling.matches(decoration)) {
          consider(sibling, owner + " > " + decoration, true);
        } else if (sibling.matches(wrapper) && sibling.childElementCount === 1 &&
                   sibling.firstElementChild.matches(decoration)) {
          watch.add(sibling);
          consider(sibling.firstElementChild, owner + " > " + wrapper + " > " + decoration, true);
        }
      }
    };
    // Use only fixed selector fragments and measured depth, never positions
    // among siblings. Every emitted selector must identify just one element.
    const climb = (start, end, anchor, prefix, limit) => {
      let branch = start;
      let path = anchor;
      for (let depth = 0; depth < limit; depth++) {
        const parent = branch.parentElement;
        if (!parent || parent === end || !parent.matches(wrapper)) break;
        watch.add(parent);
        const owner = prefix + wrapper + ":has(> " + path + ")";
        consider(parent, owner, false);
        backings(branch, owner);
        branch = parent;
        path = ":is(div,section) > " + path;
      }
    };
    watch.add(app);
    watch.add(main);
    consider(main, mainSelector, false);
    climb(main, app, mainSelector, "", 8);
    const pane = main.querySelector(viewport);
    if (pane && pane.closest("main") === main && !pane.closest(excluded) && isDisplayed(pane)) {
      climb(pane, main, viewport, mainSelector + " ", 4);
      preferDepth(main, pane, viewport, route, excluded);
    }
  };

  const stop = () => {
    observer?.disconnect();
    document.removeEventListener("visibilitychange", refresh);
    if (state.stopWorkspace === stop) {
      state.refreshWorkspace = null;
      state.stopWorkspace = null;
    }
  };
  const refresh = changes => {
    try {
      if (!owns() || state.refreshWorkspace !== refresh) return stop();
      // A suppressed gradient can become artwork on remount or theme change.
      // Re-measure its native value within the same task, before the next
      // paint. Steady-state heartbeats never toggle or rewrite the sheet.
      if (Array.isArray(changes) && [...current.values()].includes(true) &&
          changes.some(c => c.type === "attributes" || c.removedNodes.length)) replace(new Map());
      const next = new Map();
      const watch = new Set();
      const gradients = new Set();
      inspect(next, watch, gradients);
      replace(next);
      observer?.disconnect();
      if (!next.size) return;
      // Revoke a fallback on replacement without waiting for the next host
      // heartbeat. No subtree or character-data observation of the work page.
      observer ??= new MutationObserver(refresh);
      const structural = ["aria-hidden", "hidden", "role", "tabindex", "inert", "contenteditable",
        "data-app-shell-main-surface", "data-app-shell-active-page"];
      for (const node of watch) observer.observe(node, {
        childList: true,
        attributeFilter: gradients.has(node) ? [...structural, "class", "style"] : structural
      });
      if (gradients.size) observer.observe(document.documentElement, { attributeFilter: ["class", "data-theme"] });
    } catch {
      // A renderer without the necessary CSS/geometry APIs keeps the static
      // sheet. Never turn a layout miss into a failed media lease.
      stop();
      if (owns()) replace(new Map());
    }
  };
  state.stopWorkspace = stop;
  state.refreshWorkspace = refresh;
  document.addEventListener("visibilitychange", refresh);
  refresh();
}
