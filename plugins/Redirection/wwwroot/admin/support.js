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
      const ipModes = { none: t("No IP logging"), full: t("Full IP logging"), anonymize: t("Anonymize IP (mask the last part)") };
      const ipDetails = result.ip ? stack(heading(t("IP address diagnostics")),
        help(t("These addresses describe this diagnostics request. The IP logging option determines whether addresses are saved with future logs.")),
        node("dl", { class: "rd-descriptions" }, [[t("IP address source"), result.ip.source], [t("IP logging"), ipModes[result.ip.logging] || t("Unknown")],
          [t("Connection IP address"), result.ip.peer], [t("Detected client IP address"), result.ip.client]].map(([label, value]) => [node("dt", {}, label), node("dd", {}, value || "—")]))) : null;
      diagnosticHost.replaceChildren(notice(result.healthy ? t("The plugin is healthy.") : t("Some checks need attention."), result.healthy ? "success" : "warning"), heading(t("Plugin status")), table,
        heading(t("Plugin information")), counts, help(t("Plugin version: {0}", result.version)), help(t("Database schema version: {0}", result.schemaVersion)), ipDetails,
        row(button(t("Refresh diagnostics"), () => void load()), button(t("Copy diagnostics"), () => void copyText(app, JSON.stringify(result, null, 2), errors))));
    } catch (error) { if (!app.disposed && current === diagnosticRevision) showError(errors, error, load); }
    finally { if (current === diagnosticRevision) diagnosticHost.removeAttribute("aria-busy"); }
  };
  diagnosticHost.append(notice(t("Loading…"))); void load();
  root.append(redirectChecker(app), heading(t("How matching works")),
    help(t("Rules are evaluated in rule order. Disabled rules and groups are skipped, and only NetPress groups run here. A matching conditional rule can send matched and unmatched requests to different targets.")),
    help(t("Use the redirect and 404 logs to inspect real traffic. The tester simulates matching as your current user and does not send an external HTTP request.")),
    heading(t("Server configuration")), help(t("Apache and Nginx groups are exported as configuration files. Download them from Export and apply them through your normal deployment process.")),
    usageHelp(app));
  return root;
}

/** 支持页和列表共用检查表单；预填参数不会自动发起检查。 */
export function redirectChecker(app, initial = {}) {
  const form = node("form", { class: "rd-stack rd-check-form" });
  const errors = statusHost();
  const resultHost = node("div", { class: "rd-stack", "aria-live": "polite" });
  const url = input("url", initial.url ?? "/", { required: true, placeholder: t("Enter a URL to test") });
  const methods = ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"];
  const method = select("method", methods.includes(initial.method) ? initial.method : "GET", methods.map((item) => [item, item]));
  const is404 = check("is404", t("Simulate a 404 response"), Boolean(initial.is404));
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
    const labels = [t("Source URL"), t("Rule ID"), t("Action"), t("Code"), t("Target URL")];
    const table = node("table", { class: "np-table rd-check-results" }, node("caption", { class: "np-sr" }, t("Redirect tester")),
      node("thead", {}, node("tr", {}, ...labels.map((label) => node("th", { scope: "col" }, label)))),
      node("tbody", {}, (result.chain || []).map((item) => node("tr", {}, ...[item.url, item.ruleId ?? "—", actionLabel(item.action), item.code, item.target || "—"].map((text, index) => node("td", { "data-np-column-label": labels[index] }, text))))));
    resultHost.replaceChildren(notice(result.matched ? t("A matching redirect was found.") : t("No redirect matched this request."), result.matched ? "success" : "info"),
      result.loop ? notice(t("A redirect loop was detected."), "warning") : node("span"),
      help(t("Result: {0}; HTTP code: {1}; target: {2}", actionLabel(result.action), result.code || "—", result.target || "—")));
    if (result.chain?.length) resultHost.append(node("div", { class: "np-table-wrap" }, table));
    const copyHost = statusHost();
    resultHost.append(copyHost, button(t("Copy test result"), () => void copyText(app, JSON.stringify(result, null, 2), copyHost)));
  });
  return form;
}
function actionLabel(action) {
  return ({ url: t("Redirect to URL"), random: t("Redirect to a random post"), pass: t("Pass-through"), error: t("Error status"), nothing: t("Do nothing (ignore)") })[action] || action || t("None");
}

function usageHelp(app) {
  const topic = (question, answer) => node("details", { class: "rd-advanced" }, node("summary", {}, question), help(answer));
  const section = node("section", { class: "rd-stack" }, heading(t("Help and frequently asked questions")),
    topic(t("How do I create and test a redirect?"), t("Open Redirects and choose Add redirect. Enter a source path such as /old-page and a target path or complete HTTP(S) URL, select a group and save. Use Check redirect to inspect the matching rule, then open the source URL to verify the actual response.")),
    topic(t("Why does a saved redirect not run?"), t("Check that the rule and its group are enabled, and that the group uses NetPress. Review the source query settings, matching condition and rule order. Apache and Nginx groups are for exported server configuration. Rules apply to public pages, not administration or API requests.")),
    topic(t("Why are logs or IP addresses missing?"), t("In Options, enable redirect or 404 logging and choose a retention period. Only new requests are recorded. IP logging is off by default; choose the appropriate IP mode and configure trusted proxies when using a forwarded address header.")),
    topic(t("How do I restore a backup with its groups?"), t("Export the needed sections as JSON. On Import, choose Use groups in file and include the Groups section to restore group assignments. Review the preview and duplicate policy before confirming. CSV and server formats include only the data they can represent.")),
    topic(t("How do I change a site relocation?"), t("Administration and sign-in keep their normal routing. Open Site and clear or replace the relocation address, then save. Clearing it restores editing of the preserved aliases, canonical settings and permalink patterns.")),
    topic(t("How do I report a problem?"), t("Copy diagnostics and the redirect test result, and describe the steps, expected behavior and actual result to your site's maintainer. Include the relevant rule settings and request method so the problem can be reproduced.")),
    heading(t("Original Redirection documentation")),
    help(t("The original documentation explains URL matching, regular expressions and common redirect behavior. WordPress-specific administration, database and server instructions differ from this NetPress plugin.")),
    node("p", {}, node("a", { href: "https://redirection.me/support/", target: "_blank", rel: "noopener noreferrer" }, t("Read the original Redirection documentation"))));
  if (app.ctx.user.capabilities.includes("site:plugins")) section.append(node("p", {}, node("a", { href: "/admin/plugins" }, t("Manage plugins"))));
  return section;
}
