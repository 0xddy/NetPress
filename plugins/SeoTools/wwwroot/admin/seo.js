import { action, base, createApp, link, node, notice, showError, statusHost, t } from "./shared.js";
import { overviewPage, setupPage } from "./overview.js";
import { settingsPage } from "./settings.js";
import { toolsPage, transferPage, robotsPage } from "./tools.js";
import { bulkPage } from "./bulk.js";

const PLUGIN_MENU_ID = "netpress.seo-tools";
const HIST_TRACKER_KEY = Symbol.for("netpress.seoTools.historyTracker");

function nativeEntryIndex() {
  const idx = window.navigation?.currentEntry?.index;
  return typeof idx === "number" && idx >= 0 ? idx : null;
}

function isPlainObject(value) {
  if (value === null || typeof value !== "object" || Array.isArray(value)) return false;
  if (Object.prototype.toString.call(value) !== "[object Object]") return false;
  const proto = Object.getPrototypeOf(value);
  return proto === null || proto === Object.prototype || Object.getPrototypeOf(proto) === null;
}

function readSeoKey(state) {
  if (!isPlainObject(state) || !Object.hasOwn(state, "npSeoKey")) return null;
  const key = state.npSeoKey;
  return (typeof key === "string" && key.length > 0) || typeof key === "number" ? key : null;
}

function currentHref() {
  return `${window.location.pathname}${window.location.search}${window.location.hash}`;
}

function sameState(a, b, depth = 0) {
  if (Object.is(a, b)) return true;
  if (depth > 8 || a === null || b === null || typeof a !== "object" || typeof b !== "object") return false;
  if (Array.isArray(a) || Array.isArray(b)) {
    if (!Array.isArray(a) || !Array.isArray(b) || a.length !== b.length) return false;
    for (let i = 0; i < a.length; i += 1) {
      if (!sameState(a[i], b[i], depth + 1)) return false;
    }
    return true;
  }
  if (a instanceof Date || b instanceof Date) {
    return a instanceof Date && b instanceof Date && Object.is(a.getTime(), b.getTime());
  }
  if (!isPlainObject(a) || !isPlainObject(b)) return false;
  const keysA = Object.keys(a);
  const keysB = Object.keys(b);
  if (keysA.length !== keysB.length) return false;
  for (let i = 0; i < keysA.length; i += 1) {
    const k = keysA[i];
    if (!Object.hasOwn(b, k) || !sameState(a[k], b[k], depth + 1)) return false;
  }
  return true;
}

