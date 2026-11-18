const apiUrl = "/api/netpress.query-monitor/v1";
const adminUrl = "/admin/query-monitor";
const slowMs = 50;
const chinese = document.documentElement.lang.toLowerCase().startsWith("zh");
const tr = (english, zh) => chinese ? zh : english;
const text = {
  title: "Query Monitor",
  requests: tr("Recent requests", "最近请求"),
  loading: tr("Loading diagnostics…", "正在加载诊断…"),
  noRequests: tr("No completed requests to show yet.", "暂无已完成的请求。"),
  noEvents: tr("No diagnostic events recorded for this request.", "此请求暂无诊断事件。"),
  noMatches: tr("No events match these filters.", "没有符合筛选条件的事件。"),
  unavailable: tr("Diagnostics could not be loaded.", "无法加载诊断。"),
  denied: tr("You do not have permission to view these diagnostics.", "你没有查看诊断的权限。"),
  expired: tr("This request is no longer available.", "此请求已过期或不可用。"),
  refresh: tr("Refresh", "刷新"),
  retry: tr("Retry", "重试"),
  close: tr("Close", "关闭"),
  started: tr("Started", "开始时间"),
  duration: tr("Duration", "耗时"),
  queries: tr("SQL queries", "SQL 查询"),
  queryTime: tr("SQL time", "SQL 耗时"),
  dropped: tr("Events omitted", "省略的事件"),
  status: tr("Status", "状态"),
  activity: tr("Activity", "活动"),
  timeline: tr("Timeline", "时间线"),
  breakdown: tr("SQL breakdown", "SQL 汇总"),
  environment: tr("Environment", "环境"),
  event: tr("Event", "事件"),
  component: tr("Component", "组件"),
  caller: tr("Caller", "调用者"),
  category: tr("Category", "类别"),
  sqlType: tr("SQL type", "SQL 类型"),
  sqlState: tr("SQL status", "SQL 状态"),
  all: tr("All", "全部"),
  unknown: tr("Unattributed", "未归属"),
  count: tr("Count", "次数"),
  totalTime: tr("Total time", "总耗时"),
  failed: tr("Failed", "失败"),
  slow: tr("Slow (≥ 50 ms)", "慢查询（≥ 50 毫秒）"),
  duplicate: tr("Duplicate SQL command", "重复 SQL 命令"),
  session: tr("Anonymous request diagnostics", "匿名请求诊断"),
  sessionHint: tr("Inspect anonymous requests from this browser for up to 48 hours.", "可在此浏览器中诊断匿名请求，最长 48 小时。"),
  sessionEnable: tr("Enable anonymous diagnostics", "启用匿名诊断"),
  sessionDisable: tr("End anonymous diagnostics", "结束匿名诊断"),
  sessionOn: tr("Anonymous diagnostics enabled.", "匿名诊断已启用。"),
  sessionOff: tr("Anonymous diagnostics disabled.", "匿名诊断已关闭。"),
  sessionToken: tr("Reload the page to refresh the security token.", "请重新加载页面以刷新安全令牌。"),
};
const categories = {
  sql: "SQL",
  http: tr("Outbound HTTP", "出站 HTTP"),
  hook: tr("Hooks", "钩子"),
  block: tr("Blocks", "区块"),
  route: tr("Routing", "路由"),
  template: tr("Templates", "模板"),
  asset: tr("Assets", "资源"),
  cache: tr("Cache", "缓存"),
  capability: tr("Authorization", "授权"),
  error: tr("Errors", "错误"),
  log: tr("Logs", "日志"),
};
const number = new Intl.NumberFormat(undefined, { maximumFractionDigits: 2 });
const date = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "medium" });
const ms = value => `${number.format(value)} ms`;
const clock = value => value && Number.isFinite(Date.parse(value)) ? date.format(Date.parse(value)) : "—";
const categoryName = value => Object.hasOwn(categories, value) ? categories[value] : value;
const attribution = value => value || text.unknown;

function node(tag, attributes, ...children) {
  const element = document.createElement(tag);
  for (const [key, value] of Object.entries(attributes)) {
    if (value != null) element.setAttribute(key, value);
  }
  for (const child of children.flat()) {
    if (child != null && typeof child !== "boolean") {
      element.append(child instanceof Node ? child : document.createTextNode(String(child)));
    }
  }
  return element;
}

function button(label, activate, attributes = {}) {
  const element = node("button", { type: "button", class: "qm-button", ...attributes }, label);
  element.addEventListener("click", activate);
  return element;
}

