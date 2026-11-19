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
  const table = node("table", { class: "np-table rd-headers" }, node("thead", {}, node("tr", {},
    ...[t("Location"), t("Header"), t("Value"), t("Actions")].map((label) => node("th", { scope: "col" }, label)))), body);
  const emptyRow = () => { if (!entries.length) body.replaceChildren(node("tr", { class: "np-table__empty" }, node("td", { colSpan: 4 }, t("No headers")))); };
  const reindex = () => entries.forEach((item, index) => { for (const key of ["location", "name", "value"]) item[key].name = `site.headers[${index}].${key}`; });
  const add = (header, focus = true) => {
    if (!entries.length) body.replaceChildren();
    const entry = {
      location: select("", header.location || "all", [["all", t("Pages and redirects")], ["site", t("Public pages")], ["redirect", t("Redirects only")]], { "aria-label": t("Header location") }),
      name: input("", header.name || "", { required: true, "aria-label": t("Header name"), pattern: "[!#$%&'*+.^_`\\|~0-9A-Za-z\\-]+" }),
      value: input("", header.value || "", { "aria-label": t("Header value") }),
    };
    const options = node("div", { class: "rd-stack rd-header-options" });
    const syncOptions = () => {
      const open = options.querySelector("details")?.open ?? false;
      options.replaceChildren(headerOptions(entry, open));
    };
    entry.name.addEventListener("input", syncOptions); entry.value.addEventListener("input", syncOptions); syncOptions();
    const tr = node("tr", {}, node("td", { "data-np-column-label": t("Location") }, entry.location), node("td", { "data-np-column-label": t("Header") }, entry.name),
      node("td", { "data-np-column-label": t("Value") }, stack(entry.value, options)), node("td", { "data-np-column-label": t("Actions") }, button(t("Remove"), () => { entries.splice(entries.indexOf(entry), 1); tr.remove(); reindex(); emptyRow(); })));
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

/** 类型选项只在用户修改时生成头值；无法识别的部分与原始编辑框始终保留。 */
function headerOptions(entry, open) {
  const name = entry.name.value.trim().toLowerCase();
  const canonical = headerPresets().find(([, , header]) => header.toLowerCase() === name)?.[2];
  if (!canonical) return null;
  const raw = entry.value.value;
  const body = stack();
  const set = (value) => { entry.value.value = value; };
  const choose = (label, values) => {
    const match = values.find(([value]) => value.toLowerCase() === raw.trim().toLowerCase());
    const control = select("", match?.[0] ?? "custom", [["custom", t("Custom value")], ...values]);
    control.addEventListener("change", () => { if (control.value !== "custom") set(control.value); });
    body.append(field(label, control));
  };
  const tokens = (separator) => raw.split(separator).map((value) => value.trim()).filter(Boolean);
  const flags = (items, separator = ", ") => {
    const initial = tokens(separator.trim());
    const known = new Set(items.map(([value]) => value.toLowerCase()));
    const extra = initial.filter((value) => !known.has(value.toLowerCase()));
    const controls = items.map(([value, label]) => ({ value, control: check("", label, initial.some((item) => item.toLowerCase() === value.toLowerCase())) }));
    controls.forEach(({ value, control }) => control.control.addEventListener("change", () => {
      if (control.control.checked && value === "*") controls.forEach((item) => { if (item.value !== "*") item.control.control.checked = false; });
      if (control.control.checked && value !== "*") controls.forEach((item) => { if (item.value === "*") item.control.control.checked = false; });
      set([...controls.filter((item) => item.control.control.checked).map((item) => item.value), ...extra].join(separator));
    }));
    body.append(stack(...controls.map((item) => item.control)));
    if (extra.length) body.append(help(t("Additional directives are preserved: {0}", extra.join(separator))));
  };
  if (name === "cache-control" || name === "strict-transport-security") {
    const hsts = name === "strict-transport-security";
    const separator = hsts ? "; " : ", ";
    const parts = tokens(hsts ? ";" : ",");
    const flagNames = hsts ? [["includeSubDomains", t("Include subdomains")], ["preload", t("Preload directive")]]
      : [["public", t("Public cache")], ["private", t("Private cache")], ["no-cache", t("Require revalidation")], ["no-store", t("Do not store")], ["must-revalidate", t("Must revalidate stale responses")], ["immutable", t("Immutable response")]];
    const ageNames = hsts ? ["max-age"] : ["max-age", "s-maxage"];
    if (raw.includes('"') || parts.some((part) => ageNames.some((age) => part.toLowerCase().startsWith(`${age}=`) && !new RegExp(`^${age}=\\d+$`, "i").test(part)))) {
      return node("details", { class: "rd-advanced", open }, node("summary", {}, t("Header options")),
        stack(help(t("This value contains custom syntax. Edit the raw value to preserve it.")),
          node("a", { href: `https://developer.mozilla.org/en-US/docs/Web/HTTP/Headers/${canonical}`, target: "_blank", rel: "noopener noreferrer" }, t("Documentation for {0}", canonical))));
    }
    const known = new Set(flagNames.map(([value]) => value.toLowerCase()));
    const extra = parts.filter((part) => !known.has(part.toLowerCase()) && !ageNames.some((age) => new RegExp(`^${age}=\\d+$`, "i").test(part)));
    const controls = flagNames.map(([value, label]) => ({ value, control: check("", label, parts.some((part) => part.toLowerCase() === value.toLowerCase())) }));
    const ages = ageNames.map((value) => ({ value, control: input("", parts.find((part) => new RegExp(`^${value}=\\d+$`, "i").test(part))?.split("=")[1] ?? "", { type: "number", min: 0, step: 1 }) }));
    const generate = () => {
      if (ages.some((item) => !item.control.checkValidity())) return;
      set([...ages.filter((item) => item.control.value !== "").map((item) => `${item.value}=${item.control.value}`), ...controls.filter((item) => item.control.control.checked).map((item) => item.value), ...extra].join(separator));
    };
    for (const item of controls) item.control.control.addEventListener("change", () => {
      if (item.control.control.checked && ["public", "private"].includes(item.value)) controls.forEach((other) => { if (["public", "private"].includes(other.value) && other !== item) other.control.control.checked = false; });
      generate();
    });
    ages.forEach((item) => item.control.addEventListener("input", generate));
    body.append(...ages.map((item) => field(item.value === "s-maxage" ? t("Shared cache duration in seconds") : t("Maximum age in seconds"), item.control)), stack(...controls.map((item) => item.control)));
    if (extra.length) body.append(help(t("Additional directives are preserved: {0}", extra.join(separator))));
  } else if (name === "x-frame-options") {
    choose(t("Allowed framing"), [["DENY", t("Deny all framing")], ["SAMEORIGIN", t("Allow frames from the same origin")]]);
  } else if (name === "referrer-policy") {
    choose(t("Referrer policy"), ["no-referrer", "no-referrer-when-downgrade", "origin", "origin-when-cross-origin", "same-origin", "strict-origin", "strict-origin-when-cross-origin", "unsafe-url"].map((value) => [value, value]));
  } else if (name === "x-content-type-options") {
    choose(t("Content sniffing"), [["nosniff", t("Prevent content sniffing")]]);
  } else if (name === "x-robots-tag") {
    choose(t("Indexing policy"), [["all", t("Allow indexing and following links")], ["noindex", t("Do not index")], ["nofollow", t("Do not follow links")], ["noindex, nofollow", t("Do not index or follow links")], ["none", t("No indexing or link following (none)")], ["noarchive", t("Do not show a cached copy")], ["nosnippet", t("Do not show a search snippet")]]);
    body.append(help(t("Use the raw value for crawler-specific rules, combined directives and snippet limits.")));
  } else if (name === "access-control-allow-origin") {
    const mode = select("", raw === "*" || raw === "null" ? raw : "origin", [["origin", t("Specific origin")], ["*", t("Any origin (*)")], ["null", t("Null origin")]]);
    const origin = input("", mode.value === "origin" ? raw : "", { placeholder: "https://example.com" });
    const sync = () => { origin.disabled = mode.value !== "origin"; if (mode.value !== "origin" || origin.value.trim()) set(mode.value === "origin" ? origin.value.trim() : mode.value); };
    mode.addEventListener("change", sync); origin.addEventListener("input", sync); origin.disabled = mode.value !== "origin";
    body.append(field(t("Allowed origin"), mode), field(t("Origin URL"), origin), help(t("A specific origin contains the scheme, host and optional port. The wildcard cannot be used with credentialed CORS responses.")));
  } else if (name === "access-control-allow-methods") {
    flags([..."GET HEAD OPTIONS POST PUT PATCH DELETE".split(" ").map((method) => [method, method]), ["*", t("Any method (*)")]]);
  } else if (name === "access-control-max-age") {
    const seconds = input("", /^\d+$/.test(raw) ? raw : "", { type: "number", min: 0, step: 1 });
    seconds.addEventListener("input", () => { if (seconds.value !== "" && seconds.checkValidity()) set(seconds.value); });
    body.append(field(t("Preflight cache duration in seconds"), seconds));
  } else if (name === "access-control-allow-headers") {
    const names = textarea("", tokens(",").join("\n"), { rows: 3 });
    names.addEventListener("input", () => set(lines(names.value).join(", ")));
    body.append(field(t("Allowed request headers"), names, t("One header name per line. The raw value remains editable.")));
  } else {
    body.append(help(t("Edit this policy in the raw value field. Policy syntax is preserved without conversion.")));
  }
  const href = name === "x-robots-tag" ? "https://developers.google.com/search/reference/robots_meta_tag#xrobotstag"
    : `https://developer.mozilla.org/en-US/docs/Web/HTTP/Headers/${canonical}`;
  body.append(node("a", { href, target: "_blank", rel: "noopener noreferrer" }, t("Documentation for {0}", canonical)));
  return node("details", { class: "rd-advanced", open }, node("summary", {}, t("Header options")), body);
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
  const ipSources = textarea("ipSources", (original.ipSources?.length ? original.ipSources : [original.ipSource || "REMOTE_ADDR"]).join("\n"), { rows: 4, required: true });
  const knownSources = select("ipSourceChoice", "X-Forwarded-For", ["REMOTE_ADDR", "X-Forwarded-For", "X-Real-IP", "CF-Connecting-IP", "Client-IP", "X-Forwarded", "X-Cluster-Client-IP", "Forwarded-For", "Forwarded", "Via"].map((source) => [source, source]), { "aria-label": t("IP source to add") });
  const sourceEditor = stack(ipSources, row(knownSources, button(t("Add IP source"), () => {
    const current = lines(ipSources.value);
    if (!current.some((source) => source.toLowerCase() === knownSources.value.toLowerCase())) ipSources.value = [...current, knownSources.value].join("\n");
    ipSources.focus();
  })));
  const externalLogs = check("logExternalRedirects", t("Log redirects created outside Redirection"), original.logExternalRedirects);
  const redirectRetention = duration("redirectLogDays", original.redirectLogDays, retentionOptions(), t("Log retention in days"));
  const externalNote = help(t("Enable redirect logging to record redirects created outside this plugin."));
  const syncLogging = () => {
    const disabled = Number(redirectRetention.querySelector('[name="redirectLogDays"]').value) === 0;
    externalLogs.control.disabled = disabled; externalNote.hidden = !disabled;
  };
  redirectRetention.addEventListener("change", syncLogging); redirectRetention.addEventListener("input", syncLogging); syncLogging();
  const logs = node("div", { class: "np-settings" },
    setting(t("Redirect logs"), redirectRetention),
    setting(t("404 logs"), duration("notFoundLogDays", original.notFoundLogDays, retentionOptions(), t("Log retention in days"))),
    setting(t("IP logging"), select("ipLogging", original.ipLogging, [["none", t("No IP logging")], ["full", t("Full IP logging")], ["anonymize", t("Anonymize IP (mask the last part)")]])),
    setting(t("IP address sources"), sourceEditor, t("One source per line, in priority order. The first available valid address is used. Add REMOTE_ADDR last to fall back to the connection address. You can enter a custom header name.")),
    setting(t("Trusted proxies"), textarea("trustedProxies", original.trustedProxies.join("\n"), { placeholder: t("One IP address or CIDR range per line") }), t("Forwarded sources are used only for requests from these trusted proxies. Every custom or forwarded header requires an explicit trusted proxy list; other peers use their connection address.")),
    setting(t("Logging"), stack(externalLogs, externalNote,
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
    setting(t("Default URL settings"), stack(check("defaultIgnoreCase", t("Case-insensitive matching"), original.defaultIgnoreCase), check("defaultIgnoreSlash", t("Ignore trailing slashes"), original.defaultIgnoreSlash), check("defaultRegex", t("Use regular expressions for new rules"), original.defaultRegex))),
    setting(t("Default query matching"), select("defaultQuery", original.defaultQuery, queryOptions()), t("Exact requires the source parameters in any order. Ignore allows extra parameters. Pass also copies parameters not already defined by the target.")),
    setting(t("Auto-generate source URL"), input("autoTarget", original.autoTarget), t("Used when a new source URL is empty. Use $dec$ or $hex$ for a unique identifier. Leave empty to disable automatic generation.")),
    setting(t("HTTP cache header"), duration("httpCacheSeconds", original.httpCacheSeconds, [[0, t("No cache header")], [-1, t("Do not cache")], [3600, t("An hour")], [86400, t("A day")], [604800, t("A week")]], t("Cache duration in seconds")), t("No cache header leaves caching to the server. Do not cache sends Cache-Control: no-store. Other values set a cache duration in seconds.")),
    setting(t("Redirect caching"), check("objectCache", t("Cache redirect lookups"), original.objectCache), t("Saving redirect or group changes invalidates cached lookups."))));
  form.append(button(t("Save options"), undefined, "primary", { type: "submit" }));
  bindForm(app, form, host, async () => {
    const payload = { ...original, version };
    for (const name of ["redirectLogDays", "notFoundLogDays", "monitorGroupId", "httpCacheSeconds"]) payload[name] = number(form, name);
    for (const name of ["ipLogging", "defaultQuery", "autoTarget", "associatedPath"]) payload[name] = value(form, name);
    for (const name of ["logExternalRedirects", "logHeaders", "trackHits", "trackLastAccess", "monitorTrash", "associatedRedirects", "defaultIgnoreCase", "defaultIgnoreSlash", "defaultRegex", "objectCache"]) payload[name] = checked(form, name);
    payload.ipSources = lines(ipSources.value);
    payload.ipSource = payload.ipSources[0] || "REMOTE_ADDR";
    if (payload.redirectLogDays === 0) payload.logExternalRedirects = false;
    payload.trustedProxies = lines(value(form, "trustedProxies"));
    payload.monitorTypes = [...form.querySelectorAll('[name="monitorTypes"]:checked')].map((control) => control.value);
    version = (await saveSettings(app, payload, host)).version;
  });
  const advancedHost = statusHost();
  const advanced = node("section", { class: "rd-stack" }, heading(t("Advanced")), advancedHost, rssSettings(app));
  const rss = row();
  if (app.can("logs")) rss.append(button(t("Redirect log RSS"), () => void rssPanel(app, "redirect", advancedHost)), button(t("404 log RSS"), () => void rssPanel(app, "404", advancedHost)));
  advanced.append(rss, heading(t("Maintenance")), help(t("Queue expired-log cleanup and content URL reconciliation using the site's task queue.")),
    button(t("Run maintenance"), () => confirm(app, t("Run maintenance"), t("Queue log cleanup and URL reconciliation now?"), async () => {
      await app.request("/maintenance", { method: "POST", body: {} });
      if (!app.disposed) advancedHost.replaceChildren(notice(t("Maintenance queued."), "success"));
    })),
    help(t("Plugin database upgrades and data removal are managed by the NetPress plugin lifecycle. Server rules can be downloaded from Export.")));
  if (app.ctx.user.capabilities.includes("site:plugins")) advanced.append(node("a", { class: "np-btn", href: "/admin/plugins" }, t("Manage plugins")));
  return stack(form, advanced);
}

/** 令牌独立保存，不进入设置 DTO；读取与两种写入共享互斥状态，防止旧读取覆盖新令牌。 */
function rssSettings(app) {
  const form = node("form", { class: "rd-stack rd-rss-settings" });
  const host = statusHost();
  const fieldset = node("fieldset", { class: "np-fieldset rd-stack" });
  const token = input("rssToken", "", { type: "password", autoComplete: "off", spellcheck: false, minLength: 16, maxLength: 64, pattern: "[A-Za-z0-9_\\-]{16,64}" });
  const reveal = check("showRssToken", t("Show token"));
  reveal.control.addEventListener("change", () => { token.type = reveal.control.checked ? "text" : "password"; });
  const link = input("rssUrl", "", { readOnly: true, "aria-label": t("Rule activity RSS URL") });
  const linkHost = stack(field(t("Rule activity RSS URL"), link), button(t("Copy feed URL"), () => void copyText(app, link.value, host)));
  linkHost.hidden = true;
  let busy = false;
  const request = async (method, body) => {
    if (busy) return;
    busy = true; fieldset.disabled = true; form.setAttribute("aria-busy", "true"); host.replaceChildren();
    try {
      const result = await app.request("/rss-link", { method, body });
      if (app.disposed || !form.isConnected) return;
      token.value = result.token; link.value = new URL(result.url, window.location.origin).href; linkHost.hidden = false;
      host.replaceChildren(notice(method === "GET" ? t("Current RSS settings loaded.") : t("RSS token saved. Existing subscriptions using another token are no longer valid."), "success"));
    } finally {
      busy = false;
      if (!app.disposed) { fieldset.disabled = false; form.removeAttribute("aria-busy"); }
    }
  };
  const controls = row(button(t("Save RSS token"), undefined, "primary", { type: "submit" }), button(t("Rotate RSS token"), () => {
    if (busy) return;
    confirm(app, t("Rotate RSS token"), t("Existing RSS subscriptions will stop working. Generate a new token?"), () => request("POST", {}));
  }));
  if (app.can("logs")) controls.append(button(t("Load current RSS settings"), async () => {
    try { await request("GET"); } catch (error) { if (!app.disposed) showError(host, error); }
  }));
  fieldset.append(field(t("RSS token"), token, t("Use 16–64 ASCII letters, digits, hyphens or underscores. Leave empty to generate a new token.")), reveal, controls, linkHost);
  form.append(heading(t("Private RSS feeds")), help(t("Feed links contain a private token. Rotating it immediately invalidates every existing feed link.")),
    help(t("The default feed lists recent rule activity. Redirect and 404 event feeds are available separately. The token is saved separately and is never included in settings backups.")), host, fieldset);
  form.addEventListener("submit", (event) => {
    event.preventDefault();
    if (busy || !form.reportValidity()) return;
    const draft = token.value;
    confirm(app, t("Save RSS token"), t("Changing the token invalidates subscriptions that use the previous token. Save this token?"), () => request("PUT", { token: draft }));
  });
  return form;
}

/** 首次设置按欢迎、基本配置、连接验证顺序推进；仅最后一步提交。 */
export function setupPage(app, completed) {
  const root = node("section", { class: "np-card rd-setup" });
  const body = node("div", { class: "np-card__body rd-stack" }); root.append(body);
  const draft = structuredClone(app.data.settings);
  if (!draft.setupComplete) {
    draft.monitorTypes = []; draft.monitorTrash = false;
    draft.redirectLogDays = 0; draft.notFoundLogDays = 0; draft.ipLogging = "none"; draft.logExternalRedirects = false;
  }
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
          const [status, ping] = await Promise.all([app.request(app.can("view") ? "/diagnostics" : "/settings"), app.can("view") ? app.request("/diagnostics/ping", { method: "POST", body: {} }) : Promise.resolve(null)]);
          if (app.disposed || !form.isConnected) return;
          if (ping && !ping.ok) throw new Error(t("The API POST connection check did not succeed."));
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
