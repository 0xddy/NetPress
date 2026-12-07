const apiUrl = "/api/netpress.query-monitor/v1";
const adminUrl = "/admin/query-monitor";
const slowMs = 50;
const chinese = document.documentElement.lang.toLowerCase().startsWith("zh");
let cachedI18nSource = null;
let cachedPluginMessages = null;
const readPluginMessages = (domain) => {
  const raw = document.getElementById("np-i18n")?.textContent ?? null;
  if (raw === cachedI18nSource) return cachedPluginMessages;
  cachedI18nSource = raw;
  cachedPluginMessages = null;
  if (!raw) return null;
  try {
    const parsed = JSON.parse(raw);
    const messages = parsed?.domains?.[domain]?.messages;
    if (messages && typeof messages === "object" && !Array.isArray(messages)) {
      cachedPluginMessages = messages;
    }
  } catch {
    cachedPluginMessages = null;
  }
  return cachedPluginMessages;
};
const tr = (english, zh) => {
  const messages = readPluginMessages("netpress.query-monitor");
  if (messages && Object.hasOwn(messages, english) && typeof messages[english] === "string" && messages[english].length > 0) {
    return messages[english];
  }
  return chinese ? zh : english;
};
const text = {
  title: "Query Monitor",
  requests: tr("Recent requests", "最近请求"),
  chooseRequest: tr("Choose a request", "选择请求"),
  viewInAdmin: tr("View in admin", "在后台查看"),
  collapse: tr("Show less", "收起"),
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
  sqlSource: tr("SQL source", "SQL 来源"),
  sqlState: tr("SQL status", "SQL 状态"),
  memory: tr("Process memory during this request", "请求期间的进程内存"),
  heapPeak: tr("Sampled process heap peak", "进程托管堆采样峰值"),
  heapStart: tr("Managed heap at start", "起始托管堆"),
  heapEnd: tr("Managed heap at end", "结束托管堆"),
  allocated: tr("Estimated managed allocations", "托管分配量估算"),
  samples: tr("Samples", "采样数"),
  memoryHint: tr("Measurements start after authentication. They include concurrent requests and background work in the same process. Sampling can miss brief peaks.", "从身份验证后开始采样，包含同一进程内的并行请求和后台任务。短暂峰值可能落在两次采样之间。"),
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
const locale = document.documentElement.lang || undefined;
const number = new Intl.NumberFormat(locale, { maximumFractionDigits: 2 });
const date = new Intl.DateTimeFormat(locale, { dateStyle: "medium", timeStyle: "medium" });
const ms = value => `${number.format(value)} ms`;
const mib = value => `${number.format(value / (1024 * 1024))} MiB`;
const clock = value => value && Number.isFinite(Date.parse(value)) ? date.format(Date.parse(value)) : "—";
const categoryName = value => Object.hasOwn(categories, value) ? categories[value] : value;
const attribution = value => value || text.unknown;
const sqlSourceName = value => value === "adoNet" ? "ADO.NET" : "EF Core";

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

function status(message, retry, kind = "info") {
  return node("div", { class: "qm-notice", role: "status", "data-kind": kind }, message, retry && button(text.retry, retry));
}

function failure(error, retry) {
  if (error.status === 401 || error.status === 403) return status(text.denied, null, "warning");
  if (error.status === 404 || error.status === 410) return status(text.expired, null, "warning");
  return status(text.unavailable, retry, "error");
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

function qualifiedName(value) {
  return value.split(".").flatMap((part, index) => index ? [".", node("wbr", {}), part] : [part]);
}

function readable(value, limit, tag = "span", format = String) {
  const string = String(value);
  if (string.length <= limit) return node(tag, {}, format(string));
  return node("details", { class: "qm-long-value" },
    node("summary", {}, node(tag, { class: "qm-preview" }, format(string.slice(0, limit) + "…")),
      node("span", { class: "qm-collapse" }, text.collapse)), node(tag, { class: "qm-full" }, format(string)));
}

function description(pairs) {
  return node("dl", { class: "qm-facts" }, pairs.map(([key, value]) =>
    node("div", {}, node("dt", {}, key), node("dd", {}, readable(value, 100)))));
}

function select(label, values, name, selected, onChange) {
  const control = node("select", { "aria-label": label }, node("option", { value: "" }, text.all),
    values.map(value => node("option", { value }, name(value))));
  control.value = selected;
  control.addEventListener("change", () => onChange(control.value));
  return node("label", { class: "qm-filter" }, node("span", {}, label), node("span", { class: "qm-select" }, control));
}

function table(headers, rows, label, focusRows = false) {
  return node("div", { class: "qm-table-wrap", tabindex: "0", role: "region", "aria-label": label },
    node("table", { class: focusRows ? "qm-activity" : "qm-totals" }, node("thead", {}, node("tr", {}, headers.map(header => node("th", { scope: "col" }, header)))),
      node("tbody", {}, rows.map(row => node("tr", { tabindex: focusRows ? "-1" : null },
        row.map((cell, index) => node("td", { "data-label": headers[index] }, cell)))))));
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
    .map(([key, group]) => [readable(key, 56), number.format(group.count), ms(group.time)]);
}

function sqlBreakdown(events, open) {
  if (events.length === 0) return null;
  return node("details", { class: "qm-section qm-breakdown", open: open ? "" : null }, node("summary", {}, text.breakdown),
    [["component", text.component], ["caller", text.caller], ["label", text.sqlType]].map(([property, label]) =>
      table([label, text.count, text.totalTime], grouped(events, property), `${text.breakdown} · ${label}`)));
}

function timeline(events, elapsedMs, activity, open) {
  if (events.length === 0) return null;
  const max = events.reduce((end, event) => Math.max(end, event.startMs + event.durationMs), Math.max(elapsedMs, 1));
  const eventRows = activity.querySelectorAll("tbody tr");
  const rows = events.map((event, index) => {
    const label = `${categoryName(event.category)} · ${event.label}`;
    const bar = node("span", { class: "qm-timeline-bar", "data-failed": String(Boolean(event.failed)) });
    bar.style.setProperty("--qm-offset", `${Math.max(0, event.startMs / max * 100)}%`);
    bar.style.setProperty("--qm-length", `${Math.max(0, event.durationMs / max * 100)}%`);
    return node("li", {}, button(label, () => eventRows[index].focus(), { class: "qm-timeline-label", title: label }),
      node("span", { class: "qm-timeline-track", "aria-hidden": "true" }, bar),
      node("span", { class: "qm-timeline-time" }, `${ms(event.startMs)} + ${ms(event.durationMs)}`, event.failed ? ` · ${text.failed}` : ""));
  });
  return node("details", { class: "qm-section qm-timeline-section", open: open ? "" : null }, node("summary", {}, text.timeline),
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
  let timelineOpen = !matchMedia("(max-width: 40rem)").matches;
  let breakdownOpen = false;
  const change = (key, value) => {
    filters[key] = value;
    if (key === "category") {
      const hideSql = Boolean(value && value !== "sql");
      for (const field of controls.slice(1)) {
        field.hidden = hideSql;
        if (hideSql) field.querySelector("select").value = "";
      }
      if (hideSql) {
        for (const sqlFilter of ["label", "component", "caller", "sqlSource", "flag"]) delete filters[sqlFilter];
      }
    }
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
    const sources = distinct(sql, "sqlSource");
    if (sources.length > 1)
      controls.push(select(text.sqlSource, sources, sqlSourceName, "", value => change("sqlSource", value)));
  }

  function render() {
    timelineOpen = body.querySelector(".qm-timeline-section")?.open ?? timelineOpen;
    breakdownOpen = body.querySelector(".qm-breakdown")?.open ?? breakdownOpen;
    const sqlOnly = filters.label || filters.component || filters.caller || filters.sqlSource || filters.flag;
    const visible = events.filter(event =>
      (!filters.category || event.category === filters.category) &&
      (!sqlOnly || (event.category === "sql" &&
        (!filters.label || event.label === filters.label) &&
        (!filters.component || event.component === filters.component) &&
        (!filters.caller || event.caller === filters.caller) &&
        (!filters.sqlSource || event.sqlSource === filters.sqlSource) &&
        (!filters.flag || flags[filters.flag](event)))));
    const rows = visible.map(event => [
      categoryName(event.category),
      node("div", { class: "qm-event" }, readable(event.sqlSource ? `${event.label} · ${sqlSourceName(event.sqlSource)}` : event.label, 48),
        event.detail && readable(event.detail, 96, "code")),
      readable(attribution(event.component), 44, "span", qualifiedName),
      readable(attribution(event.caller), 48, "span", qualifiedName), ms(event.durationMs),
      node("span", { class: "qm-flags" },
        event.failed && node("span", { class: "qm-failed" }, text.failed),
        event.category === "sql" && event.durationMs >= slowMs && node("span", { class: "qm-slow" }, text.slow),
        event.category === "sql" && isDuplicate(event) && node("span", { class: "qm-duplicate" }, text.duplicate)),
    ]);
    if (rows.length === 0) {
      body.replaceChildren(status(events.length ? text.noMatches : text.noEvents));
      return;
    }
    const activity = table([text.category, text.event, text.component, text.caller, text.duration, text.status], rows, text.activity, true);
    body.replaceChildren(timeline(visible, data.elapsedMs, activity, timelineOpen), activity);
    const breakdown = sqlBreakdown(visible.filter(event => event.category === "sql"), breakdownOpen);
    if (breakdown) body.append(breakdown);
  }

  render();
  const summary = [
    [text.status, data.status || "—"], [text.duration, ms(data.elapsedMs)], [text.queries, number.format(data.queryCount)],
    [text.queryTime, ms(data.queryMs)], [text.started, clock(data.startedAt)],
  ];
  if (data.dropped > 0) summary.push([text.dropped, number.format(data.dropped)]);
  const memory = data.memory;
  if (memory) summary.push([text.heapPeak, mib(memory.managedHeapPeakBytes)]);
  const memoryDetails = memory && node("details", { class: "qm-section" }, node("summary", {}, text.memory),
    description([
      [text.heapStart, mib(memory.managedHeapStartBytes)], [text.heapEnd, mib(memory.managedHeapEndBytes)],
      [text.allocated, mib(memory.managedAllocatedBytes)], [text.samples, number.format(memory.sampleCount)],
    ]), node("p", {}, text.memoryHint));
  const environment = Object.entries(data.environment ?? {});
  const heading = `${data.method} ${data.path}`;
  const title = node("h3", { title: heading }, heading);
  const path = heading.length > 64 ? node("details", { class: "qm-path" }, node("summary", {}, title)) : title;
  return node("section", { class: "qm-diagnostics", "aria-label": heading },
    path, description(summary), memoryDetails,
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
  const narrow = matchMedia("(max-width: 48rem)");
  const picker = node("details", { class: "qm-picker", open: narrow.matches ? null : "" },
    node("summary", {}, text.chooseRequest), list);
  const resizePicker = () => { picker.open = !narrow.matches; };
  narrow.addEventListener("change", resizePicker);
  const heading = node("div", { class: "qm-heading" }, node("h2", {}, text.requests), button(text.refresh, load));
  const root = node("div", { class: "np-qm np-qm-admin", "data-np-ui": "standalone" }, heading,
    sessionControl(context, life.signal), node("div", { class: "qm-workspace" }, picker, detail));
  element.append(root);

  async function load() {
    listRequest?.abort();
    const current = new AbortController();
    listRequest = current;
    const previousList = list.querySelector("ul");
    if (!previousList) list.replaceChildren(status(text.loading));
    list.setAttribute("aria-busy", "true");
    try {
      const requests = await request("/requests", current.signal);
      if (current.signal.aborted) return;
      selectedId = linkedId ?? (requests.some(item => item.id === selectedId) ? selectedId : requests[0]?.id);
      linkedId = null;
      if (requests.length === 0) {
        picker.open = true;
        list.replaceChildren(status(text.noRequests));
        if (selectedId) void loader.show(selectedId);
        else loader.clear();
        return;
      }
      const entries = requests.map(item => node("li", {}, button([
        node("strong", { title: `${item.method} ${item.path}` }, `${item.method} ${item.path}`),
        node("small", {}, node("span", { class: item.status >= 400 ? "qm-status-error" : null }, item.status || "—"),
          ` · ${ms(item.elapsedMs)} · ${text.queries} ${number.format(item.queryCount)}`),
      ], event => {
        selectedId = item.id;
        for (const entry of list.querySelectorAll("[aria-pressed]")) entry.setAttribute("aria-pressed", String(entry === event.currentTarget));
        void loader.show(selectedId);
        if (narrow.matches) {
          picker.open = false;
          picker.querySelector("summary").focus();
        }
      }, { "aria-pressed": String(item.id === selectedId) })));
      const nextList = node("ul", { "aria-label": text.requests }, entries);
      const offset = previousList?.scrollTop ?? 0;
      list.replaceChildren(nextList);
      nextList.scrollTop = offset;
      void loader.show(selectedId);
    } catch (error) {
      if (current.signal.aborted) return;
      picker.open = true;
      list.replaceChildren(failure(error, load));
      loader.clear();
    } finally {
      if (!current.signal.aborted) list.removeAttribute("aria-busy");
    }
  }

  void load();
  return () => {
    life.abort();
    narrow.removeEventListener("change", resizePicker);
    listRequest?.abort();
    loader.clear();
    root.remove();
  };
}

const frontLayoutText = {
  dock: tr("Dock", "停靠"),
  bottom: tr("Bottom", "底部"),
  left: tr("Left", "左侧"),
  right: tr("Right", "右侧"),
  drag: tr("Drag to a screen edge to dock", "拖到屏幕边缘停靠"),
  resize: tr("Resize diagnostics", "调整诊断面板大小"),
  resizeHint: tr("Drag or use arrow keys to resize", "拖动或使用方向键调整大小"),
};
const frontLayoutKey = "netpress.query-monitor.layout";
const frontDocks = ["bottom", "left", "right"];

function loadFrontLayout() {
  const layout = { dock: "bottom", height: null, width: null };
  try {
    const saved = JSON.parse(localStorage.getItem(frontLayoutKey));
    if (frontDocks.includes(saved?.dock)) layout.dock = saved.dock;
    for (const size of ["height", "width"]) {
      if (Number.isFinite(saved?.[size]) && saved[size] > 0) layout[size] = saved[size];
    }
  } catch {
    // 存储被禁用或偏好无效时仍可使用抽屉。
  }
  return layout;
}

function frontDockAt(x, y) {
  const width = document.documentElement.clientWidth;
  const height = window.innerHeight;
  const distance = Math.min(x, width - x, height - y);
  if (distance > 64) return null;
  if (distance === height - y) return "bottom";
  return distance === x ? "left" : "right";
}

function trackFrontPointer(handle, start, move, finish) {
  let active = null;
  handle.addEventListener("pointerdown", event => {
    if (active !== null || !event.isPrimary || event.button !== 0 || !start(event)) return;
    active = event.pointerId;
    handle.setPointerCapture(active);
    event.preventDefault();
  });
  handle.addEventListener("pointermove", event => {
    if (event.pointerId === active) move(event);
  });
  const stop = event => {
    if (event.pointerId !== active) return;
    active = null;
    finish(event.type === "pointerup");
  };
  for (const type of ["pointerup", "pointercancel", "lostpointercapture"]) {
    handle.addEventListener(type, stop);
  }
  return () => {
    if (active === null) return;
    const pointer = active;
    active = null;
    if (handle.hasPointerCapture(pointer)) handle.releasePointerCapture(pointer);
    finish(false);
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
  const adminLink = marker.hasAttribute("data-qm-admin")
    ? node("a", { class: "qm-admin-link", href: `${adminUrl}?request=${encodeURIComponent(id)}` }, text.viewInAdmin) : null;
  const dockGrip = node("span", { class: "qm-dock-grip", title: frontLayoutText.drag, "aria-hidden": "true" });
  const dockSelect = node("select", { "aria-label": frontLayoutText.dock },
    frontDocks.map(dock => node("option", { value: dock }, frontLayoutText[dock])));
  const dockControl = node("label", { class: "qm-dock-control" }, frontLayoutText.dock,
    node("span", { class: "qm-select" }, dockSelect));
  const resizer = node("div", {
    class: "qm-front-resizer", role: "separator", tabindex: "0", title: frontLayoutText.resizeHint,
    "aria-label": frontLayoutText.resize, "aria-description": frontLayoutText.resizeHint, "aria-controls": panelId,
  });
  const panel = node("section", { class: "qm-front-panel", id: panelId, hidden: "", "aria-labelledby": title },
    node("div", { class: "qm-heading" },
      node("div", { class: "qm-front-title" }, dockGrip, node("h2", { id: title }, text.title)),
      node("div", { class: "qm-panel-actions" }, dockControl, adminLink, close)), resizer, content);
  const root = node("div", { class: "np-qm np-qm-front", "data-np-ui": "standalone" }, panel, trigger);
  const compact = matchMedia("(max-width: 40rem)");
  const layout = loadFrontLayout();
  let activeDock = "bottom";
  let dockStart;
  let resizeStart;

  function rememberLayout() {
    try {
      localStorage.setItem(frontLayoutKey, JSON.stringify(layout));
    } catch {
      // 当前页面仍保留偏好。
    }
  }

  function bounds() {
    const bottom = activeDock === "bottom";
    const extent = bottom ? window.innerHeight : document.documentElement.clientWidth;
    const max = Math.max(1, Math.floor(extent * (bottom ? 0.88 : 0.82)));
    const min = Math.min(max, bottom ? 220 : 360);
    const axis = bottom ? "height" : "width";
    const size = Math.min(max, Math.max(min, Math.round(layout[axis] ?? extent * (bottom ? 0.62 : 0.42))));
    return { axis, min, max, size };
  }

  function applyLayout() {
    if (compact.matches && dockControl.contains(document.activeElement)) close.focus();
    activeDock = compact.matches ? "bottom" : layout.dock;
    root.dataset.qmDock = activeDock;
    dockGrip.hidden = dockControl.hidden = compact.matches;
    dockSelect.value = activeDock;
    const { axis, min, max, size } = bounds();
    panel.style.setProperty("--qm-drawer-size", `${size}px`);
    resizer.setAttribute("aria-orientation", axis === "height" ? "horizontal" : "vertical");
    resizer.setAttribute("aria-valuemin", min);
    resizer.setAttribute("aria-valuemax", max);
    resizer.setAttribute("aria-valuenow", size);
  }

  function dockAt(dock) {
    layout.dock = dock;
    applyLayout();
    rememberLayout();
  }

  function resizeTo(size) {
    const { axis, min, max } = bounds();
    layout[axis] = Math.round(Math.min(max, Math.max(min, size)));
    applyLayout();
  }

  dockSelect.addEventListener("change", () => dockAt(dockSelect.value));
  const cancelDock = trackFrontPointer(dockGrip, event => {
    dockStart = { x: event.clientX, y: event.clientY };
    return !compact.matches;
  }, event => {
    const moved = Math.hypot(event.clientX - dockStart.x, event.clientY - dockStart.y) >= 6;
    const dock = moved && frontDockAt(event.clientX, event.clientY);
    if (dock) root.dataset.qmDockTarget = dock;
    else delete root.dataset.qmDockTarget;
  }, commit => {
    const dock = root.dataset.qmDockTarget;
    delete root.dataset.qmDockTarget;
    if (commit && dock && !compact.matches) dockAt(dock);
  });

  const cancelResize = trackFrontPointer(resizer, event => {
    const { axis, size } = bounds();
    resizeStart = { dock: activeDock, axis, size, preferred: layout[axis], x: event.clientX, y: event.clientY };
    resizer.focus({ preventScroll: true });
    return true;
  }, event => {
    if (resizeStart.dock !== activeDock) return;
    const difference = activeDock === "bottom" ? resizeStart.y - event.clientY
      : activeDock === "right" ? resizeStart.x - event.clientX : event.clientX - resizeStart.x;
    resizeTo(resizeStart.size + difference);
  }, commit => {
    if (commit && resizeStart.dock === activeDock) rememberLayout();
    else {
      layout[resizeStart.axis] = resizeStart.preferred;
      applyLayout();
    }
  });

  resizer.addEventListener("keydown", event => {
    const { min, max, size } = bounds();
    const increase = activeDock === "bottom" ? "ArrowUp" : activeDock === "left" ? "ArrowRight" : "ArrowLeft";
    const decrease = activeDock === "bottom" ? "ArrowDown" : activeDock === "left" ? "ArrowLeft" : "ArrowRight";
    const step = event.shiftKey ? 96 : 24;
    const target = { Home: min, End: max, [increase]: size + step, [decrease]: size - step };
    if (!Object.hasOwn(target, event.key)) return;
    event.preventDefault();
    resizeTo(target[event.key]);
    rememberLayout();
  });

  root.addEventListener("keydown", event => {
    if (event.key === "Escape" && !panel.hidden) {
      event.stopPropagation();
      hide();
    }
  });
  marker.append(root);

  function hide() {
    cancelDock();
    cancelResize();
    delete root.dataset.qmDockTarget;
    window.removeEventListener("resize", applyLayout);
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
    applyLayout();
    window.addEventListener("resize", applyLayout);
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
