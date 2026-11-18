import { t, node, row, stack, button, input, select, textarea, check, field, setting, heading, help, notice, statusHost, showError, bindForm, confirm, copyText, queryOptions, lines, value, number, checked } from "./shared.js";
import { rssPanel } from "./tables.js";

async function saveSettings(app, payload, host) {
  const saved = await app.request("/settings", { method: "PUT", body: payload });
  if (!app.disposed) {
    app.data.settings = saved;
    host.replaceChildren(notice(t("Settings saved."), "success"));
  }
  return saved;
}

/** 站点规则编辑使用完整设置版本，只更新 Site 分区。 */
export function sitePage(app) {
  const original = structuredClone(app.data.settings);
  let version = original.version;
  const site = original.site;
  const root = node("form", { class: "rd-stack rd-site-form" });
  const host = statusHost();
  const relocate = input("site.relocate", site.relocate, { placeholder: "https://example.com" });
  const origin = window.location.origin;
  const relocationPreview = node("p", { class: "np-help rd-site-preview", "aria-live": "polite" });
  root.append(host, notice(t("Site rules apply to public pages. Administration, sign-in, API and static resources keep their normal routing.")),
    heading(t("Relocate site")), help(t("Redirect this site's public URLs to another domain. Relocation takes precedence over aliases, canonical settings and permalink migration.")),
    setting(t("Relocate to domain"), stack(relocate, relocationPreview)));
  const alternatives = node("fieldset", { class: "np-fieldset rd-stack" });
  const aliases = editableList(app, "site.aliases", site.aliases, t("Aliased domain"), t("No aliases"), t("Add alias"), "old.example.com",
    (value) => value ? t("{0} → {1}", value, origin) : "");
  const forceHttps = check("site.forceHttps", t("Force a redirect from HTTP to HTTPS"), site.forceHttps);
  const preferredDomain = select("site.preferredDomain", site.preferredDomain, [["none", t("Do not set a preferred domain")], ["remove", t("Remove www from the domain")], ["add", t("Add www to the domain")]]);
  const canonicalPreview = node("p", { class: "np-help rd-site-preview", "aria-live": "polite" });
  const canonical = node("fieldset", { class: "np-fieldset rd-stack" },
    forceHttps, field(t("Preferred domain"), preferredDomain), canonicalPreview);
  const relocationNote = notice(t("Relocation is enabled. Existing aliases, canonical settings and permalink patterns are preserved but inactive. Clear the relocation address to edit them."));
  const syncCanonical = () => {
    const target = new URL(origin);
    if (forceHttps.control.checked) target.protocol = "https:";
    if (preferredDomain.value === "remove") target.hostname = target.hostname.replace(/^www\./i, "");
    else if (preferredDomain.value === "add" && !/^www\./i.test(target.hostname) && !/^[\d.]+$/.test(target.hostname) && !target.hostname.includes(":")) target.hostname = `www.${target.hostname}`;
    canonicalPreview.textContent = target.origin === origin ? t("The current domain is unchanged: {0}", origin) : t("{0} → {1}", origin, target.origin);
  };
  const syncRelocate = () => {
    const destination = relocate.value.trim();
    alternatives.hidden = Boolean(destination); alternatives.disabled = Boolean(destination); relocationNote.hidden = !destination;
    relocationPreview.replaceChildren();
    if (!destination) return;
    try {
      const url = new URL(destination);
      if (!["http:", "https:"].includes(url.protocol) || url.username || url.password || url.search || url.hash) throw new Error();
      relocationPreview.textContent = t("{0} → {1}", `${origin}/`, `${url.href.replace(/\/$/, "")}/`);
    } catch { relocationPreview.textContent = t("Enter a complete HTTP or HTTPS address to preview the relocation."); }
  };
  relocate.addEventListener("input", syncRelocate);
  forceHttps.control.addEventListener("change", syncCanonical); preferredDomain.addEventListener("change", syncCanonical);
  const permalinks = editableList(app, "site.oldPermalinks", site.oldPermalinks, t("Permalink structure"), t("No migrated permalinks"), t("Add permalink"), "/%year%/%monthnum%/%postname%/");
  alternatives.append(heading(t("Site aliases")), help(t("Redirect another domain to this site. Configure DNS and your server so requests for that domain reach this installation.")),
    aliases.element, heading(t("Canonical settings")), canonical, help(t("Previews use the current domain. URL paths and query parameters are preserved.")),
    heading(t("Permalink migration")), help(t("Add previous permalink structures to redirect published content to its current URL.")), permalinks.element);
  root.append(relocationNote, alternatives, heading(t("HTTP headers")), help(t("Choose whether a response header is added to public pages, redirects, or both. Some headers are controlled by the host server.")));
  syncCanonical(); syncRelocate();
  const headers = headersEditor(app, site.headers);
  root.append(headers.element, button(t("Save site settings"), undefined, "primary", { type: "submit" }));
  bindForm(app, root, host, async () => {
    const saved = await saveSettings(app, { ...original, version, site: {
      relocate: relocate.value.trim(), aliases: aliases.values(), forceHttps: checked(root, "site.forceHttps"), preferredDomain: value(root, "site.preferredDomain"),
      oldPermalinks: permalinks.values(), headers: headers.values(),
    } }, host);
    version = saved.version;
  });
  return root;
}