function status(message, retry) {
  return node("div", { class: "qm-notice", role: "status" }, message, retry && button(text.retry, retry));
}

function failure(error, retry) {
  if (error.status === 401 || error.status === 403) return status(text.denied);
  if (error.status === 404 || error.status === 410) return status(text.expired);
  return status(text.unavailable, retry);
}

async function request(path, signal, method = "GET", headers = {}) {
  const response = await fetch(`${apiUrl}${path}`, {
    method, headers: { Accept: "application/json", ...headers }, credentials: "same-origin", cache: "no-store", signal,
  });
  if (response.status === 401 || response.status === 403 || !response.ok || response.redirected) {
    throw Object.assign(new Error("Request diagnostics unavailable"), { status: response.redirected ? 401 : response.status });
  }
  return response.status === 204 ? null : response.json();
}

function description(pairs) {
  return node("dl", { class: "qm-facts" }, pairs.map(([key, value]) =>
    node("div", {}, node("dt", {}, key), node("dd", {}, value))));
}

function select(label, values, name, selected, onChange) {
  const control = node("select", {}, node("option", { value: "" }, text.all),
    values.map(value => node("option", { value }, name(value))));
  control.value = selected;
  control.addEventListener("change", () => onChange(control.value));
  return node("label", { class: "qm-filter" }, node("span", {}, label), control);
}

function table(headers, rows, label, focusRows = false) {
  return node("div", { class: "qm-table-wrap", tabindex: "0", role: "region", "aria-label": label },
    node("table", {}, node("thead", {}, node("tr", {}, headers.map(header => node("th", { scope: "col" }, header)))),
      node("tbody", {}, rows.map(row => node("tr", { tabindex: focusRows ? "-1" : null },
        row.map(cell => node("td", {}, cell)))))));
}

function grouped(events, property) {
  const totals = new Map();
  for (const event of events) {
    const key = attribution(event[property]);
    const group = totals.get(key) ?? { count: 0, time: 0 };
    group.count++;
    group.time += event.durationMs;
    totals.set(key, group);
  }
  return [...totals.entries()].sort(([, a], [, b]) => b.time - a.time)
    .map(([key, group]) => [key, number.format(group.count), ms(group.time)]);
}

function sqlBreakdown(events) {
  if (events.length === 0) return null;
  return node("details", { class: "qm-section" }, node("summary", {}, text.breakdown),
    [["component", text.component], ["caller", text.caller], ["label", text.sqlType]].map(([property, label]) =>
      table([label, text.count, text.totalTime], grouped(events, property), `${text.breakdown} · ${label}`)));
}

function timeline(events, elapsedMs, activity) {
  if (events.length === 0) return null;
  const max = events.reduce((end, event) => Math.max(end, event.startMs + event.durationMs), Math.max(elapsedMs, 1));
  const eventRows = activity.querySelectorAll("tbody tr");
  const rows = events.map((event, index) => {
    const label = `${categoryName(event.category)} · ${event.label}`;
    const bar = node("span", { class: "qm-timeline-bar", "data-failed": String(Boolean(event.failed)) });
    bar.style.setProperty("--qm-offset", `${Math.max(0, event.startMs / max * 100)}%`);
    bar.style.setProperty("--qm-length", `${Math.max(0, event.durationMs / max * 100)}%`);
    return node("li", {}, button(label, () => eventRows[index].focus(), { class: "qm-timeline-label" }),
      node("span", { class: "qm-timeline-track", "aria-hidden": "true" }, bar),
      node("span", { class: "qm-timeline-time" }, `${ms(event.startMs)} + ${ms(event.durationMs)}`, event.failed ? ` · ${text.failed}` : ""));
  });
  return node("details", { class: "qm-section", open: "" }, node("summary", {}, text.timeline),
    node("ol", { class: "qm-timeline" }, rows));
}

