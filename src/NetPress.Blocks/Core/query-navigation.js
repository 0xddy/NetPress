// 局部查询翻页沿用真实页面地址；不兼容或加载失败时由普通页面导航接管。
(() => {
  const key = Symbol.for("netpress.query-navigation");
  if (window[key]) return;
  window[key] = true;
  const selector = '[data-np-query-enhanced="true"][data-np-query-key]';
  const reloadSelector = '[data-np-query-reload="true"]';
  const linksSelector = ".np-query-pagination a[href]";
  const adjacentSelector = "a.np-query-pagination-previous[href],a.np-query-pagination-next[href]";
  const pages = new Map();
  const cacheLimit = 12;
  const timeout = 10_000;
  let pending;
  let applied;
  let status;
  const scripts = new Set(Array.from(document.scripts, script => script.src || script.textContent));
  const styles = new Set(Array.from(document.querySelectorAll("style"), style => style.textContent));
  const state = () => ({ ...(history.state && typeof history.state === "object" ? history.state : {}), npQuery: { scroll: [scrollX, scrollY] } });
  const announce = text => {
    if (!status) {
      status = document.createElement("div");
      status.className = "screen-reader-text";
      status.setAttribute("role", "status");
      status.setAttribute("aria-live", "polite");
      document.body.append(status);
    }
    status.textContent = text || "";
  };
  // 其它查询的页码以当前地址为准，避免仍在旧 DOM 中的链接覆盖刚刚翻过的循环。
  const address = (root, href) => {
    const url = new URL(href, location.href);
    const current = new URL(location.href);
    const own = root.dataset.npQueryParameter || root.dataset.npQueryShared;
    const legacy = root.dataset.npQueryShared ? root.dataset.npQueryKey : null;
    const names = new Set([...current.searchParams.keys(), ...url.searchParams.keys()]);
    for (const name of names) {
      if (!name.startsWith("query-") || name === own) continue;
      url.searchParams.delete(name);
      if (name === legacy) continue;
      for (const value of current.searchParams.getAll(name)) url.searchParams.append(name, value);
    }
    return url;
  };
  const rootsIn = doc => Array.from(doc.querySelectorAll(selector)).filter(root => !root.parentElement?.closest(selector));
  const pageKey = url => url.origin + url.pathname + url.search;

  // 同一查询的链接会携带其它查询的页码。比较正文时忽略这些参数，再单独更新链接。
  function regionMarkup(root, url) {
    const copy = root.cloneNode(true);
    for (const link of copy.querySelectorAll(linksSelector)) {
      const address = new URL(link.getAttribute("href"), url);
      const own = link.closest(".np-query")?.dataset.npQueryParameter;
      for (const name of [...address.searchParams.keys()]) {
        if (name.startsWith("query-") && name !== own) address.searchParams.delete(name);
      }
      link.setAttribute("href", address.href);
    }
    return copy.outerHTML;
  }

  function readPage(doc, url, response) {
    if (doc.querySelector(reloadSelector)) return null;
    const regions = new Map();
    for (const root of rootsIn(doc)) {
      const id = root.dataset.npQueryKey;
      if (regions.has(id)) return null;
      regions.set(id, { root: response ? root : root.cloneNode(true), markup: regionMarkup(root, url) });
    }
    return { doc: response ? doc : null, response, regions, title: doc.title };
  }

  async function fetchPage(key) {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), timeout);
    try {
      const response = await fetch(key, { credentials: "same-origin", headers: { Accept: "text/html" }, signal: controller.signal });
      if (!response.ok || response.redirected || !response.headers.get("Content-Type")?.includes("text/html")) return null;
      const doc = new DOMParser().parseFromString(await response.text(), "text/html");
      return readPage(doc, key, response);
    } catch {
      return null;
    } finally {
      clearTimeout(timer);
    }
  }

  function remember(key, page) {
    pages.delete(key);
    pages.set(key, page);
    if (pages.size > cacheLimit) pages.delete(pages.keys().next().value);
    return page;
  }

  function prefetch(url) {
    const key = pageKey(url);
    return remember(key, pages.get(key) ?? fetchPage(key));
  }

  function captureInitialPage() {
    if (applied) return;
    const url = new URL(location.href);
    const page = readPage(document, url.href);
    if (!page) return;
    applied = page.regions;
    remember(pageKey(url), Promise.resolve(page));
  }

  function destination(link) {
    const root = link?.closest(".np-query");
    if (!root?.matches(selector) || link.hasAttribute("download") || (link.target && link.target !== "_self") || document.querySelector(reloadSelector)) return null;
    const shared = root.dataset.npQueryShared;
    if (shared && Array.from(document.querySelectorAll("[data-np-query-shared]"))
      .some(peer => peer !== root && peer.dataset.npQueryShared === shared)) return null;
    const url = address(root, link.href);
    return url.origin === location.origin && ["http:", "https:"].includes(url.protocol) ? { root, url } : null;
  }

  async function resources(doc, response) {
    const nonce = document.querySelector("script[nonce],style[nonce]")?.nonce;
    const csp = response.headers.get("Content-Security-Policy") || doc.querySelector('meta[http-equiv="Content-Security-Policy" i]')?.content || "";
    const trusted = Array.from(csp.matchAll(/'nonce-([^']+)'/g), match => match[1]);
    for (const style of doc.querySelectorAll("style")) {
      if (styles.has(style.textContent)) continue;
      // 不能把原本会被 CSP 拦截的作者 style 提升为站点排队资源。
      if (csp && (!style.nonce || !trusted.includes(style.nonce))) continue;
      if (csp && !nonce) throw new Error("Missing active CSP nonce");
      const copy = document.createElement("style");
      copy.textContent = style.textContent;
      if (nonce) copy.nonce = nonce;
      document.head.append(copy);
      styles.add(style.textContent);
    }
    for (const link of doc.querySelectorAll('link[rel="stylesheet"][href]')) {
      const href = new URL(link.getAttribute("href"), response.url || location.href).href;
      if (Array.from(document.querySelectorAll('link[rel="stylesheet"]')).some(item => item.href === href)) continue;
      const copy = document.createElement("link");
      for (const name of ["rel", "media", "integrity", "crossorigin"]) if (link.hasAttribute(name)) copy.setAttribute(name, link.getAttribute(name));
      copy.href = href;
      document.head.append(copy);
    }
    for (const script of doc.scripts) {
      const id = script.src || script.textContent;
      if (scripts.has(id) || !script.nonce || (csp && !trusted.includes(script.nonce))) continue;
      if (csp && !nonce) throw new Error("Missing active CSP nonce");
      const copy = document.createElement("script");
      if (nonce) copy.nonce = nonce;
      if (script.type) copy.type = script.type;
      if (script.src) {
        const source = new URL(script.getAttribute("src"), response.url || location.href);
        copy.src = source.href;
        copy.async = false;
        for (const name of ["integrity", "crossorigin"]) if (script.hasAttribute(name)) copy.setAttribute(name, script.getAttribute(name));
        await new Promise((resolve, reject) => { copy.onload = resolve; copy.onerror = reject; document.head.append(copy); });
      } else {
        copy.textContent = script.textContent;
        document.head.append(copy);
      }
      scripts.add(id);
    }
  }
  function clearPending() {
    if (!pending) return;
    clearTimeout(pending.loading);
    pending.busy.forEach(root => root.removeAttribute("aria-busy"));
    pending = null;
  }

  function focusResults(root) {
    const list = Array.from(root.querySelectorAll(".np-post-template")).find(item => item.closest(".np-query") === root);
    const link = list?.querySelector("a[href]");
    if (link) {
      link.focus();
      return;
    }
    const focus = list || root;
    if (!focus.hasAttribute("tabindex")) {
      focus.setAttribute("tabindex", "-1");
      focus.addEventListener("blur", () => focus.removeAttribute("tabindex"), { once: true });
    }
    focus.focus();
  }

  function updateLinks() {
    for (const link of document.querySelectorAll(linksSelector)) {
      const root = link.closest(".np-query");
      if (!root?.matches(selector + ",[data-np-query-shared]")) continue;
      const url = address(root, link.href);
      if (link.href !== url.href) link.href = url.href;
    }
  }

  async function navigate(url, target, restore) {
    if (!restore && pending?.href === url.href) return;
    clearPending();
    if (status) status.textContent = "";
    captureInitialPage();
    const roots = rootsIn(document);
    if (!applied || !roots.length) { location.assign(url.href); return; }
    const busy = target ? [target] : roots;
    const targetId = target?.dataset.npQueryKey;
    const message = busy[0].dataset;
    const attempt = pending = {
      href: url.href, busy, loading: setTimeout(() => announce(message.npQueryLoading), 400),
    };
    busy.forEach(root => root.setAttribute("aria-busy", "true"));
    try {
      const page = await prefetch(url);
      if (pending !== attempt) return;
      if (!page || page.regions.size !== roots.length) throw new Error("Query page changed");
      const changed = [];
      for (const root of roots) {
        const id = root.dataset.npQueryKey;
        const next = page.regions.get(id);
        if (!next) throw new Error("Query region missing");
        if (next.markup !== applied.get(id)?.markup) changed.push([root, document.importNode(next.root, true)]);
      }
      if (page.response) await resources(page.doc, page.response);
      if (pending !== attempt) return;
      const pushes = !restore && url.href !== location.href;
      if (pushes) history.replaceState(state(), "", location.href);
      for (const [root, next] of changed) root.replaceWith(next);
      applied = page.regions;
      if (pushes) history.pushState(state(), "", url.href);
      // 已登记的脚本可据此接新根，并释放已卸载的观察器与媒体监听。
      if (changed.length) {
        document.dispatchEvent(new CustomEvent("netpress:content-updated", {
          detail: { added: changed.map(([, next]) => next), removed: changed.map(([root]) => root) },
        }));
      }
      updateLinks();
      if (page.title) document.title = page.title;
      if (restore) scrollTo({ left: restore[0] || 0, top: restore[1] || 0, behavior: "instant" });
      else {
        const focused = Array.from(document.querySelectorAll(selector)).find(root => root.dataset.npQueryKey === targetId);
        if (focused) {
          focusResults(focused);
          for (const link of focused.querySelectorAll(adjacentSelector)) {
            if (link.closest(".np-query") !== focused) continue;
            const next = destination(link);
            if (next) void prefetch(next.url);
          }
        }
        history.replaceState(state(), "", url.href);
        announce(message.npQueryLoaded);
      }
    } catch {
      if (pending === attempt) {
        if (restore) location.reload();
        else location.assign(url.href);
      }
    } finally {
      if (pending === attempt) clearPending();
    }
  }
  document.addEventListener("click", event => {
    if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    const link = event.target instanceof Element ? event.target.closest(linksSelector) : null;
    const next = destination(link);
    if (!next) return;
    event.preventDefault();
    void navigate(next.url, next.root);
  });
  document.addEventListener("mouseover", event => {
    const link = event.target instanceof Element ? event.target.closest(adjacentSelector) : null;
    if (!link || event.relatedTarget instanceof Node && link.contains(event.relatedTarget)) return;
    const next = destination(link);
    if (next) {
      captureInitialPage();
      void prefetch(next.url);
    }
  });
  window.addEventListener("popstate", event => {
    if (event.state?.npQuery) void navigate(new URL(location.href), null, event.state.npQuery.scroll || [0, 0]);
  });
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", captureInitialPage, { once: true });
  else captureInitialPage();
})();