function editableList(app, name, initial, label, empty, addLabel, placeholder, preview) {
  const entries = [];
  const body = node("tbody");
  const table = node("table", { class: "np-table np-table--middle" }, node("thead", {}, node("tr", {}, node("th", { scope: "col" }, label), node("th", { scope: "col" }, t("Actions")))), body);
  const emptyRow = () => { if (!entries.length) body.replaceChildren(node("tr", { class: "np-table__empty" }, node("td", { colSpan: 2 }, empty))); };
  const add = (text = "", focus = true) => {
    if (!entries.length) body.replaceChildren();
    const entry = { control: input(`${name}[${entries.length}]`, text, { placeholder, "aria-label": label, required: true }) };
    const previewHost = preview ? node("p", { class: "np-help rd-site-preview", "aria-live": "polite" }) : null;
    if (previewHost) {
      const update = () => { previewHost.textContent = preview(entry.control.value.trim()); previewHost.hidden = !previewHost.textContent; };
      entry.control.addEventListener("input", update); update();
    }
    entry.row = node("tr", {}, node("td", {}, entry.control, previewHost), node("td", { class: "np-col-actions" }, button(t("Remove"), () => {
      entries.splice(entries.indexOf(entry), 1); entry.row.remove(); entries.forEach((item, index) => { item.control.name = `${name}[${index}]`; }); emptyRow();
    })));
    entries.push(entry); body.append(entry.row); if (focus) entry.control.focus();
  };
  initial.forEach((text) => add(text, false)); emptyRow();
  return { element: stack(node("div", { class: "np-table-wrap" }, table), button(addLabel, () => add())), values: () => entries.map((item) => item.control.value.trim()).filter(Boolean) };
}

const headerPresets = () => [
  ["custom", t("Custom header"), "", ""],
  ["robots", t("Robots: noindex, nofollow"), "X-Robots-Tag", "noindex, nofollow"],
  ["frame", t("Security: same-origin frames"), "X-Frame-Options", "SAMEORIGIN"],
  ["nosniff", t("Security: prevent content sniffing"), "X-Content-Type-Options", "nosniff"],
  ["referrer", t("Security: strict referrer policy"), "Referrer-Policy", "strict-origin-when-cross-origin"],
  ["hsts", t("Security: HTTP Strict Transport Security"), "Strict-Transport-Security", "max-age=31536000; includeSubDomains"],
  ["csp", t("Security: Content Security Policy"), "Content-Security-Policy", "default-src 'self'"],
  ["permissions", t("Security: disable camera, microphone and location"), "Permissions-Policy", "camera=(), microphone=(), geolocation=()"],
  ["cors-origin", t("CORS: allowed origin"), "Access-Control-Allow-Origin", "*"],
  ["cors-methods", t("CORS: allowed methods"), "Access-Control-Allow-Methods", "GET, HEAD, OPTIONS"],
  ["cors-headers", t("CORS: allowed request headers"), "Access-Control-Allow-Headers", "Content-Type, Authorization"],
  ["cors-age", t("CORS: preflight cache duration"), "Access-Control-Max-Age", "86400"],
  ["cache", t("Cache: no-store"), "Cache-Control", "no-store"],
];