function diagnostics(data) {
  const events = [...data.events].sort((a, b) => a.startMs - b.startMs);
  const sql = events.filter(event => event.category === "sql");
  const templates = new Map();
  for (const event of sql) {
    if (event.sqlKey) templates.set(event.sqlKey, (templates.get(event.sqlKey) ?? 0) + 1);
  }
  const isDuplicate = event => (templates.get(event.sqlKey) ?? 0) > 1;
  const flags = {
    failed: event => event.failed,
    slow: event => event.durationMs >= slowMs,
    duplicate: isDuplicate,
  };
  const distinct = (items, property) => [...new Set(items.map(item => item[property]).filter(Boolean))].sort();
  const body = node("div", { class: "qm-results" });
  const filters = {};
  const change = (key, value) => {
    filters[key] = value;
    render();
  };
  const controls = [select(text.category, distinct(events, "category"), categoryName, "", value => change("category", value))];
  if (sql.length > 0) {
    controls.push(
      select(text.sqlType, distinct(sql, "label"), String, "", value => change("label", value)),
      select(text.component, distinct(sql, "component"), String, "", value => change("component", value)),
      select(text.caller, distinct(sql, "caller"), String, "", value => change("caller", value)),
      select(text.sqlState, Object.keys(flags), value => text[value], "", value => change("flag", value)),
    );
  }

  function render() {
    const sqlOnly = filters.label || filters.component || filters.caller || filters.flag;
    const visible = events.filter(event =>
      (!filters.category || event.category === filters.category) &&
      (!sqlOnly || (event.category === "sql" &&
        (!filters.label || event.label === filters.label) &&
        (!filters.component || event.component === filters.component) &&
        (!filters.caller || event.caller === filters.caller) &&
        (!filters.flag || flags[filters.flag](event)))));
    const rows = visible.map(event => [
      categoryName(event.category),
      node("span", { class: "qm-event" }, event.label,
        event.detail && node("code", {}, event.detail)),
      attribution(event.component), attribution(event.caller), ms(event.durationMs),
      node("span", { class: "qm-flags" },
        event.failed && node("span", { class: "qm-failed" }, text.failed),
        event.category === "sql" && event.durationMs >= slowMs && node("span", {}, text.slow),
        event.category === "sql" && isDuplicate(event) && node("span", {}, text.duplicate)),
    ]);
    if (rows.length === 0) {
      body.replaceChildren(status(events.length ? text.noMatches : text.noEvents));
      return;
    }
    const activity = table([text.category, text.event, text.component, text.caller, text.duration, text.status], rows, text.activity, true);
    body.replaceChildren(timeline(visible, data.elapsedMs, activity), activity);
    const breakdown = sqlBreakdown(visible.filter(event => event.category === "sql"));
    if (breakdown) body.append(breakdown);
  }

  render();
  const summary = [
    [text.status, data.status || "—"], [text.duration, ms(data.elapsedMs)], [text.queries, number.format(data.queryCount)],
    [text.queryTime, ms(data.queryMs)], [text.started, clock(data.startedAt)],
  ];
  if (data.dropped > 0) summary.push([text.dropped, number.format(data.dropped)]);
  const environment = Object.entries(data.environment ?? {});
  return node("section", { class: "qm-diagnostics" }, node("h3", {}, `${data.method} ${data.path}`), description(summary),
    events.length > 0 && node("div", { class: "qm-filters" }, controls), body,
    environment.length > 0 && node("details", { class: "qm-section" }, node("summary", {}, text.environment), description(environment)));
}

function detailsLoader(target) {
  let pending;
  return {
    async show(id) {
      pending?.abort();
      const current = new AbortController();
      pending = current;
      target.replaceChildren(status(text.loading));
      try {
        const data = await request(`/requests/${encodeURIComponent(id)}`, current.signal);
        if (!current.signal.aborted) target.replaceChildren(diagnostics(data));
      } catch (error) {
        if (!current.signal.aborted) target.replaceChildren(failure(error, () => this.show(id)));
      }
    },
    clear() {
      pending?.abort();
      target.replaceChildren();
    },
  };
}

function sessionControl(context, signal) {
  let enabled = false;
  const message = node("div", { class: "qm-session-status", role: "status" });
  const toggle = button(text.sessionEnable, update);
  const section = node("details", { class: "qm-section qm-session" }, node("summary", {}, text.session),
    node("div", { class: "qm-session-body" }, node("p", {}, text.sessionHint), toggle, message));
  toggle.disabled = true;

  function showState() {
    toggle.textContent = enabled ? text.sessionDisable : text.sessionEnable;
    message.textContent = enabled ? text.sessionOn : text.sessionOff;
    toggle.disabled = false;
  }

  async function load() {
    message.textContent = text.loading;
    try {
      const state = await request("/session", signal);
      if (signal.aborted) return;
      enabled = state.enabled;
      showState();
    } catch (error) {
      if (!signal.aborted) message.replaceChildren(failure(error, load));
    }
  }

  async function update() {
    const csrf = context?.csrf;
    if (!csrf?.token || !csrf.header) {
      message.textContent = text.sessionToken;
      return;
    }
    toggle.disabled = true;
    message.textContent = text.loading;
    try {
      await request("/session", signal, enabled ? "DELETE" : "POST", { [csrf.header]: csrf.token });
      if (signal.aborted) return;
      enabled = !enabled;
      showState();
      toggle.focus();
    } catch (error) {
      if (signal.aborted) return;
      toggle.disabled = false;
      message.replaceChildren(failure(error, update));
    }
  }

  void load();
  return section;
}