function getHistoryTracker() {
  let tracker = window[HIST_TRACKER_KEY];
  if (tracker) return tracker;

  const initLen = typeof window.history.length === "number" && window.history.length > 0 ? window.history.length : 1;
  const origPush = window.history.pushState;
  const origReplace = window.history.replaceState;
  const sessionNonce = `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`;
  let lastPopHref = null;

  tracker = {
    pos: nativeEntryIndex() ?? Math.max(0, initLen - 1),
    lastLen: initLen,
    nextKey: 1,
    sawPop: false,
    entries: new Map(),
    keyToPos: new Map(),
    listeners: new Set(),
    internalDepth: 0,
    allocKey(excludeKey = null) {
      let key;
      do {
        key = `${sessionNonce}:${this.nextKey}`;
        this.nextKey += 1;
      } while (key === excludeKey || this.keyToPos.has(key));
      return key;
    },
    subscribe(fn) {
      this.listeners.add(fn);
      return () => { this.listeners.delete(fn); };
    },
    notify(pos) {
      for (const fn of this.listeners) fn(pos);
    },
    truncateAfter(pos) {
      for (const [entryPos, entry] of this.entries) {
        if (entryPos > pos) {
          if (entry.key !== null && this.keyToPos.get(entry.key) === entryPos) this.keyToPos.delete(entry.key);
          this.entries.delete(entryPos);
        }
      }
    },
    record(pos, href, state, key) {
      const existing = this.entries.get(pos);
      if (existing && existing.key !== null && existing.key !== key && this.keyToPos.get(existing.key) === pos) {
        this.keyToPos.delete(existing.key);
      }
      this.entries.set(pos, { href, state, key });
      if (key !== null) this.keyToPos.set(key, pos);
    },
    reanchorPrevious(oldPrevPos, expectedPrevPos) {
      if (oldPrevPos === expectedPrevPos) return;
      const shift = expectedPrevPos - oldPrevPos;
      const shifted = [];
      for (const [entryPos, entry] of this.entries) {
        const nextEntryPos = entryPos + shift;
        if (nextEntryPos >= 0 && nextEntryPos <= expectedPrevPos) shifted.push([nextEntryPos, entry]);
      }
      this.entries.clear();
      this.keyToPos.clear();
      for (const [entryPos, entry] of shifted) {
        this.entries.set(entryPos, entry);
        if (entry.key !== null) this.keyToPos.set(entry.key, entryPos);
      }
      this.notify(expectedPrevPos);
    },
    syncExternalGrowth() {
      const nat = nativeEntryIndex();
      if (nat !== null) {
        this.pos = nat;
        return;
      }
      const len = typeof window.history.length === "number" ? window.history.length : null;
      if (len !== null && len > this.lastLen && len < 50) {
        this.pos = len - 1;
        this.lastLen = len;
        this.truncateAfter(this.pos);
        const curState = window.history.state;
        this.record(this.pos, currentHref(), curState, readSeoKey(curState));
        this.notify(this.pos);
      }
    },
    resolveIncomingPos(excludePos = null) {
      const nat = nativeEntryIndex();
      if (nat !== null) return nat;
      const curState = window.history.state;
      const key = readSeoKey(curState);
      if (key !== null && this.keyToPos.has(key)) return this.keyToPos.get(key);
      const href = currentHref();
      let bestPos = null;
      let bestDist = Infinity;
      for (const [entryPos, entry] of this.entries) {
        if (excludePos !== null && entryPos === excludePos) continue;
        if (entry.href === href && sameState(entry.state, curState)) {
          const dist = excludePos !== null ? Math.abs(excludePos - entryPos) : entryPos;
          if (dist < bestDist) {
            bestDist = dist;
            bestPos = entryPos;
          }
        }
      }
      return bestPos;
    },
    runHistory(origFn, isPush, args, isInternal) {
      const hasLiveLen = typeof window.history.length === "number";
      lastPopHref = null;
      const beforePos = this.pos;
      const beforeLen = hasLiveLen ? window.history.length : this.lastLen;
      const rawState = args[0];
      let nextState = rawState;
      if (!isInternal && isPlainObject(rawState) && Object.hasOwn(rawState, "npSeoKey")) {
        const keyPos = this.keyToPos.get(rawState.npSeoKey);
        if (isPush || keyPos !== beforePos) {
          nextState = { ...rawState, npSeoKey: this.allocKey(rawState.npSeoKey) };
        }
      }
      let result;
      if (args.length >= 3) result = origFn.call(window.history, nextState, args[1], args[2]);
      else if (args.length === 2) result = origFn.call(window.history, nextState, args[1]);
      else result = origFn.call(window.history, nextState);

      const nat = nativeEntryIndex();
      const afterLen = hasLiveLen ? window.history.length : beforeLen + (isPush ? 1 : 0);
      let nextPos = beforePos;
      if (nat !== null) {
        nextPos = nat;
      } else if (isPush) {
        if (hasLiveLen && afterLen >= 2 && (afterLen < 50 || beforeLen < 50)) {
          nextPos = afterLen - 1;
          if (!this.sawPop && beforeLen >= afterLen && nextPos <= beforePos) {
            this.reanchorPrevious(beforePos, Math.max(0, nextPos - 1));
          }
        } else {
          const preGrowth = hasLiveLen && afterLen > this.lastLen ? afterLen - this.lastLen - 1 : 0;
          nextPos = beforePos + 1 + Math.max(0, preGrowth);
        }
      } else if (hasLiveLen && afterLen > this.lastLen && (afterLen < 50 || beforeLen < 50)) {
        nextPos = afterLen - 1;
      }

      this.pos = nextPos;
      this.lastLen = afterLen;
      if (isPush) this.truncateAfter(nextPos);
      const actualState = window.history.state;
      this.record(nextPos, currentHref(), actualState, readSeoKey(actualState));
      if (!isInternal) this.notify(nextPos);
      return result;
    },
    pushNative(state, url) {
      if (typeof origPush !== "function") return undefined;
      this.internalDepth += 1;
      try {
        return this.runHistory(origPush, true, [state, "", url], true);
      } finally {
        this.internalDepth -= 1;
      }
    },
    replaceNative(state, url) {
      if (typeof origReplace !== "function") return undefined;
      this.internalDepth += 1;
      try {
        return this.runHistory(origReplace, false, [state, "", url], true);
      } finally {
        this.internalDepth -= 1;
      }
    },
  };

  tracker.record(tracker.pos, currentHref(), window.history.state, readSeoKey(window.history.state));

  const wrap = (orig, isPush) => {
    if (typeof orig !== "function") return null;
    return function patchedHistoryState() {
      return tracker.runHistory(orig, isPush, arguments, tracker.internalDepth > 0);
    };
  };
  try {
    const wrappedPush = wrap(origPush, true);
    const wrappedReplace = wrap(origReplace, false);
    if (wrappedPush) window.history.pushState = wrappedPush;
    if (wrappedReplace) window.history.replaceState = wrappedReplace;
  } catch {
    // 只读 history 属性环境保留原生实现。
  }

  window.addEventListener("np:app-popstate", () => {
    lastPopHref = currentHref();
  }, true);

  window.addEventListener("popstate", () => {
    const hasLiveLen = typeof window.history.length === "number";
    const len = hasLiveLen ? window.history.length : tracker.lastLen;
    if (hasLiveLen && len > tracker.lastLen) {
      const nextPos = (len < 50 || tracker.lastLen < 50) ? len - 1 : tracker.pos + (len - tracker.lastLen);
      tracker.pos = nextPos;
      tracker.lastLen = len;
      tracker.truncateAfter(nextPos);
      const curState = window.history.state;
      const hrefNow = currentHref();
      tracker.record(nextPos, hrefNow, curState, readSeoKey(curState));
      lastPopHref = hrefNow;
      tracker.notify(nextPos);
      return;
    }
    tracker.sawPop = true;
    lastPopHref = currentHref();
    const incoming = tracker.resolveIncomingPos(tracker.pos);
    if (incoming !== null) tracker.pos = incoming;
    if (hasLiveLen) tracker.lastLen = len;
  }, false);

  window.addEventListener("hashchange", () => {
    const nat = nativeEntryIndex();
    const hasLiveLen = typeof window.history.length === "number";
    const len = hasLiveLen ? window.history.length : tracker.lastLen;
    const hrefNow = currentHref();
    if (nat !== null) {
      tracker.pos = nat;
      tracker.lastLen = len;
      const curState = window.history.state;
      tracker.record(nat, hrefNow, curState, readSeoKey(curState));
      if (hrefNow !== lastPopHref) {
        lastPopHref = null;
        tracker.notify(nat);
      }
      return;
    }
    if (hasLiveLen && len > tracker.lastLen) {
      const nextPos = (len < 50 || tracker.lastLen < 50) ? len - 1 : tracker.pos + (len - tracker.lastLen);
      tracker.pos = nextPos;
      tracker.lastLen = len;
      tracker.truncateAfter(nextPos);
      const curState = window.history.state;
      tracker.record(nextPos, hrefNow, curState, readSeoKey(curState));
      lastPopHref = null;
      tracker.notify(nextPos);
      return;
    }
    if (hrefNow !== lastPopHref && tracker.entries.get(tracker.pos)?.href !== hrefNow) {
      const nextPos = (hasLiveLen && len !== tracker.lastLen && len >= 2 && (len < 50 || tracker.lastLen < 50))
        ? len - 1
        : tracker.pos + 1;
      tracker.pos = nextPos;
      tracker.lastLen = len;
      tracker.truncateAfter(nextPos);
      const curState = window.history.state;
      tracker.record(nextPos, hrefNow, curState, readSeoKey(curState));
      lastPopHref = null;
      tracker.notify(nextPos);
      return;
    }
    tracker.lastLen = len;
  }, false);

  window[HIST_TRACKER_KEY] = tracker;
  return tracker;
}

