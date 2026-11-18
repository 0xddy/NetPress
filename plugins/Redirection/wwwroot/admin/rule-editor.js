import { t, node, row, stack, button, input, select, textarea, check, field, help, statusHost, bindForm, value, number, checked, groupOptions, queryOptions, suggestions } from "./shared.js";

export const matchOptions = () => [
  ["url", t("URL only")], ["login", t("URL and login status")], ["role", t("URL and role or capability")],
  ["referrer", t("URL and referrer")], ["agent", t("URL and user agent")], ["cookie", t("URL and cookie")],
  ["ip", t("URL and IP")], ["server", t("URL and server")], ["header", t("URL and HTTP header")],
  ["custom", t("URL and custom filter")], ["page", t("URL and 404 page")], ["language", t("URL and language")],
];
export const actionOptions = () => [["url", t("Redirect to URL")], ["random", t("Redirect to a random post")], ["pass", t("Pass-through")], ["error", t("Error status")], ["nothing", t("Do nothing (ignore)")]];
export const redirectCodes = () => [[301, t("301 — Moved Permanently")], [302, t("302 — Found")], [303, t("303 — See Other")], [304, t("304 — Not Modified")], [307, t("307 — Temporary Redirect")], [308, t("308 — Permanent Redirect")]];
const errorCodes = () => [[400, t("400 — Bad Request")], [401, t("401 — Unauthorized")], [403, t("403 — Forbidden")], [404, t("404 — Not Found")], [410, t("410 — Gone")], [418, t("418 — I'm a teapot")], [451, t("451 — Unavailable For Legal Reasons")], [500, t("500 — Internal Server Error")], [501, t("501 — Not Implemented")], [502, t("502 — Bad Gateway")], [503, t("503 — Service Unavailable")], [504, t("504 — Gateway Timeout")]];

export function newRule(app, overrides = {}) {
  const settings = app.data.settings;
  return {
    id: 0, version: 0, url: "", title: "", regex: false, ignoreCase: settings.defaultIgnoreCase,
    ignoreSlash: settings.defaultIgnoreSlash, query: settings.defaultQuery, match: "url",
    condition: { name: "", value: "", regex: false }, action: "url", code: 301, target: "", unmatchedTarget: "",
    groupId: app.data.groups.find((group) => group.enabled && group.module === 1)?.id || app.data.groups[0]?.id || 0,
    position: 0, enabled: true, excludeLogs: false, ...overrides,
  };
}

