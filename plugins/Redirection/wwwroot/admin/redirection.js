import { t, node, notice, statusHost, showError, createApp } from "./shared.js";
import { tablePage } from "./tables.js";
import { sitePage, optionsPage, setupPage } from "./settings.js";
import { importPage, exportPage } from "./transfer.js";
import { supportPage } from "./support.js";

/** 九个模块页共用入口；宿主负责页面标题，插件只操作自己的挂载点。 */
export default function mount(el, ctx) {
  const app = createApp(el, ctx);
  el.classList.add("rd-admin");
  const page = new URL(ctx.page.url, window.location.origin).pathname.replace(/\/$/, "").split("/").pop();
  const active = page === "redirection" ? "redirect" : page;
  const routes = [
    ["redirect", "", t("Redirects"), "view"], ["groups", "/groups", t("Groups"), "view"], ["site", "/site", t("Site"), "settings"],
    ["log", "/log", t("Log"), "logs"], ["404s", "/404s", t("404s"), "logs"], ["import", "/import", t("Import"), "import"],
    ["export", "/export", t("Export"), "export"], ["options", "/options", t("Options"), "settings"], ["support", "/support", t("Support"), "view"],
  ];
  const nav = node("nav", { class: "np-tabs rd-nav", "aria-label": t("Redirection navigation") }, routes.filter(([, , , capability]) => app.can(capability)).map(([name, suffix, label]) =>
    node("a", { class: `np-tabs__item${name === active ? " is-current" : ""}`, href: `/admin/redirection${suffix}`, "aria-current": name === active ? "page" : null, "data-enhance-nav": "false" }, label)));
  const content = node("div", { class: "rd-content" });
  const errors = statusHost();
  el.replaceChildren(nav, errors, content);
  const render = () => {
    if (app.disposed) return;
    content.replaceChildren();
    if (!app.data.settings.setupComplete && app.can("settings") && active !== "support") {
      content.append(setupPage(app, render)); return;
    }
    const capability = routes.find(([name]) => name === active)?.[3];
    if (!capability || !app.can(capability)) { content.append(notice(t("You do not have permission to open this page."), "warning")); return; }
    if (["redirect", "groups", "log", "404s"].includes(active)) content.append(tablePage(app, active));
    else if (active === "site") content.append(sitePage(app));
    else if (active === "options") content.append(optionsPage(app));
    else if (active === "import") content.append(importPage(app));
    else if (active === "export") content.append(exportPage(app));
    else if (active === "support") content.append(supportPage(app));
  };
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
          content.append(notice(t("Configuration could not be loaded. Read-only diagnostics remain available."), "warning"), supportPage(app));
        }
      }
    }
  };
  void bootstrap();
  return () => app.dispose();
}