function headersEditor(app, initial) {
  const entries = [];
  const body = node("tbody");
  const table = node("table", { class: "np-table np-table--middle rd-headers" }, node("thead", {}, node("tr", {},
    ...[t("Location"), t("Header"), t("Value"), t("Actions")].map((label) => node("th", { scope: "col" }, label)))), body);
  const emptyRow = () => { if (!entries.length) body.replaceChildren(node("tr", { class: "np-table__empty" }, node("td", { colSpan: 4 }, t("No headers")))); };
  const reindex = () => entries.forEach((item, index) => { for (const key of ["location", "name", "value"]) item[key].name = `site.headers[${index}].${key}`; });
  const add = (header, focus = true) => {
    if (!entries.length) body.replaceChildren();
    const entry = {
      location: select("", header.location || "all", [["all", t("Pages and redirects")], ["site", t("Public pages")], ["redirect", t("Redirects only")]], { "aria-label": t("Header location") }),
      name: input("", header.name || "", { required: true, "aria-label": t("Header name"), pattern: "[!#$%&'*+.^_`|~0-9A-Za-z-]+" }),
      value: input("", header.value || "", { "aria-label": t("Header value") }),
    };
    const tr = node("tr", {}, node("td", { "data-np-column-label": t("Location") }, entry.location), node("td", { "data-np-column-label": t("Header") }, entry.name),
      node("td", { "data-np-column-label": t("Value") }, entry.value), node("td", { "data-np-column-label": t("Actions") }, button(t("Remove"), () => { entries.splice(entries.indexOf(entry), 1); tr.remove(); reindex(); emptyRow(); })));
    entries.push(entry); reindex(); body.append(tr); if (focus) entry.name.focus();
  };
  initial.forEach((header) => add(header, false)); emptyRow();
  const preset = select("headerPreset", "custom", headerPresets().map(([id, label]) => [id, label]), { "aria-label": t("Header preset") });
  return {
    element: stack(node("div", { class: "np-table-wrap" }, table), row(preset, button(t("Add header"), () => {
      const item = headerPresets().find(([id]) => id === preset.value); add({ name: item[2], value: item[3], location: "all" });
    })), help(t("Review preset values for your site before saving. A content security policy can restrict scripts and other resources; CORS controls which origins can read responses."))),
    values: () => entries.map((item) => ({ name: item.name.value.trim(), value: item.value.value, location: item.location.value })),
  };
}

/** 常用期限与自定义整数共用真实数值；-1 在日志字段表示永久，在 HTTP 缓存字段表示禁止存储。 */
function duration(name, current, choices, unit) {
  const numeric = input(name, current, { type: "number", step: 1, min: -1, "aria-label": unit });
  const presets = select(`${name}Preset`, choices.some(([id]) => Number(id) === current) ? current : "custom", [...choices, ["custom", t("Custom")]], { "aria-label": unit });
  const sync = () => { numeric.hidden = presets.value !== "custom"; if (!numeric.hidden) return; numeric.value = presets.value; };
  presets.addEventListener("change", sync); sync();
  return row(presets, numeric);
}
const retentionOptions = () => [[0, t("No logs")], [1, t("A day")], [7, t("A week")], [30, t("A month")], [60, t("Two months")], [-1, t("Forever")]];

