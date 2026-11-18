import { action, base, createApp, link, node, notice, showError, statusHost, t } from "./shared.js";
import { overviewPage, setupPage } from "./overview.js";
import { settingsPage } from "./settings.js";
import { toolsPage, transferPage, robotsPage } from "./tools.js";
import { bulkPage } from "./bulk.js";

export default function mount(el, ctx) {
  const host = node("div", { class: "seo-admin" });
  const app = createApp(host, ctx);
  const active = app.url.pathname.replace(/\/$/, "").slice(base.length);
  const routes = [
    ["", t("Overview"), "manage", () => overviewPage(app, "")],
    ["/tasks", t("Tasks"), "manage", () => overviewPage(app, "/tasks")],
    ["/alerts", t("Alerts"), "manage", () => overviewPage(app, "/alerts")],
    ["/setup", t("First-time setup"), "manage", () => setupPage(app)],
    ["/settings", t("Settings"), "manage", () => settingsPage(app)],
    ["/tools", t("Tools"), "manage", () => toolsPage(app)],
    ["/bulk", t("Bulk editor"), "bulk", () => bulkPage(app)],
    ["/transfer", t("Import and export"), "manage", () => transferPage(app)],
    ["/robots", t("robots.txt editor"), "manage", () => robotsPage(app)],
  ];
  const route = routes.find(([suffix]) => suffix === active);
  const toolPage = ["/bulk", "/transfer", "/robots"].includes(active);
  const manage = app.can("manage");
  const entries = routes.filter(([suffix, , cap]) => app.can(cap)
    && (manage ? !["/bulk", "/transfer", "/robots"].includes(suffix) : true));
  const nav = node("nav", { class: "np-tabs seo-tabs", "aria-label": t("Site SEO navigation") },
    entries.map(([suffix, name]) => {
      const current = active === suffix || (suffix === "/tools" && toolPage);
      return link(name, base + suffix, { class: `np-tabs__item${current ? " is-current" : ""}`, "aria-current": current ? "page" : null });
    }));
  const toolbar = toolPage && manage ? node("div", { class: "seo-back" }, action(t("All tools"), `${base}/tools`)) : null;
  const status = statusHost();
  const content = node("div", { class: "seo-content" });
  host.append(nav, toolbar ?? "", status, content);
  el.append(host);

  async function load() {
    status.replaceChildren(notice(t("Loading…")));
    try {
      app.data = await app.request("/bootstrap");
      if (app.disposed) return;
      status.replaceChildren();
      content.replaceChildren(await route[3]());
    } catch (error) {
      if (!app.disposed) showError(status, error, load);
    }
  }

  if (route && app.can(route[2])) void load();
  else status.replaceChildren(notice(t("You do not have permission to open this page."), "warning"));
  return () => app.dispose();
}