/** 新增和行内编辑共享一个完整表单，保留版本号与失败时的用户输入。 */
export function ruleEditor(app, rule, onSaved, onCancel) {
  const original = structuredClone(rule);
  const editing = Boolean(rule.id);
  const form = node("form", { class: "rd-rule-form rd-stack", "aria-label": editing ? t("Edit redirect") : t("Add redirect") });
  const errors = statusHost();
  const url = input("url", rule.url, { placeholder: t("The relative URL you want to redirect from"), maxLength: 4096, required: editing });
  const flags = row(check("ignoreCase", t("Ignore case"), rule.ignoreCase), check("ignoreSlash", t("Ignore trailing slash"), rule.ignoreSlash), check("regex", t("Regular expression"), rule.regex));
  const queryControl = select("query", rule.query, queryOptions());
  const regexHelp = help(t("A regular expression matches the complete path and query string. Trailing-slash and query options do not apply; ignore case still applies."));
  const sourceHelp = editing ? t("The source URL is required when editing a redirect.")
    : app.data.settings.autoTarget?.trim() ? t("Leave the source empty to generate a URL from {0}.", app.data.settings.autoTarget)
      : t("Automatic source URL generation is disabled. Enter a source URL.");
  form.append(errors, field(t("Source URL"), stack(suggestions(app, url), flags), sourceHelp),
    field(t("Query parameters"), queryControl), regexHelp);
  const syncRegex = () => {
    const enabled = flags.querySelector('[name="regex"]').checked;
    queryControl.disabled = enabled; flags.querySelector('[name="ignoreSlash"]').disabled = enabled; regexHelp.hidden = !enabled;
  };
  flags.querySelector('[name="regex"]').addEventListener("change", syncRegex); syncRegex();

  const advanced = node("details", { class: "rd-advanced", open: editing || rule.match !== "url" || rule.action !== "url" }, node("summary", {}, t("Advanced options")));
  const match = select("match", rule.match, matchOptions());
  const conditionHost = node("div", { class: "rd-stack" });
  const name = input("condition.name", rule.condition?.name || "");
  const conditionValue = textarea("condition.value", rule.condition?.value || "", { rows: rule.match === "ip" ? 4 : 2 });
  const conditionRegex = check("condition.regex", t("Match the condition as a regular expression"), rule.condition?.regex || false);
  const agentPreset = select("agentPreset", "", [["", t("Custom")], ["mobile", t("Mobile browsers")], ["feeds", t("Feed readers")], ["libraries", t("HTTP libraries")]], {
    "aria-label": t("User agent preset"),
    onChange: (event) => {
      const presets = { mobile: "Mobile|Android|iPhone|iPad", feeds: "Feedly|Feedbin|Inoreader|NewsBlur", libraries: "curl|wget|python-requests|Go-http-client" };
      if (presets[event.target.value]) { conditionValue.value = presets[event.target.value]; conditionRegex.control.checked = true; }
    },
  });
  const headerPreset = select("headerPreset", "", [["", t("Custom")], ["Accept-Language", t("Accept-Language")], ["X-Forwarded-Proto", t("X-Forwarded-Proto")]], {
    "aria-label": t("Request header preset"), onChange: (event) => { if (event.target.value) name.value = event.target.value; },
  });
  const renderCondition = () => {
    conditionHost.replaceChildren();
    const kind = match.value;
    const labels = {
      role: t("Role or capability"), referrer: t("Referrer"), agent: t("User agent"), cookie: t("Cookie value"),
      ip: t("IP addresses or CIDR ranges"), server: t("Server URL"), header: t("Header value"), custom: t("Filter value"), language: t("Languages"),
    };
    if (["cookie", "header", "custom"].includes(kind)) {
      conditionHost.append(field(kind === "cookie" ? t("Cookie name") : kind === "header" ? t("Header name") : t("Filter name"), name));
    }
    if (labels[kind]) {
      conditionValue.rows = kind === "ip" ? 4 : 2;
      conditionValue.placeholder = kind === "ip" ? t("One IP address or CIDR range per line") : kind === "language" ? t("Comma-separated language codes, for example en, zh-CN") : "";
      conditionHost.append(field(labels[kind], conditionValue));
    }
    if (kind === "agent") conditionHost.append(agentPreset);
    if (kind === "header") conditionHost.append(headerPreset);
    if (["referrer", "agent", "cookie", "server", "header"].includes(kind)) conditionHost.append(conditionRegex);
    if (kind === "custom") conditionHost.append(help(t("A registered NetPress condition hook evaluates this filter. An unregistered filter does not match.")));
    if (kind === "page") conditionHost.append(help(t("This condition only matches a 404 response for the source URL.")));
    if (kind === "login") conditionHost.append(help(t("Choose a target for signed-in and signed-out visitors. Leave a branch empty to ignore it.")));
    renderTargets();
  };
  const action = select("action", rule.action, actionOptions());
  const code = select("code", rule.code, rule.action === "error" ? errorCodes() : redirectCodes());
  const codeField = field(t("HTTP code"), code);
  advanced.append(stack(field(t("Title"), input("title", rule.title, { placeholder: t("Describe the purpose of this redirect (optional)") })),
    field(t("Match"), match), conditionHost, field(t("When matched"), action), codeField,
    check("excludeLogs", t("Exclude from logs"), rule.excludeLogs)));
  form.append(advanced);

  const target = input("target", rule.target, { placeholder: t("Enter a target URL or search published content") });
  const unmatched = input("unmatchedTarget", rule.unmatchedTarget, { placeholder: t("Target when the condition does not match; leave empty to ignore") });
  const targetSuggest = suggestions(app, target);
  const unmatchedSuggest = suggestions(app, unmatched);
  const targets = node("div", { class: "rd-stack rd-targets" });
  function renderTargets() {
    targets.replaceChildren();
    if (!["url", "pass"].includes(action.value)) return;
    const dual = !["url", "page"].includes(match.value);
    targets.append(field(match.value === "login" ? t("Logged in") : dual ? t("Matched target") : t("Target URL"), targetSuggest));
    if (dual) targets.append(field(match.value === "login" ? t("Logged out") : t("Unmatched target"), unmatchedSuggest));
    if (action.value === "pass") targets.append(help(t("A local target rewrites the public request internally. An HTTP(S) target passes through the remote response.")));
    if (dual) targets.append(help(t("An empty target leaves that branch unchanged.")));
  }
  const renderAction = () => {
    const options = action.value === "error" ? errorCodes() : redirectCodes();
    const saved = Number(code.value);
    code.replaceChildren(...options.map(([id, label]) => node("option", { value: id }, label)));
    code.value = String(options.some(([id]) => id === saved) ? saved : action.value === "error" ? 404 : 301);
    codeField.hidden = !["url", "random", "error"].includes(action.value);
    renderTargets();
  };
  match.addEventListener("change", renderCondition);
  action.addEventListener("change", renderAction);
  renderAction(); renderCondition();
  form.append(targets, field(t("Group"), select("groupId", rule.groupId, groupOptions(app))),
    field(t("Position"), input("position", rule.position, { type: "number", min: 0, step: 1 })),
    check("enabled", t("Enabled"), rule.enabled));
  const save = button(editing ? t("Save redirect") : t("Add redirect"), undefined, "primary", { type: "submit", disabled: app.data.groups.length === 0 });
  form.append(row(save, onCancel ? button(t("Cancel"), onCancel) : null));
  if (!app.data.groups.length) form.append(help(t("Create a group before adding redirects.")));
  bindForm(app, form, errors, async () => {
    const payload = {
      ...original, url: value(form, "url"), title: value(form, "title"), regex: checked(form, "regex"),
      ignoreCase: checked(form, "ignoreCase"), ignoreSlash: checked(form, "ignoreSlash"), query: value(form, "query"),
      match: match.value, condition: { name: name.value, value: conditionValue.value, regex: conditionRegex.control.checked },
      action: action.value, code: Number(code.value), target: target.value, unmatchedTarget: unmatched.value,
      groupId: number(form, "groupId"), position: number(form, "position"), enabled: checked(form, "enabled"), excludeLogs: checked(form, "excludeLogs"),
    };
    const result = await app.request(editing ? `/rules/${rule.id}` : "/rules", { method: editing ? "PUT" : "POST", body: payload });
    if (!app.disposed) await onSaved(result);
  });
  return form;
}