export function optionsPage(app) {
  const original = structuredClone(app.data.settings);
  let version = original.version;
  const form = node("form", { class: "rd-stack rd-options-form" });
  const host = statusHost();
  form.append(host, heading(t("Logs")));
  const ipSource = input("ipSource", original.ipSource, { list: "rd-ip-sources" });
  const ips = node("datalist", { id: "rd-ip-sources" }, ["REMOTE_ADDR", "X-Forwarded-For", "X-Real-IP", "CF-Connecting-IP"].map((source) => node("option", { value: source })));
  const logs = node("div", { class: "np-settings" },
    setting(t("Redirect logs"), duration("redirectLogDays", original.redirectLogDays, retentionOptions(), t("Log retention in days"))),
    setting(t("404 logs"), duration("notFoundLogDays", original.notFoundLogDays, retentionOptions(), t("Log retention in days"))),
    setting(t("IP logging"), select("ipLogging", original.ipLogging, [["none", t("No IP logging")], ["full", t("Full IP logging")], ["anonymize", t("Anonymize IP (mask the last part)")]])),
    setting(t("IP address source"), stack(ipSource, ips), t("Use a forwarded IP header only when your trusted proxy supplies it.")),
    setting(t("Trusted proxies"), textarea("trustedProxies", original.trustedProxies.join("\n"), { placeholder: t("One IP address or CIDR range per line") }), t("Requests from other peers do not trust the configured forwarded IP header.")),
    setting(t("Logging"), stack(check("logExternalRedirects", t("Log redirects created outside Redirection"), original.logExternalRedirects),
      check("trackHits", t("Track redirect hits"), original.trackHits), check("trackLastAccess", t("Track the date of last access"), original.trackLastAccess),
      check("logHeaders", t("Capture HTTP headers with logs"), original.logHeaders)), t("IP addresses and request headers may contain personal information. Choose the amount and retention you need.")));
  form.append(logs, heading(t("URL")));
  const associated = check("associatedRedirects", t("Redirect associated paths when a content URL changes"), original.associatedRedirects);
  const associatedPath = input("associatedPath", original.associatedPath || "", { placeholder: "feed", disabled: !original.associatedRedirects });
  associated.control.addEventListener("change", () => { associatedPath.disabled = !associated.control.checked; });
  const monitors = stack(...app.data.contentTypes.map((type) => check("monitorTypes", type.label || type.name, original.monitorTypes.includes(type.name), { value: type.name })),
    check("monitorTrash", t("Monitor changes to trash"), original.monitorTrash), associated,
    field(t("Associated path"), associatedPath, t("Leave empty to monitor all descendant paths. Enter a relative suffix such as feed or amp to monitor only that path.")));
  const nativeGroups = app.data.groups.filter((group) => group.module === 1);
  const invalidMonitor = original.monitorGroupId !== 0 && !nativeGroups.some((group) => group.id === original.monitorGroupId);
  const monitorGroup = select("monitorGroupId", invalidMonitor ? "" : original.monitorGroupId,
    [...(invalidMonitor ? [["", t("Choose a native group")]] : []), [0, t("Automatic")], ...nativeGroups.map((group) => [group.id, group.name])], { required: true });
  const monitorWarning = notice(t("The saved monitoring group is unavailable or is not a native group. Choose an available native group or Automatic before saving."), "warning");
  monitorWarning.hidden = !invalidMonitor;
  if (invalidMonitor) monitorGroup.options[0].disabled = true;
  monitorGroup.addEventListener("change", () => { monitorWarning.hidden = monitorGroup.value !== ""; });
  form.append(node("div", { class: "np-settings" },
    setting(t("URL monitor"), monitors, t("Automatically create a redirect when a monitored published item's URL changes.")),
    setting(t("Monitor group"), stack(monitorGroup, monitorWarning)),
    setting(t("Default URL settings"), stack(check("defaultIgnoreCase", t("Case-insensitive matching"), original.defaultIgnoreCase), check("defaultIgnoreSlash", t("Ignore trailing slashes"), original.defaultIgnoreSlash))),
    setting(t("Default query matching"), select("defaultQuery", original.defaultQuery, queryOptions()), t("Exact requires the source parameters in any order. Ignore allows extra parameters. Pass also copies parameters not already defined by the target.")),
    setting(t("Auto-generate source URL"), input("autoTarget", original.autoTarget), t("Used when a new source URL is empty. Use $dec$ or $hex$ for a unique identifier. Leave empty to disable automatic generation.")),
    setting(t("HTTP cache header"), duration("httpCacheSeconds", original.httpCacheSeconds, [[0, t("No cache header")], [-1, t("Do not cache")], [3600, t("An hour")], [86400, t("A day")], [604800, t("A week")]], t("Cache duration in seconds")), t("No cache header leaves caching to the server. Do not cache sends Cache-Control: no-store. Other values set a cache duration in seconds.")),
    setting(t("Redirect caching"), check("objectCache", t("Cache redirect lookups"), original.objectCache), t("Saving redirect or group changes invalidates cached lookups."))));
  form.append(button(t("Save options"), undefined, "primary", { type: "submit" }));
  bindForm(app, form, host, async () => {
    const payload = { ...original, version };
    for (const name of ["redirectLogDays", "notFoundLogDays", "monitorGroupId", "httpCacheSeconds"]) payload[name] = number(form, name);
    for (const name of ["ipLogging", "ipSource", "defaultQuery", "autoTarget", "associatedPath"]) payload[name] = value(form, name);
    for (const name of ["logExternalRedirects", "logHeaders", "trackHits", "trackLastAccess", "monitorTrash", "associatedRedirects", "defaultIgnoreCase", "defaultIgnoreSlash", "objectCache"]) payload[name] = checked(form, name);
    payload.trustedProxies = lines(value(form, "trustedProxies"));
    payload.monitorTypes = [...form.querySelectorAll('[name="monitorTypes"]:checked')].map((control) => control.value);
    version = (await saveSettings(app, payload, host)).version;
  });
  const advancedHost = statusHost();
  const advanced = node("section", { class: "rd-stack" }, heading(t("Advanced")), advancedHost, heading(t("Private RSS feeds")),
    help(t("Feed links contain a private token. Rotating it immediately invalidates every existing feed link.")));
  const rss = row();
  if (app.can("logs")) rss.append(button(t("Redirect log RSS"), () => void rssPanel(app, "redirect", advancedHost)), button(t("404 log RSS"), () => void rssPanel(app, "404", advancedHost)));
  rss.append(button(t("Rotate RSS token"), () => confirm(app, t("Rotate RSS token"), t("Existing RSS subscriptions will stop working. Generate a new token?"), async () => {
    const result = await app.request("/rss-link", { method: "POST", body: {} });
    if (app.disposed) return;
    const link = new URL(result.url, window.location.origin).href;
    const copyHost = statusHost();
    advancedHost.replaceChildren(notice(t("RSS token rotated."), "success"), input("newRssUrl", link, { readOnly: true, "aria-label": t("RSS feed URL") }), copyHost, button(t("Copy feed URL"), () => void copyText(app, link, copyHost)));
  })));
  advanced.append(rss, heading(t("Maintenance")), help(t("Queue expired-log cleanup and content URL reconciliation using the site's task queue.")),
    button(t("Run maintenance"), () => confirm(app, t("Run maintenance"), t("Queue log cleanup and URL reconciliation now?"), async () => {
      await app.request("/maintenance", { method: "POST", body: {} });
      if (!app.disposed) advancedHost.replaceChildren(notice(t("Maintenance queued."), "success"));
    })),
    help(t("Plugin database upgrades and data removal are managed by the NetPress plugin lifecycle. Server rules can be downloaded from Export.")));
  if (app.ctx.user.capabilities.includes("site:plugins")) advanced.append(node("a", { class: "np-btn", href: "/admin/plugins" }, t("Manage plugins")));
  return stack(form, advanced);
}