function normalizePath(pathname) {
  return (pathname || base).replace(/\/+$/, "");
}

function suffixFromPath(pathname) {
  const normalized = normalizePath(pathname);
  if (normalized === base) return "";
  if (normalized.startsWith(`${base}/`)) return normalized.slice(base.length);
  return null;
}

export default function mount(el, ctx) {
  const host = node("div", { class: "np-admin-page seo-admin" });
  const app = createApp(host, ctx);
  const routes = [
    ["", t("Overview"), t("Site SEO"), "manage", (routeApp) => overviewPage(routeApp, "")],
    ["/tasks", t("Tasks"), t("SEO tasks"), "manage", (routeApp) => overviewPage(routeApp, "/tasks")],
    ["/alerts", t("Alerts"), t("SEO alerts"), "manage", (routeApp) => overviewPage(routeApp, "/alerts")],
    ["/setup", t("First-time setup"), t("First-time SEO configuration"), "manage", (routeApp) => setupPage(routeApp)],
    ["/settings", t("Settings"), t("SEO settings"), "manage", (routeApp) => settingsPage(routeApp)],
    ["/tools", t("Tools"), t("SEO tools"), "manage", (routeApp) => toolsPage(routeApp)],
    ["/bulk", t("Bulk editor"), t("Bulk SEO editor"), "bulk", (routeApp) => bulkPage(routeApp)],
    ["/transfer", t("Import and export"), t("SEO import and export"), "manage", (routeApp) => transferPage(routeApp)],
    ["/robots", t("robots.txt editor"), t("robots.txt editor"), "manage", (routeApp) => robotsPage(routeApp)],
  ];
  const findRoute = (suffix) => routes.find(([path]) => path === suffix);
  const isToolSubpage = (suffix) => ["/bulk", "/transfer", "/robots"].includes(suffix);
  const manage = app.can("manage");
  const entries = routes.filter(([suffix, , , cap]) => app.can(cap)
    && (manage ? !isToolSubpage(suffix) : true));

  let activeSuffix = suffixFromPath(app.url.pathname) ?? "";
  const tabDefs = [];
  const nav = node("nav", { class: "np-tabs np-tabs--line seo-tabs", role: "tablist", "aria-label": t("Site SEO navigation") },
    entries.map(([suffix, name]) => {
      const id = `seo-tab-${suffix.slice(1) || "overview"}`;
      const tabEl = link(name, base + suffix, {
        id,
        class: "np-tabs__item",
        role: "tab",
        "aria-controls": "seo-content",
      });
      tabDefs.push({ suffix, el: tabEl });
      return tabEl;
    }));

  const toolbar = node("div", { class: "seo-back", hidden: true }, action(t("All tools"), `${base}/tools`));
  const status = statusHost();
  const content = node("div", { id: "seo-content", class: "seo-content", role: "tabpanel" });
  host.append(nav, toolbar, status, content);
  el.replaceChildren(host);

  let routeAbort = null;
  let beforeNavigate = null;
  let routeUpdater = null;
  let renderSeq = 0;
  const tracker = getHistoryTracker();
  tracker.syncExternalGrowth();
  let mountedPos = tracker.pos;
  const unsubTracker = tracker.subscribe((pos) => { mountedPos = pos; });
  let acceptedHref = currentHref();
  let restoringHistory = false;
  try {
    const curState = window.history.state;
    const nat = nativeEntryIndex();
    if (nat !== null) {
      tracker.record(nat, acceptedHref, curState, readSeoKey(curState));
    } else if (curState == null || isPlainObject(curState)) {
      const existingKey = readSeoKey(curState);
      if (existingKey !== null && tracker.keyToPos.get(existingKey) === mountedPos) {
        tracker.record(mountedPos, acceptedHref, curState, existingKey);
      } else {
        const key = tracker.allocKey();
        tracker.replaceNative({ ...(curState ?? {}), npSeoKey: key }, acceptedHref);
        mountedPos = tracker.pos;
      }
    } else {
      tracker.record(mountedPos, acceptedHref, curState, null);
    }
  } catch {
    // 忽略受限历史环境的状态写入失败。
  }

  function syncSidebar(suffix) {
    const parent = document.querySelector(`#np-menu li[data-np-nav="${PLUGIN_MENU_ID}"]`);
    if (!parent) return;
    let key = suffix.slice(1) || "overview";
    if (key === "tasks" || key === "alerts") key = "overview";
    else if (key === "transfer" || key === "robots") key = "tools";
    const targetNav = `${PLUGIN_MENU_ID}:${key}`;
    for (const item of parent.querySelectorAll(":scope > .np-menu__sub > li[data-np-nav]")) {
      const current = item.getAttribute("data-np-nav") === targetNav;
      item.classList.toggle("is-current", current);
      const anchor = item.querySelector(":scope > a");
      if (anchor) {
        if (current) anchor.setAttribute("aria-current", "page");
        else anchor.removeAttribute("aria-current");
      }
    }
  }

  function syncChrome() {
    const toolPage = isToolSubpage(activeSuffix);
    toolbar.hidden = !(toolPage && manage);
    let activeTabEl = null;
    for (const { suffix, el: tabEl } of tabDefs) {
      const current = activeSuffix === suffix || (suffix === "/tools" && toolPage);
      tabEl.classList.toggle("is-current", current);
      tabEl.setAttribute("aria-selected", current ? "true" : "false");
      tabEl.tabIndex = current ? 0 : -1;
      if (current) {
        tabEl.setAttribute("aria-current", "page");
        activeTabEl = tabEl;
      } else {
        tabEl.removeAttribute("aria-current");
      }
    }
    if (activeTabEl) content.setAttribute("aria-labelledby", activeTabEl.id);
    else content.removeAttribute("aria-labelledby");
    const route = findRoute(activeSuffix);
    if (route) {
      const pageTitle = route[2];
      const headingEl = document.querySelector(".np-page-head > .np-h1, .np-page-head h1");
      if (headingEl) headingEl.textContent = pageTitle;
      const parts = document.title.split(" · ");
      if (parts.length > 1) document.title = `${pageTitle} · ${parts.slice(1).join(" · ")}`;
    }
    syncSidebar(activeSuffix);
  }

  async function renderRoute() {
    const seq = ++renderSeq;
    const route = findRoute(activeSuffix);
    routeAbort?.abort();
    routeAbort = new AbortController();
    beforeNavigate = null;
    routeUpdater = null;
    status.replaceChildren();
    if (!route || !app.can(route[3])) {
      content.replaceChildren(notice(t("You do not have permission to open this page."), "warning"));
      return;
    }

    content.replaceChildren(notice(t("Loading…")));
    const combinedSignal = AbortSignal.any([app.signal, routeAbort.signal]);
    const isCurrentRender = () => seq === renderSeq && !combinedSignal.aborted && !app.disposed;
    const routeApp = Object.create(app, {
      signal: { value: combinedSignal },
      disposed: { get: () => app.disposed || combinedSignal.aborted },
      data: { get: () => app.data, set: (value) => { app.data = value; } },
      url: { get: () => app.url, set: (value) => { app.url = value; } },
      request: {
        value: (path, opts = {}) => {
          const reqSignal = opts.signal ? AbortSignal.any([combinedSignal, opts.signal]) : combinedSignal;
          return app.request(path, { ...opts, signal: reqSignal });
        },
      },
      navigate: { value: (href, opts) => navigateTo(href, opts) },
      pushHistory: {
        value: (href) => {
          if (!isCurrentRender()) return;
          tracker.syncExternalGrowth();
          acceptedHref = href;
          const curState = window.history.state;
          if (nativeEntryIndex() !== null && curState != null && !isPlainObject(curState)) {
            tracker.pushNative(curState, href);
          } else {
            const baseState = isPlainObject(curState) ? curState : {};
            const nextState = nativeEntryIndex() === null
              ? { ...baseState, npSeoKey: tracker.allocKey() }
              : baseState;
            tracker.pushNative(nextState, href);
          }
          mountedPos = tracker.pos;
          try {
            app.url = new URL(href, window.location.origin);
          } catch {
            // 忽略非法相对地址。
          }
        },
      },
      setBeforeNavigate: { value: (guard) => { if (isCurrentRender()) beforeNavigate = guard; } },
      onRouteUpdate: { value: (updater) => { if (isCurrentRender()) routeUpdater = updater; } },
    });

    try {
      const rendered = await route[4](routeApp);
      if (!isCurrentRender()) return;
      content.replaceChildren(rendered);
    } catch (error) {
      if (isCurrentRender()) {
        content.replaceChildren();
        showError(status, error, () => { void renderRoute(); });
      }
    }
  }

  async function navigateTo(href, { pushHistory = true, replace = false, skipGuard = false } = {}) {
    let targetUrl;
    try {
      targetUrl = new URL(href, window.location.origin);
    } catch {
      return false;
    }
    if (targetUrl.origin !== window.location.origin) return false;
    const nextSuffix = suffixFromPath(targetUrl.pathname);
    if (nextSuffix === null) return false;
    const targetRoute = findRoute(nextSuffix);
    if (!targetRoute || !app.can(targetRoute[3])) return false;

    if (!skipGuard && beforeNavigate && beforeNavigate(targetUrl) === false) {
      return true;
    }

    const nextHref = `${targetUrl.pathname}${targetUrl.search}${targetUrl.hash}`;
    if (pushHistory) {
      tracker.syncExternalGrowth();
      const hrefNow = currentHref();
      if (nextHref !== hrefNow) {
        const nextState = nativeEntryIndex() === null ? { npSeoKey: tracker.allocKey() } : null;
        if (replace) tracker.replaceNative(nextState, nextHref);
        else tracker.pushNative(nextState, nextHref);
        mountedPos = tracker.pos;
      }
    }
    acceptedHref = nextHref;

    app.url = targetUrl;
    if (nextSuffix === activeSuffix && routeUpdater && app.data) {
      syncChrome();
      routeUpdater(targetUrl);
      return true;
    }

    activeSuffix = nextSuffix;
    syncChrome();
    if (app.data) {
      await renderRoute();
    }
    return true;
  }

  host.addEventListener("click", (event) => {
    if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    const anchor = event.target instanceof Element ? event.target.closest("a[href]") : null;
    if (!anchor || anchor.hasAttribute("download") || (anchor.target && anchor.target !== "_self")) return;
    let url;
    try {
      url = new URL(anchor.href, window.location.origin);
    } catch {
      return;
    }
    if (url.origin !== window.location.origin) return;
    const nextSuffix = suffixFromPath(url.pathname);
    if (nextSuffix === null) return;
    const route = findRoute(nextSuffix);
    if (!route || !app.can(route[3])) return;
    event.preventDefault();
    void navigateTo(url.href, { pushHistory: true });
  }, { signal: app.signal });

  nav.addEventListener("keydown", (event) => {
    const idx = tabDefs.findIndex((item) => item.el === event.target);
    if (idx < 0 || tabDefs.length === 0) return;
    let next = idx;
    if (event.key === "ArrowRight") next = (idx + 1) % tabDefs.length;
    else if (event.key === "ArrowLeft") next = (idx - 1 + tabDefs.length) % tabDefs.length;
    else if (event.key === "Home") next = 0;
    else if (event.key === "End") next = tabDefs.length - 1;
    else return;
    event.preventDefault();
    const target = tabDefs[next];
    void navigateTo(target.el.href, { pushHistory: true });
    target.el.focus();
  }, { signal: app.signal });

  window.addEventListener("np:app-popstate", (event) => {
    if (app.disposed || !host.isConnected) return;
    if (restoringHistory) {
      restoringHistory = false;
      event.preventDefault();
      return;
    }
    const targetUrl = new URL(window.location.href);
    const nextSuffix = suffixFromPath(targetUrl.pathname);
    if (nextSuffix === null) return;
    const route = findRoute(nextSuffix);
    if (!route || !app.can(route[3])) return;
    event.preventDefault();
    if (beforeNavigate && beforeNavigate(targetUrl) === false) {
      const stayPos = mountedPos;
      const incomingPos = tracker.resolveIncomingPos(stayPos);
      tracker.pos = stayPos;
      if (incomingPos !== null && incomingPos !== stayPos) {
        restoringHistory = true;
        window.history.go(stayPos - incomingPos);
      } else if (incomingPos === null) {
        restoringHistory = true;
        window.history.forward();
      } else {
        const curState = window.history.state;
        const restoreState = nativeEntryIndex() === null && (curState == null || isPlainObject(curState))
          ? { ...(curState ?? {}), npSeoKey: readSeoKey(curState) ?? tracker.allocKey() }
          : curState;
        tracker.replaceNative(restoreState, acceptedHref);
      }
      return;
    }
    const incomingPos = tracker.resolveIncomingPos(mountedPos);
    if (incomingPos !== null) {
      mountedPos = incomingPos;
      tracker.pos = incomingPos;
    }
    acceptedHref = `${targetUrl.pathname}${targetUrl.search}${targetUrl.hash}`;
    void navigateTo(targetUrl.href, { pushHistory: false, skipGuard: true });
  }, { signal: app.signal });

  async function load() {
    syncChrome();
    status.replaceChildren(notice(t("Loading…")));
    try {
      app.data = await app.request("/bootstrap");
      if (app.disposed) return;
      status.replaceChildren();
      await renderRoute();
    } catch (error) {
      if (!app.disposed) showError(status, error, load);
    }
  }

  const initialRoute = findRoute(activeSuffix);
  if (initialRoute && app.can(initialRoute[3])) void load();
  else {
    syncChrome();
    status.replaceChildren(notice(t("You do not have permission to open this page."), "warning"));
  }
  return () => {
    unsubTracker();
    routeAbort?.abort();
    app.dispose();
  };
}