export default function mount(element, context) {
  let listRequest;
  let selectedId;
  const requestParameter = new URLSearchParams(location.search).get("request");
  let linkedId = /^[a-f0-9]{32}$/i.test(requestParameter ?? "") ? requestParameter : null;
  const life = new AbortController();
  const list = node("div", { class: "qm-list" });
  const detail = node("div", { class: "qm-detail" });
  const loader = detailsLoader(detail);
  const heading = node("div", { class: "qm-heading" }, node("h2", {}, text.requests), button(text.refresh, load));
  const root = node("div", { class: "np-qm np-qm-admin" }, heading,
    sessionControl(context, life.signal), node("div", { class: "qm-workspace" }, list, detail));
  element.append(root);

  async function load() {
    listRequest?.abort();
    const current = new AbortController();
    listRequest = current;
    list.replaceChildren(status(text.loading));
    try {
      const requests = await request("/requests", current.signal);
      if (current.signal.aborted) return;
      selectedId = linkedId ?? (requests.some(item => item.id === selectedId) ? selectedId : requests[0]?.id);
      linkedId = null;
      if (requests.length === 0) {
        list.replaceChildren(status(text.noRequests));
        if (selectedId) void loader.show(selectedId);
        else loader.clear();
        return;
      }
      const entries = requests.map(item => node("li", {}, button([
        node("strong", {}, `${item.method} ${item.path}`),
        node("small", {}, `${item.status || "—"} · ${ms(item.elapsedMs)} · ${text.queries} ${number.format(item.queryCount)}`),
      ], event => {
        selectedId = item.id;
        for (const entry of list.querySelectorAll("[aria-pressed]")) entry.setAttribute("aria-pressed", String(entry === event.currentTarget));
        void loader.show(selectedId);
      }, { "aria-pressed": String(item.id === selectedId) })));
      list.replaceChildren(node("ul", { "aria-label": text.requests }, entries));
      void loader.show(selectedId);
    } catch (error) {
      if (current.signal.aborted) return;
      list.replaceChildren(failure(error, load));
      loader.clear();
    }
  }

  void load();
  return () => {
    life.abort();
    listRequest?.abort();
    loader.clear();
    root.remove();
  };
}

function attachFront(marker, index) {
  const id = marker.getAttribute("data-query-monitor");
  if (!id || marker.querySelector(".np-qm-front")) return;
  const title = `np-qm-title-${index}`;
  const panelId = `np-qm-panel-${index}`;
  const content = node("div", { class: "qm-front-content" });
  const loader = detailsLoader(content);
  const count = marker.getAttribute("data-qm-count");
  const duration = marker.getAttribute("data-qm-ms");
  const hasSummary = count !== null && duration !== null && Number.isFinite(Number(count)) && Number.isFinite(Number(duration));
  const triggerLabel = [text.title];
  if (hasSummary) {
    triggerLabel.push(node("span", { class: "qm-trigger-summary" }, `${text.queries} ${number.format(Number(count))} · ${ms(Number(duration))}`));
  }
  const trigger = button(triggerLabel, toggle, { "aria-expanded": "false", "aria-controls": panelId });
  const close = button(text.close, hide);
  const panel = node("section", { class: "qm-front-panel", id: panelId, hidden: "", "aria-labelledby": title },
    node("div", { class: "qm-heading" }, node("h2", { id: title }, text.title), close), content,
    node("p", { class: "qm-admin-link" }, node("a", { href: adminUrl }, text.requests)));
  const root = node("div", { class: "np-qm np-qm-front" }, panel, trigger);
  root.addEventListener("keydown", event => {
    if (event.key === "Escape" && !panel.hidden) {
      event.stopPropagation();
      hide();
    }
  });
  marker.append(root);

  function hide() {
    panel.hidden = true;
    trigger.setAttribute("aria-expanded", "false");
    loader.clear();
    trigger.focus();
  }

  function toggle() {
    if (!panel.hidden) {
      hide();
      return;
    }
    panel.hidden = false;
    trigger.setAttribute("aria-expanded", "true");
    close.focus();
    void loader.show(id);
  }
}

function initFront() {
  document.querySelectorAll("[data-query-monitor]").forEach(attachFront);
}

if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", initFront, { once: true });
else initFront();