/** 首次设置按欢迎、基本配置、连接验证顺序推进；仅最后一步提交。 */
export function setupPage(app, completed) {
  const root = node("section", { class: "np-card rd-setup" });
  const body = node("div", { class: "np-card__body rd-stack" }); root.append(body);
  const draft = structuredClone(app.data.settings);
  let step = 0;
  function render() {
    body.replaceChildren();
    body.append(node("ol", { class: "np-steps", "aria-label": t("Setup progress") }, [t("Welcome"), t("Basic setup"), t("Check connection")].map((label, index) => node("li", { class: `np-step${index === step ? " is-current" : index < step ? " is-done" : ""}`, "aria-current": index === step ? "step" : null }, node("span", { class: "np-step__num" }, index + 1), label))));
    if (step === 0) {
      body.append(heading(t("Welcome to Redirection")), node("p", {}, t("Manage redirects, monitor broken URLs and move content without losing visitors.")),
        help(t("Choose logging and URL monitoring settings first. You can change them later in Options.")), button(t("Start setup"), () => { step = 1; render(); }, "primary"));
    } else if (step === 1) {
      const monitor = check("monitor", t("Monitor permalink changes in posts and pages"), draft.monitorTypes.length > 0);
      const logs = check("logs", t("Keep a log of redirects and 404 errors"), draft.redirectLogDays !== 0 || draft.notFoundLogDays !== 0);
      const ip = select("ipLogging", draft.ipLogging, [["none", t("No IP logging")], ["anonymize", t("Anonymize IP (mask the last part)")], ["full", t("Full IP logging")]]);
      const sync = () => { ip.disabled = !logs.control.checked; }; logs.control.addEventListener("change", sync); sync();
      body.append(heading(t("Basic setup")), monitor, help(t("When a published URL changes, a redirect can be created automatically.")), logs,
        help(t("Logs are kept for seven days by default. You can change their retention later.")), field(t("IP logging"), ip),
        row(button(t("Continue"), () => {
          draft.monitorTypes = monitor.control.checked ? app.data.contentTypes.filter((type) => ["post", "page"].includes(type.name)).map((type) => type.name) : [];
          draft.redirectLogDays = logs.control.checked ? 7 : 0; draft.notFoundLogDays = logs.control.checked ? 7 : 0; draft.ipLogging = logs.control.checked ? ip.value : "none";
          step = 2; render();
        }, "primary"), button(t("Go back"), () => { step = 0; render(); })));
    } else {
      const host = statusHost();
      const result = statusHost();
      const finish = button(t("Finish setup"), undefined, "primary", { type: "submit", disabled: true });
      const form = node("form", { class: "rd-stack" }, heading(t("Check connection")), help(t("Checking the NetPress API and plugin data before saving your choices.")), result, host,
        row(finish, button(t("Go back"), () => { step = 1; render(); })));
      body.append(form);
      const verify = async () => {
        result.replaceChildren(notice(t("Checking…"))); finish.disabled = true;
        try {
          const status = await app.request(app.can("view") ? "/diagnostics" : "/settings");
          if (app.disposed || !form.isConnected) return;
          if (status.healthy === false) { result.replaceChildren(notice(t("Some plugin checks need attention. Open Support for details."), "warning")); return; }
          result.replaceChildren(notice(t("The API and plugin data are ready."), "success")); finish.disabled = false;
        } catch (error) { if (!app.disposed && form.isConnected) showError(result, error, verify); }
      };
      bindForm(app, form, host, async () => { await saveSettings(app, { ...draft, setupComplete: true }, host); if (!app.disposed) completed(); });
      void verify();
    }
  }
  render();
  return root;
}
