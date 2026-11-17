import { t, serverMessage, node, row, stack, button, input, select, textarea, check, field, heading, help, notice, statusHost, showError, bindForm, copyText } from "./shared.js";

export function supportPage(app) {
  const root = node("div", { class: "rd-stack" });
  const diagnosticHost = node("section", { class: "rd-stack" });
  const errors = statusHost();
  root.append(heading(t("NetPress REST API")), help(t("Redirection uses the NetPress REST API to manage rules and logs. These checks read the local plugin state.")), errors, diagnosticHost);
  let diagnosticRequest; let diagnosticRevision = 0;
  const load = async () => {
    const current = ++diagnosticRevision; diagnosticRequest?.abort(); diagnosticRequest = new AbortController();
    diagnosticHost.setAttribute("aria-busy", "true");
    try {
      const result = await app.request("/diagnostics", { signal: diagnosticRequest.signal });
      if (app.disposed || current !== diagnosticRevision) return;
      errors.replaceChildren();
      const body = node("tbody");
      const labels = { api: t("API connection"), database: t("Database"), groups: t("Groups"), monitor: t("URL monitor") };
      for (const entry of result.checks) body.append(node("tr", {}, node("th", { scope: "row" }, labels[entry.name] || serverMessage(entry.name)),
        node("td", {}, node("span", { class: `np-badge np-badge--${entry.ok ? "success" : "warning"}` }, entry.ok ? t("Good") : t("Needs attention"))), node("td", {}, serverMessage(entry.detail))));
      const table = node("div", { class: "np-table-wrap" }, node("table", { class: "np-table" }, node("caption", { class: "np-sr" }, t("Plugin status")),
        node("thead", {}, node("tr", {}, ...[t("Check"), t("Status"), t("Details")].map((label) => node("th", { scope: "col" }, label)))), body));
      const counts = node("dl", { class: "rd-import-report" }, [[t("Redirects"), result.counts.rules], [t("Groups"), result.counts.groups], [t("Redirect logs"), result.counts.redirectLogs], [t("404 logs"), result.counts.notFoundLogs]].map(([label, count]) => node("div", {}, node("dt", {}, label), node("dd", {}, count))));
      diagnosticHost.replaceChildren(notice(result.healthy ? t("The plugin is healthy.") : t("Some checks need attention."), result.healthy ? "success" : "warning"), heading(t("Plugin status")), table,
        heading(t("Plugin information")), counts, help(t("Plugin version: {0}", result.version)), help(t("Database schema version: {0}", result.schemaVersion)),
        row(button(t("Refresh diagnostics"), () => void load()), button(t("Copy diagnostics"), () => void copyText(app, JSON.stringify(result, null, 2), errors))));
    } catch (error) { if (!app.disposed && current === diagnosticRevision) showError(errors, error, load); }
    finally { if (current === diagnosticRevision) diagnosticHost.removeAttribute("aria-busy"); }
  };
  diagnosticHost.append(notice(t("Loading…"))); void load();
  root.append(checker(app), heading(t("How matching works")),
    help(t("Rules are evaluated in group and rule order. Disabled groups and rules are skipped. A matching conditional rule can send matched and unmatched requests to different targets.")),
    help(t("Use the redirect and 404 logs to inspect real traffic. The tester below simulates matching as your current user and does not send an external HTTP request.")),
    heading(t("Server configuration")), help(t("Apache and Nginx groups are exported as configuration files. Download them from Export and apply them through your normal deployment process.")));
  return root;
}

function checker(app) {
  const form = node("form", { class: "rd-stack" });
  const errors = statusHost();
  const resultHost = node("div", { class: "rd-stack", "aria-live": "polite" });
  const url = input("url", "/", { required: true, placeholder: t("Enter a URL to test") });
  const method = select("method", "GET", ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"].map((item) => [item, item]));
  const is404 = check("is404", t("Simulate a 404 response"), false);
  const headers = textarea("headers", "", { rows: 4, class: "np-textarea rd-code", placeholder: "User-Agent: Example\nAccept-Language: en" });
  form.append(heading(t("Redirect tester")), help(t("Simulate this URL with the current user's identity. No external request is sent.")),
    field(t("URL"), url), field(t("Method"), method), is404,
    node("details", { class: "rd-advanced" }, node("summary", {}, t("Request headers")), field(t("HTTP headers"), headers, t("One header per line, in Name: value format."))),
    errors, button(t("Check redirect"), undefined, "primary", { type: "submit" }), resultHost);
  bindForm(app, form, errors, async () => {
    const parsed = {};
    for (const line of headers.value.split(/\r?\n/).filter((line) => line.trim())) {
      const colon = line.indexOf(":");
      if (colon <= 0) throw new Error(t("Each header must use Name: value format."));
      parsed[line.slice(0, colon).trim()] = line.slice(colon + 1).trim();
    }
    const result = await app.request("/check", { method: "POST", body: { url: url.value, method: method.value, is404: is404.control.checked, headers: parsed } });
    if (app.disposed) return;
    const table = node("table", { class: "np-table" }, node("thead", {}, node("tr", {}, ...[t("Source URL"), t("Rule ID"), t("Action"), t("Code"), t("Target URL")].map((label) => node("th", { scope: "col" }, label)))),
      node("tbody", {}, (result.chain || []).map((item) => node("tr", {}, ...[item.url, item.ruleId ?? "—", actionLabel(item.action), item.code, item.target || "—"].map((text) => node("td", {}, text))))));
    resultHost.replaceChildren(notice(result.matched ? t("A matching redirect was found.") : t("No redirect matched this request."), result.matched ? "success" : "info"),
      result.loop ? notice(t("A redirect loop was detected."), "warning") : node("span"),
      help(t("Result: {0}; HTTP code: {1}; target: {2}", actionLabel(result.action), result.code || "—", result.target || "—")));
    if (result.chain?.length) resultHost.append(node("div", { class: "np-table-wrap" }, table));
  });
  return form;
}
function actionLabel(action) {
  return ({ url: t("Redirect to URL"), random: t("Redirect to a random post"), pass: t("Pass-through"), error: t("Error status"), nothing: t("Do nothing (ignore)") })[action] || action || t("None");
}
