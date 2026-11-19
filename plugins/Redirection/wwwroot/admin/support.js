import { t, serverMessage, node, row, stack, button, input, select, textarea, check, field, heading, help, notice, statusHost, showError, bindForm, copyText } from "./shared.js";

export function supportPage(app) {
  const root = node("div", { class: "rd-stack" });
  const diagnosticHost = node("section", { class: "rd-stack" });
  const errors = statusHost();
  root.append(heading(t("NetPress REST API")), help(t("Redirection uses the NetPress REST API to manage rules and logs. Diagnostics check local plugin data and test GET and POST connectivity without changing settings.")), errors, diagnosticHost);
  let diagnosticRequest; let diagnosticRevision = 0;
  const load = async () => {
    const current = ++diagnosticRevision; diagnosticRequest?.abort(); diagnosticRequest = new AbortController();
    diagnosticHost.setAttribute("aria-busy", "true");
    try {
      const responses = await Promise.allSettled([
        app.request("/diagnostics", { signal: diagnosticRequest.signal }),
        app.request("/diagnostics/ping", { method: "POST", body: {}, signal: diagnosticRequest.signal }),
      ]);
      if (app.disposed || current !== diagnosticRevision) return;
      errors.replaceChildren();
      const [get, post] = responses;
      const getOk = get.status === "fulfilled";
      const postOk = post.status === "fulfilled" && post.value?.ok === true;
      const connectionRows = [[t("GET connection"), getOk ? t("Good") : t("Needs attention"), getOk ? t("Plugin diagnostics were received.") : t("Plugin diagnostics could not be read.")],
        [t("POST connection"), postOk ? t("Good") : t("Needs attention"), postOk ? t("The authenticated POST request succeeded.") : t("The authenticated POST request did not succeed.")]];
      const connection = resultTable(t("API connectivity"), [t("Check"), t("Status"), t("Details")], connectionRows);
      if (!getOk) {
        showError(errors, get.reason, load);
        diagnosticHost.replaceChildren(connection, databaseRecovery(app), button(t("Refresh diagnostics"), () => void load()));
        return;
      }
      const result = get.value;
      const labels = { api: t("API connection"), database: t("Database"), groups: t("Groups"), monitor: t("URL monitor") };
      const table = resultTable(t("Plugin status"), [t("Check"), t("Status"), t("Details")], result.checks.map((entry) => [labels[entry.name] || serverMessage(entry.name),
        node("span", { class: `np-badge np-badge--${entry.ok ? "success" : "warning"}` }, entry.ok ? t("Good") : t("Needs attention")), serverMessage(entry.detail)]));
      const counts = node("dl", { class: "rd-import-report" }, [[t("Redirects"), result.counts?.rules], [t("Groups"), result.counts?.groups], [t("Redirect logs"), result.counts?.redirectLogs], [t("404 logs"), result.counts?.notFoundLogs]].map(([label, count]) => node("div", {}, node("dt", {}, label), node("dd", {}, count ?? t("Unknown")))));
      const ipModes = { none: t("No IP logging"), full: t("Full IP logging"), anonymize: t("Anonymize IP (mask the last part)") };
      const ipDetails = result.ip ? stack(heading(t("IP address diagnostics")),
        help(t("These addresses describe this diagnostics request. The IP logging option determines whether addresses are saved with future logs.")),
        node("dl", { class: "rd-descriptions" }, [[t("IP address source"), result.ip.source], [t("IP logging"), ipModes[result.ip.logging] || t("Unknown")],
          [t("Connection IP address"), result.ip.peer], [t("Detected client IP address"), result.ip.client]].map(([label, value]) => [node("dt", {}, label), node("dd", {}, value || "—")])),
        heading(t("Candidate IP headers")), help(t("These are the controlled IP source headers seen on this request. Their presence does not make them trusted.")),
        node("dl", { class: "rd-descriptions" }, Object.entries(result.ip.candidates || {}).map(([name, value]) => [node("dt", {}, name), node("dd", {}, value || t("Not present"))]))) : null;
      const database = result.database;
      const migrations = database?.unavailable ? stack(heading(t("Database diagnostics")),
        notice(t("Database information is unavailable. Rule counts and migration status could not be checked."), "warning"), databaseRecovery(app)) : database ? stack(heading(t("Database diagnostics")),
        node("dl", { class: "rd-descriptions" }, [[t("Rules without a group"), database.orphanedRules], [t("Regular expression rules"), database.regexRules]].map(([label, value]) => [node("dt", {}, label), node("dd", {}, value)])),
        field(t("Applied migrations"), node("pre", { class: "rd-code" }, database.appliedMigrations?.join("\n") || t("None"))),
        field(t("Pending migrations"), node("pre", { class: "rd-code" }, database.pendingMigrations?.join("\n") || t("None"))),
        databaseRecovery(app)) : null;
      const copy = { ...result, connectivity: { get: getOk, post: postOk } };
      diagnosticHost.replaceChildren(notice(result.healthy && postOk ? t("The plugin is healthy.") : t("Some checks need attention."), result.healthy && postOk ? "success" : "warning"),
        heading(t("API connectivity")), connection, heading(t("Plugin status")), table,
        heading(t("Plugin information")), counts, help(t("Plugin version: {0}", result.version || t("Unknown"))), help(t("Database schema version: {0}", database?.unavailable ? t("Unknown") : result.schemaVersion ?? t("Unknown"))), migrations, ipDetails,
        row(button(t("Refresh diagnostics"), () => void load()), button(t("Copy diagnostics"), () => void copyText(app, JSON.stringify(copy, null, 2), errors))));
      if (!postOk) {
        if (post.status === "rejected") showError(errors, post.reason, load);
        else errors.replaceChildren(notice(t("The API POST connection check did not succeed."), "warning"));
      }
    } catch (error) { if (!app.disposed && current === diagnosticRevision) showError(errors, error, load); }
    finally { if (current === diagnosticRevision) diagnosticHost.removeAttribute("aria-busy"); }
  };
  diagnosticHost.append(notice(t("Loading…"))); void load();
  root.append(redirectChecker(app), heading(t("How matching works")),
    help(t("Rules are evaluated in rule order. Disabled rules and groups are skipped, and only NetPress groups run here. A matching conditional rule can send matched and unmatched requests to different targets.")),
    help(t("Use the redirect and 404 logs to inspect real traffic. Rule simulation uses your current user without making a request. Real HTTP checks make anonymous requests and can record visits in logs and statistics.")),
    heading(t("Server configuration")), help(t("Apache and Nginx groups are exported as configuration files. Download them from Export and apply them through your normal deployment process.")),
    usageHelp(app));
  return root;
}

