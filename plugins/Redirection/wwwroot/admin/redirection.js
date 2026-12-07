import { t, node, notice, statusHost, showError, createApp } from "./shared.js";
import { tablePage } from "./tables.js";
import { sitePage, optionsPage, setupPage } from "./settings.js";
import { importPage, exportPage } from "./transfer.js";
import { supportPage } from "./support.js";

/** 九个模块页共用入口；宿主负责页面标题，插件只操作自己的挂载点。 */
export default function mount(el, ctx) {
  const app = createApp(el, ctx);
  el.classList.add("rd-admin");
  const basePath = "/admin/redirection";
  const pageFromPath = (pathname) => {
    const clean = (pathname || basePath).replace(/\/+$/, "");
    if (clean === basePath) return "redirect";
    return clean.startsWith(`${basePath}/`) ? clean.slice(basePath.length + 1) : "redirect";
  };
  let active = pageFromPath(new URL(ctx.page.url, window.location.origin).pathname);
  const routes = [
    ["redirect", "", t("Redirects"), "view"], ["groups", "/groups", t("Groups"), "view"], ["site", "/site", t("Site"), "settings"],
    ["log", "/log", t("Log"), "logs"], ["404s", "/404s", t("404s"), "logs"], ["import", "/import", t("Import"), "import"],
    ["export", "/export", t("Export"), "export"], ["options", "/options", t("Options"), "settings"], ["support", "/support", t("Support"), "view"],
  ];
  const visibleRoutes = routes.filter(([, , , capability]) => app.can(capability));
  if (!visibleRoutes.some(([name]) => name === active) && visibleRoutes.length > 0) {
    active = visibleRoutes[0][0];
  }

  const tabDefs = [];
  const nav = node("nav", { class: "np-tabs np-tabs--line rd-nav", role: "tablist", "aria-label": t("Redirection navigation") },
    visibleRoutes.map(([name, suffix, label]) => {
      const current = name === active;
      const tab = node("a", {
        id: `rd-tab-${name}`,
        class: `np-tabs__item${current ? " is-current" : ""}`,
        href: `${basePath}${suffix}`,
        role: "tab",
        "aria-controls": "rd-content",
        "aria-selected": current ? "true" : "false",
        tabIndex: current ? 0 : -1,
        "aria-current": current ? "page" : null,
        "data-enhance-nav": "false",
      }, label);
      tab.addEventListener("click", (event) => {
        if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        switchTab(name, { pushHistory: true });
      }, { signal: app.signal });
      tabDefs.push({ name, suffix, label, el: tab });
      return tab;
    }));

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
    switchTab(target.name, { pushHistory: true });
    target.el.focus();
  }, { signal: app.signal });

  const content = node("div", { id: "rd-content", class: "rd-content", role: "tabpanel", "aria-labelledby": `rd-tab-${active}` });
  const errors = statusHost();
  el.replaceChildren(nav, errors, content);

  let tabAbort = null;
  const syncTabs = () => {
    for (const item of tabDefs) {
      const current = item.name === active;
      item.el.classList.toggle("is-current", current);
      item.el.setAttribute("aria-selected", current ? "true" : "false");
      item.el.tabIndex = current ? 0 : -1;
      if (current) item.el.setAttribute("aria-current", "page");
      else item.el.removeAttribute("aria-current");
    }
    content.setAttribute("aria-labelledby", `rd-tab-${active}`);
    const activeDef = tabDefs.find((item) => item.name === active);
    if (activeDef) {
      const headingEl = document.querySelector(".np-page-head > .np-h1, .np-page-head h1");
      if (headingEl) headingEl.textContent = activeDef.label;
      const parts = document.title.split(" · ");
      if (parts.length > 1) document.title = `${activeDef.label} · ${parts.slice(1).join(" · ")}`;
    }
  };

  const createTabApp = () => {
    tabAbort?.abort();
    const controller = new AbortController();
    tabAbort = controller;
    const tabSignal = AbortSignal.any([app.signal, controller.signal]);
    return Object.create(app, {
      signal: { value: tabSignal },
      disposed: { get: () => app.disposed || tabSignal.aborted },
      data: { get: () => app.data, set: (v) => { app.data = v; } },
      request: {
        value: (path, opts = {}) => {
          const reqSignal = opts.signal ? AbortSignal.any([tabSignal, opts.signal]) : tabSignal;
          return app.request(path, { ...opts, signal: reqSignal });
        },
      },
    });
  };

  const render = () => {
    if (app.disposed) return;
    const tabApp = createTabApp();
    content.replaceChildren();
    if (!tabApp.data.settings.setupComplete && tabApp.can("settings") && active !== "support") {
      content.append(setupPage(tabApp, render)); return;
    }
    const capability = routes.find(([name]) => name === active)?.[3];
    if (!capability || !tabApp.can(capability)) { content.append(notice(t("You do not have permission to open this page."), "warning")); return; }
    if (["redirect", "groups", "log", "404s"].includes(active)) content.append(tablePage(tabApp, active));
    else if (active === "site") content.append(sitePage(tabApp));
    else if (active === "options") content.append(optionsPage(tabApp));
    else if (active === "import") content.append(importPage(tabApp));
    else if (active === "export") content.append(exportPage(tabApp));
    else if (active === "support") content.append(supportPage(tabApp));
  };

  const switchTab = (next, { pushHistory = true } = {}) => {
    const def = tabDefs.find((item) => item.name === next);
    if (!def) return;
    if (pushHistory) {
      const target = `${basePath}${def.suffix}`;
      if (window.location.pathname.replace(/\/+$/, "") !== target) {
        window.history.pushState({ npRedirectionTab: next }, "", target);
      }
    }
    if (next === active && content.childElementCount > 0) {
      syncTabs();
      return;
    }
    active = next;
    errors.replaceChildren();
    syncTabs();
    if (app.data) render();
  };

  window.addEventListener("np:app-popstate", (event) => {
    if (app.disposed || !el.isConnected) return;
    const normalized = window.location.pathname.replace(/\/+$/, "");
    const matched = tabDefs.find((item) => `${basePath}${item.suffix}` === normalized);
    if (!matched || matched.name === active) return;
    event.preventDefault();
    switchTab(matched.name, { pushHistory: false });
  }, { signal: app.signal });

  let bootstrapRequest;
  const bootstrap = async () => {
    bootstrapRequest?.abort(); bootstrapRequest = new AbortController();
    errors.replaceChildren(); content.replaceChildren(notice(t("Loading…")));
    try {
      const data = await app.request("/bootstrap", { signal: bootstrapRequest.signal });
      if (app.disposed) return;
      app.data = data; render();
    } catch (error) {
      if (!app.disposed) {
        content.replaceChildren(); showError(errors, error, bootstrap);
        if (active === "support") {
          app.data = { settings: { setupComplete: true }, groups: [], contentTypes: [] };
          const tabApp = createTabApp();
          content.append(notice(t("Configuration could not be loaded. Read-only diagnostics remain available."), "warning"), supportPage(tabApp));
        }
      }
    }
  };
  void bootstrap();
  return () => {
    tabAbort?.abort();
    app.dispose();
  };
}
