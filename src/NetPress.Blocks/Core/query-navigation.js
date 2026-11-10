// 局部查询翻页沿用真实页面地址；不兼容或加载失败时由普通页面导航接管。
(() => {
  const key = Symbol.for("netpress.query-navigation");
  if (window[key]) return;
  window[key] = true;
  const selector = '[data-np-query-enhanced="true"][data-np-query-key]';
  let pending;
  let revision = 0;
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
  const candidates = (doc, id) => Array.from(doc.querySelectorAll(selector)).filter(root => root.dataset.npQueryKey === id);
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
  async function navigate(url, target, restore) {
    pending?.abort();
    const controller = pending = new AbortController();
    const attempt = ++revision;
    const roots = target ? [target] : Array.from(document.querySelectorAll(selector)).filter(root => !root.parentElement?.closest(selector));
    if (!roots.length) { location.assign(url.href); return; }
    roots.forEach(root => root.setAttribute("aria-busy", "true"));
    announce(roots[0].dataset.npQueryLoading);
    try {
      const response = await fetch(url.href, { credentials: "same-origin", headers: { Accept: "text/html" }, signal: controller.signal });
      if (!response.ok || response.redirected || !response.headers.get("Content-Type")?.includes("text/html")) throw new Error("Invalid query page");
      const html = await response.text();
      if (attempt !== revision || controller.signal.aborted) return;
      const doc = new DOMParser().parseFromString(html, "text/html");
      const replacements = roots.map(root => {
        const next = candidates(doc, root.dataset.npQueryKey);
        if (next.length !== 1) throw new Error("Query page changed");
        return document.importNode(next[0], true);
      });
      await resources(doc, response);
      if (attempt !== revision || controller.signal.aborted) return;
      if (!restore) history.replaceState(state(), "", location.href);
      roots.forEach((root, index) => root.replaceWith(replacements[index]));
      if (!restore) history.pushState(state(), "", url.href);
      // 已登记的脚本可据此接新根，并释放已卸载的观察器与媒体监听。
      document.dispatchEvent(new CustomEvent("netpress:content-updated", { detail: { added: replacements, removed: roots } }));
      for (const root of document.querySelectorAll(selector + ",[data-np-query-shared]")) {
        for (const link of root.querySelectorAll(".np-query-pagination a[href]")) {
          if (link.closest(".np-query") === root) link.href = address(root, link.href).href;
        }
      }
      if (doc.title) document.title = doc.title;
      if (restore) scrollTo({ left: restore[0] || 0, top: restore[1] || 0, behavior: "instant" });
      else {
        const focus = replacements[0].querySelector(".np-post-template") || replacements[0];
        const previous = focus.getAttribute("tabindex");
        focus.setAttribute("tabindex", "-1");
        focus.focus({ preventScroll: true });
        focus.scrollIntoView({ block: "start", behavior: "instant" });
        focus.addEventListener("blur", () => { if (previous === null) focus.removeAttribute("tabindex"); else focus.setAttribute("tabindex", previous); }, { once: true });
        history.replaceState(state(), "", url.href);
      }
      announce(replacements[0].dataset.npQueryLoaded);
    } catch (error) {
      if (attempt === revision && !controller.signal.aborted) location.assign(url.href);
    } finally {
      if (attempt === revision) {
        roots.forEach(root => root.removeAttribute("aria-busy"));
        pending = null;
      }
    }
  }
  document.addEventListener("click", event => {
    if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    const link = event.target instanceof Element ? event.target.closest(".np-query-pagination a[href]") : null;
    const root = link?.closest(".np-query");
    if (!root?.matches(selector) || link.hasAttribute("download") || (link.target && link.target !== "_self")) return;
    const shared = root.dataset.npQueryShared;
    if (shared && Array.from(document.querySelectorAll("[data-np-query-shared]"))
      .some(peer => peer !== root && peer.dataset.npQueryShared === shared)) return;
    const url = address(root, link.href);
    if (url.origin !== location.origin || !["http:", "https:"].includes(url.protocol)) return;
    event.preventDefault();
    void navigate(url, root);
  });
  window.addEventListener("popstate", event => {
    if (event.state?.npQuery) void navigate(new URL(location.href), null, event.state.npQuery.scroll || [0, 0]);
  });
})();