function resultTable(caption, labels, rows) {
  return node("div", { class: "np-table-wrap" }, node("table", { class: "np-table rd-check-results" }, node("caption", { class: "np-sr" }, caption),
    node("thead", {}, node("tr", {}, ...labels.map((label) => node("th", { scope: "col" }, label)))),
    node("tbody", {}, rows.map((values) => node("tr", {}, values.map((value, index) => node("td", { "data-np-column-label": labels[index] }, value)))))));
}

function databaseRecovery(app) {
  const panel = stack(help(t("Database schema changes are applied by the NetPress plugin lifecycle. This page cannot repair missing tables or change migration history.")),
    help(t("If diagnostics fail or migrations remain pending, ask the site administrator to back up the database, review host and plugin startup logs, and run the supported plugin upgrade or restore a known-good backup.")));
  if (app.ctx.user.capabilities.includes("site:plugins")) panel.append(node("a", { href: "/admin/plugins" }, t("Manage plugins")));
  return panel;
}

/** 支持页和列表共用检查表单；预填参数不会自动发起检查。 */
export function redirectChecker(app, initial = {}) {
  const form = node("form", { class: "rd-stack rd-check-form" });
  const errors = statusHost();
  const resultHost = node("div", { class: "rd-stack", "aria-live": "polite" });
  const url = input("url", initial.url ?? "/", { required: true, placeholder: t("Enter a URL to test") });
  const mode = select("mode", "simulate", [["simulate", t("Rule simulation")], ["http", t("Real HTTP request")]]);
  const methods = ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"];
  const method = select("method", methods.includes(initial.method) ? initial.method : "GET", methods.map((item) => [item, item]));
  const is404 = check("is404", t("Simulate a 404 response"), Boolean(initial.is404));
  const headers = textarea("headers", "", { rows: 4, class: "np-textarea rd-code", placeholder: "User-Agent: Example\nAccept-Language: en" });
  const expectedCode = input("expectedCode", Number(initial.expectedCode) > 0 ? initial.expectedCode : "", { type: "number", min: 100, max: 599, step: 1 });
  const expectedTarget = input("expectedTarget", initial.expectedTarget ?? "");
  const expectedRuleId = input("expectedRuleId", Number(initial.expectedRuleId) > 0 ? initial.expectedRuleId : "", { type: "number", min: 1, step: 1 });
  const ruleNote = help(t("Real responses do not expose a rule ID. Rule identity is compared only in simulation mode."));
  const simulationNote = help(t("Simulate this URL with the current user's identity. No external request is sent."));
  const httpNote = notice(t("This makes an anonymous GET or HEAD request without your cookies or authentication. It can create logs and update visit statistics. Checks follow at most eight responses within twenty seconds."));
  const scopeNote = help(t("Remote checks require public HTTP(S) addresses on ports 80 or 443. This site's own listening address is also allowed. Private remote addresses are not followed."));
  const headerNote = help(t("Real HTTP checks accept only User-Agent and Accept-Language. Other headers are available only in simulation mode."));
  const fields = node("fieldset", { class: "np-fieldset rd-stack" }, field(t("Check mode"), mode), simulationNote, httpNote, scopeNote,
    field(t("URL"), url), field(t("Method"), method), is404,
    node("details", { class: "rd-advanced" }, node("summary", {}, t("Request headers")), stack(field(t("HTTP headers"), headers, t("One header per line, in Name: value format.")), headerNote)),
    node("details", { class: "rd-advanced", open: initial.expectedCode != null || Boolean(initial.expectedTarget) || initial.expectedRuleId != null }, node("summary", {}, t("Expected result")),
      stack(help(t("Compare expectations with the first response or matching rule, before following the chain.")), field(t("Expected HTTP code"), expectedCode), field(t("Expected target URL"), expectedTarget), field(t("Expected rule ID"), expectedRuleId), ruleNote)));
  let simulationMethod = method.value;
  const syncMode = () => {
    const real = mode.value === "http";
    if (real && !["GET", "HEAD"].includes(method.value)) { simulationMethod = method.value; method.value = "GET"; }
    for (const option of method.options) option.disabled = real && !["GET", "HEAD"].includes(option.value);
    is404.hidden = real; is404.control.disabled = real; expectedRuleId.disabled = real;
    simulationNote.hidden = real; httpNote.hidden = !real; scopeNote.hidden = !real; ruleNote.hidden = !real; headerNote.hidden = !real;
  };
  mode.addEventListener("change", () => { if (mode.value === "simulate") method.value = simulationMethod; else simulationMethod = method.value; syncMode(); resultHost.replaceChildren(); });
  method.addEventListener("change", () => { if (mode.value === "simulate") simulationMethod = method.value; });
  syncMode();
  form.append(heading(t("Redirect tester")), fields, errors, button(t("Check redirect"), undefined, "primary", { type: "submit" }), resultHost);
  bindForm(app, form, errors, async () => {
    const parsed = {};
    for (const line of headers.value.split(/\r?\n/).filter((line) => line.trim())) {
      const colon = line.indexOf(":");
      if (colon <= 0) throw new Error(t("Each header must use Name: value format."));
      const name = line.slice(0, colon).trim();
      if (mode.value === "http" && !["user-agent", "accept-language"].includes(name.toLowerCase())) throw new Error(t("Real HTTP checks accept only User-Agent and Accept-Language headers."));
      if (Object.keys(parsed).some((key) => key.toLowerCase() === name.toLowerCase())) throw new Error(t("Enter each request header only once."));
      parsed[name] = line.slice(colon + 1).trim();
    }
    const request = { url: url.value, method: method.value, mode: mode.value, is404: mode.value === "simulate" && is404.control.checked, headers: parsed,
      expectedCode: expectedCode.value === "" ? null : Number(expectedCode.value), expectedTarget: expectedTarget.value, expectedRuleId: expectedRuleId.value === "" ? null : Number(expectedRuleId.value) };
    fields.disabled = true; resultHost.replaceChildren(notice(t("Checking…")));
    try {
      const result = await app.request("/check", { method: "POST", body: request });
      if (app.disposed || !form.isConnected) return;
      const real = result.mode === "http";
      const chain = result.chain || [];
      resultHost.replaceChildren(heading(real ? t("Real HTTP check result") : t("Rule simulation result")));
      if (result.error) resultHost.append(notice(serverMessage(result.error), "warning"));
      else resultHost.append(notice(real ? result.matched ? t("A redirect response was received.") : t("The first response was not a redirect.")
        : result.matched ? t("A matching redirect was found.") : t("No redirect matched this request."), result.matched ? "success" : "info"));
      if (result.loop) resultHost.append(notice(t("A redirect loop was detected."), "warning"));
      if (result.truncated) resultHost.append(notice(real ? t("The check reached the eight-response limit. The final destination was not checked.") : t("Simulation reached eight steps. Further rules were not evaluated."), "warning"));
      resultHost.append(help(t("First result: {0}; HTTP code: {1}; target: {2}", actionLabel(result.action), result.code || "—", result.target || "—")));
      const last = chain.at(-1);
      if (real) {
        if (last) resultHost.append(help(t("Last response URL: {0}; HTTP code: {1}", last.url, result.finalCode || last.code || "—")));
        if (last?.target && (result.loop || result.truncated || result.error)) resultHost.append(help(t("Next target was not completed: {0}", last.target)));
      } else {
        resultHost.append(help(t("Simulation does not request target pages, so their final HTTP status has not been checked.")));
        if (last?.target) {
          try { if (new URL(last.target, last.url || window.location.origin).origin !== window.location.origin) resultHost.append(help(t("Simulation stops before following an external target: {0}", last.target))); } catch { /* 服务端错误目标由结果原样展示。 */ }
        }
      }
      if (result.expectations) {
        resultHost.append(notice(result.expectedMatch ? t("The checked expectations match.") : t("The result differs from the expected redirect."), result.expectedMatch ? "success" : "warning"));
        const labels = { code: t("Expected HTTP code"), target: t("Expected target URL"), rule: t("Expected rule ID") };
        const expected = { code: request.expectedCode, target: request.expectedTarget, rule: request.expectedRuleId };
        resultHost.append(resultTable(t("Expected result comparison"), [t("Expectation"), t("Expected value"), t("Comparison")], Object.entries(result.expectations).map(([key, matched]) =>
          [labels[key] || key, expected[key] ?? "—", matched ? t("Matches") : t("Does not match")])));
      }
      if (real && request.expectedRuleId != null) resultHost.append(help(t("Expected rule ID {0} was not compared because a real HTTP response does not identify the matching rule.", request.expectedRuleId)));
      if (chain.length) resultHost.append(resultTable(t("Redirect chain"), [t("Source URL"), t("Rule ID"), t("Action"), t("Code"), t("Target URL"), t("Redirected by")],
        chain.map((item) => [item.url, item.ruleId ?? "—", actionLabel(item.action), item.code ?? "—", item.target || "—", item.redirectBy || "—"])));
      const copyHost = statusHost();
      const snapshot = JSON.stringify({ request, result }, null, 2);
      resultHost.append(copyHost, button(t("Copy test result"), () => void copyText(app, snapshot, copyHost)));
    } catch (error) { resultHost.replaceChildren(); throw error; }
    finally { if (!app.disposed) { fields.disabled = false; syncMode(); } }
  });
  return form;
}
function actionLabel(action) {
  return ({ url: t("Redirect to URL"), random: t("Redirect to a random post"), pass: t("Pass-through"), error: t("Error status"), nothing: t("Do nothing (ignore)"), response: t("HTTP response") })[action] || action || t("None");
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
