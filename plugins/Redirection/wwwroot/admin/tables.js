import { t, serverMessage, node, row, stack, button, input, select, check, field, heading, help, notice, statusHost, showError, bindForm, dialog, confirm, copyText, download, queryString, queryBody, groupOptions, moduleOptions, queryOptions, dateText, value, number, checked } from "./shared.js";
import { newRule, ruleEditor, matchOptions, actionOptions } from "./rule-editor.js";
import { redirectChecker } from "./support.js";

/** 规则、分组与两类日志共用原生列表布局；查询与排序始终由服务端执行。 */
export function tablePage(app, page) {
  const rules = page === "redirect";
  const groups = page === "groups";
  const logs = !rules && !groups;
  const kind = page === "404s" ? "404" : "redirect";
  const resource = rules ? "/rules" : groups ? "/groups" : `/logs/${kind}`;
  const section = rules ? "redirects" : groups ? "groups" : kind === "404" ? "errors_404" : "logs";
  const title = rules ? t("Redirects") : groups ? t("Groups") : kind === "404" ? t("404 logs") : t("Redirect logs");
  const canEdit = app.can("edit");
  const canExport = app.can("export");
  const canDeleteLogs = app.can("logs-delete");
  const root = node("div", { class: "rd-stack" });
  const host = statusHost();
  const tableHost = node("div", { class: "np-dataview" });
  const tableArea = node("div");
  const selectedHost = node("div", { class: "rd-selection", "aria-live": "polite" });
  const top = node("div", { class: "np-toolbar" });
  const bottom = node("div", { class: "np-toolbar" });
  const addHost = node("section", { class: "rd-add" });
  const defaults = { page: 1, pageSize: 25, search: "", searchBy: groups ? "name" : "url", searchExact: false, sort: logs ? "createdAt" : groups ? "name" : "id", descending: !groups,
    groupId: "", ruleId: "", enabled: "", regex: "", match: "", action: "", lastAccess: "", module: "", method: "", redirectBy: "", code: "", groupBy: "", from: "", to: "" };
  const pageSizes = [10, 25, 50, 100, 200];
  const storageKey = `netpress.redirection.${page}`;
  const route = window.location.pathname;
  const query = { ...defaults };
  readQuery();
  let result = { items: [], total: 0, page: 1, pageSize: query.pageSize };
  let selected = new Set(); let allMatching = false; let lastSelected = -1; let request; let revision = 0;
  let activeEdit = null; let activeEditId = null; let editReturnFocus = null; let writing = false; let loadFailed = false; let loading = true;
  let addGroupId = query.groupId ? Number(query.groupId) : null;
  const columns = rules ? [
    ["url", t("URL"), "url"], ["target", t("Target URL")], ["title", t("Title")], ["urlFlags", t("URL options")], ["query", t("Query parameters")],
    ["code", t("Code")], ["hits", t("Hits"), "hits"], ["lastAccess", t("Last access"), "lastAccess"],
    ["groupId", t("Group")], ["position", t("Position"), "position"], ["enabled", t("Status")], ["match", t("Match")], ["action", t("Action")], ["id", t("ID"), "id"],
  ] : groups ? [
    ["name", t("Name"), "name"], ["count", t("Redirects")], ["module", t("Module")], ["position", t("Position"), "position"], ["enabled", t("Status")], ["id", t("ID"), "id"],
  ] : [
    ["createdAt", t("Date"), "createdAt"], ["url", t("Source URL"), "url"], ...(kind === "redirect" ? [["target", t("Target URL")]] : []),
    ["agent", t("User agent"), "agent"], ["ip", t("IP"), "ip"], ["count", t("Count"), "count"], ["code", t("Code")],
    ["method", t("Method")], ["domain", t("Domain")], ...(kind === "redirect" ? [["redirectBy", t("Redirect by")]] : []),
    ["referrer", t("Referrer")], ["ruleId", t("Rule ID")], ["id", t("ID"), "id"],
  ];
  const normalPrimaryColumn = groups ? "name" : "url";
  const primaryColumn = () => logs && query.groupBy ? query.groupBy : normalPrimaryColumn;
  const inlineColumns = new Set(rules ? ["target", "title", "urlFlags", "query"] : []);
  const defaultColumns = rules ? ["url", "target", "title", "code", "hits", "lastAccess"] : groups ? ["name", "count", "module"] : ["createdAt", "url", ...(kind === "redirect" ? ["target"] : []), "agent", "ip"];
  const compactColumns = rules ? ["url", "target", "hits", "lastAccess"] : groups ? ["name"] : ["createdAt", "url"];
  let visible = new Set(defaultColumns);
  try {
    const stored = JSON.parse(localStorage.getItem(`netpress.redirection.columns.${page}`));
    if (Array.isArray(stored)) {
      visible = new Set(stored.filter((name) => columns.some(([id]) => id === name)));
      // 旧版始终显示内嵌目标与标题；迁移时保留实际显示效果，再由新开关管理。
      if (rules && localStorage.getItem(`${storageKey}.columnsVersion`) !== "2") {
        visible.add("target"); visible.add("title");
        localStorage.setItem(`netpress.redirection.columns.${page}`, JSON.stringify([...visible]));
        localStorage.setItem(`${storageKey}.columnsVersion`, "2");
      }
    }
  } catch { /* 无存储访问时使用默认列。 */ }
  visible.add(normalPrimaryColumn);
  const shownColumns = () => logs && query.groupBy
    ? [columns.find(([id]) => id === query.groupBy), columns.find(([id]) => id === "count")]
    : columns.filter(([id]) => visible.has(id) && !inlineColumns.has(id));
  const screenOptions = node("details", { class: "rd-screen-options" }, node("summary", {}, t("Display options")));
  const columnOptions = node("div", { class: "rd-column-options" });
  const displayPreset = select("displayPreset", "standard", [["standard", t("Standard display")], ["compact", t("Compact display")], ["all", t("Display all")], ["custom", t("Custom display")]], {
    "aria-label": t("Display preset"), onChange: () => {
      if (displayPreset.value === "custom") return;
      visible = new Set(displayPreset.value === "all" ? columns.map(([id]) => id) : displayPreset.value === "compact" ? compactColumns : defaultColumns);
      saveColumns(); syncDisplay(); renderTable();
    },
  });
  for (const [id, label] of columns) columnOptions.append(check(`column-${id}`, label, visible.has(id), {
    disabled: id === normalPrimaryColumn,
    onChange: (event) => {
      if (event.target.checked) visible.add(id); else visible.delete(id);
      saveColumns(); syncDisplay(); renderTable();
    },
  }));
  const pageSize = select("pageSize", query.pageSize, pageSizes.map((size) => [size, String(size)]), {
    onChange: () => {
      query.pageSize = Number(pageSize.value);
      try { localStorage.setItem(`${storageKey}.pageSize`, String(query.pageSize)); } catch { /* 无存储权限时仍可使用当前设置。 */ }
      changeQuery({ page: 1 });
    },
  });
  screenOptions.append(field(t("Display preset"), displayPreset), columnOptions, field(t("Items per page"), pageSize));

  const searchByOptions = groups ? [["name", t("Name")]] : rules ? [["url", t("Source URL")], ["target", t("Target URL")], ["title", t("Title")]]
    : [["url", t("Source URL")], ["url-exact", t("Exact source URL")], ...(kind === "redirect" ? [["target", t("Target URL")], ["redirectBy", t("Redirect by")]] : []), ["agent", t("User agent")], ["ip", t("IP")], ["referrer", t("Referrer")], ["domain", t("Domain")]];
  const searchBy = select("searchBy", query.searchBy, searchByOptions, { class: "np-select np-select--sm", "aria-label": t("Search field") });
  const search = input("search", query.search, { type: "search", "aria-label": t("Search"), placeholder: t("Search") });
  const searchMode = help(t("Showing an exact match. Submit a new search to change the search mode."));
  const searchForm = node("form", { class: "np-search-box rd-search" }, searchBy, search, button(t("Search"), undefined, "", { type: "submit" }));
  searchForm.addEventListener("submit", (event) => {
    event.preventDefault();
    changeQuery({ search: search.value, searchBy: searchBy.value === "url-exact" ? "url" : searchBy.value, searchExact: searchBy.value === "url-exact", page: 1 });
  });
  const listHead = node("div", { class: "np-list-head rd-list-head" }, screenOptions, searchForm);
  const filters = node("details", { class: "rd-filters" }, node("summary", {}, t("Filters")));
  const filterForm = node("form", { class: "rd-filter-grid" });
  const filterControls = {};
  const addFilter = (name, label, control) => { filterControls[name] = control; filterForm.append(field(label, control)); };
  if (rules || logs) addFilter("groupId", t("Group"), select("groupId", query.groupId, groupOptions(app, true)));
  if (!logs) addFilter("enabled", t("Status"), select("enabled", "", [["", t("All statuses")], ["true", t("Enabled")], ["false", t("Disabled")]]));
  if (rules || logs) addFilter("code", t("HTTP code"), input("code", "", { type: "number", min: 100, max: 599, placeholder: t("Any code") }));
  if (rules) {
    addFilter("regex", t("URL match"), select("regex", "", [["", t("All URL matches")], ["true", t("Regular expression")], ["false", t("Plain URL")]]));
    addFilter("match", t("Match type"), select("match", "", [["", t("All match types")], ...matchOptions()]));
    addFilter("action", t("Action type"), select("action", "", [["", t("All actions")], ...actionOptions()]));
    addFilter("lastAccess", t("Last accessed"), select("lastAccess", "", [["", t("Any access time")], ["never", t("Never accessed")], ["month", t("Not accessed in the last month")], ["year", t("Not accessed in the last year")]]));
    addFilter("ruleId", t("Rule ID"), input("ruleId", query.ruleId, { type: "number", min: 1 }));
  }
  if (groups) addFilter("module", t("Module"), select("module", "", [["", t("All modules")], ...moduleOptions()]));
  if (logs) {
    addFilter("method", t("Method"), select("method", "", [["", t("All methods")], ...["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"].map((method) => [method, method])]));
    if (kind === "redirect") addFilter("redirectBy", t("Redirect by"), select("redirectBy", "", [["", t("All sources")], ["redirection", t("Redirection")], ["netpress", t("NetPress")], ["other", t("Other sources")]]));
    addFilter("ruleId", t("Rule ID"), input("ruleId", query.ruleId, { type: "number", min: 1 }));
    addFilter("from", t("From"), input("from", "", { type: "datetime-local" }));
    addFilter("to", t("To"), input("to", "", { type: "datetime-local" }));
  }
  filterForm.append(row(button(t("Apply filters"), undefined, "", { type: "submit" }), button(t("Clear filters"), () => {
    for (const [name, control] of Object.entries(filterControls)) { control.value = ""; query[name] = ""; }
    changeQuery({ search: "", searchExact: false, page: 1 });
  })));
  filterForm.addEventListener("submit", (event) => {
    event.preventDefault(); if (!filterForm.reportValidity()) return;
    for (const [name, control] of Object.entries(filterControls)) query[name] = ["from", "to"].includes(name) && control.value ? new Date(control.value).toISOString() : control.value;
    changeQuery({ page: 1 });
  });
  filters.append(filterForm);
  const grouping = logs ? select("groupBy", query.groupBy, [["", t("No grouping")], ["url", t("Group by URL")], ["agent", t("Group by user agent")], ["ip", t("Group by IP")]], {
    "aria-label": t("Group logs"), onChange: (event) => changeQuery({ groupBy: event.target.value, sort: event.target.value ? "count" : "createdAt", descending: true, page: 1 }),
  }) : null;
  const tools = row(filters, grouping);
  if (logs) tools.append(button(t("RSS feed"), () => void rssPanel(app, kind, host)));
  if (!logs && canEdit) tools.prepend(button(rules ? t("Add redirect") : t("Add group"), () => {
    addHost.scrollIntoView({ block: "start", behavior: "smooth" }); addHost.querySelector("input")?.focus({ preventScroll: true });
  }, "primary"));
  tableHost.append(listHead, searchMode, tools, top, selectedHost, tableArea, bottom);
  root.append(host, tableHost);
  if (!logs && canEdit) { root.append(addHost); renderAdd(); }
  syncControls();
  // 同页历史由宿主的应用导航入口接管，避免增强导航再次替换整个挂载点。
  window.addEventListener("np:app-popstate", (event) => {
    if (app.disposed || !root.isConnected || window.location.pathname !== route || event.detail?.state?.npRedirectionRoute !== route) return;
    event.preventDefault();
    readQuery(); syncControls(); void load("none");
  }, { signal: app.signal });

  /** 查询仅写入本模块拥有的参数；保留宿主历史状态及其他查询参数。 */
  function readQuery() {
    Object.assign(query, defaults);
    try {
      const stored = Number(localStorage.getItem(`${storageKey}.pageSize`));
      if (pageSizes.includes(stored)) query.pageSize = stored;
    } catch { /* 无存储访问时使用默认页大小。 */ }
    const params = new URLSearchParams(window.location.search);
    for (const key of Object.keys(defaults)) if (params.has(key)) query[key] = params.get(key);
    query.page = Math.max(1, Math.min(1000000, Math.trunc(Number(query.page)) || 1));
    query.pageSize = pageSizes.includes(Number(query.pageSize)) ? Number(query.pageSize) : defaults.pageSize;
    for (const key of ["searchExact", "descending"]) query[key] = query[key] === true || query[key] === "true";
    if (!logs || !["", "url", "agent", "ip"].includes(query.groupBy)) query.groupBy = "";
  }
  function syncUrl(mode) {
    if (mode === "none") return;
    const url = new URL(window.location.href);
    for (const key of Object.keys(defaults)) {
      url.searchParams.delete(key);
      if (key === "pageSize" || (query[key] !== "" && String(query[key]) !== String(defaults[key]))) url.searchParams.set(key, String(query[key]));
    }
    const state = { ...history.state, npRedirectionRoute: route };
    if (url.href !== window.location.href) history[mode === "push" ? "pushState" : "replaceState"](state, "", url);
    else if (history.state?.npRedirectionRoute !== route) history.replaceState(state, "", url);
  }
  function changeQuery(values) { Object.assign(query, values); syncControls(); void load("push"); }
  function syncControls() {
    pageSize.value = String(query.pageSize);
    search.value = query.search;
    searchBy.value = query.searchExact && query.searchBy === "url" && logs ? "url-exact" : query.searchBy;
    searchMode.hidden = !query.searchExact;
    for (const [key, control] of Object.entries(filterControls)) {
      const date = ["from", "to"].includes(key) && query[key] ? new Date(query[key]) : null;
      control.value = date && !Number.isNaN(date.getTime()) ? new Date(date.getTime() - date.getTimezoneOffset() * 60000).toISOString().slice(0, 16) : String(query[key] ?? "");
    }
    if (Object.keys(filterControls).some((key) => query[key] !== "")) filters.open = true;
    if (grouping) grouping.value = query.groupBy;
    syncDisplay();
  }
  function saveColumns() {
    visible.add(normalPrimaryColumn);
    try {
      localStorage.setItem(`netpress.redirection.columns.${page}`, JSON.stringify([...visible]));
      if (rules) localStorage.setItem(`${storageKey}.columnsVersion`, "2");
    } catch { /* 仅影响显示偏好。 */ }
  }
  function syncDisplay() {
    const same = (items) => visible.size === items.length && items.every((id) => visible.has(id));
    displayPreset.value = same(defaultColumns) ? "standard" : same(compactColumns) ? "compact" : same(columns.map(([id]) => id)) ? "all" : "custom";
    displayPreset.disabled = Boolean(query.groupBy);
    columnOptions.hidden = Boolean(query.groupBy);
    for (const control of columnOptions.querySelectorAll("input")) control.checked = visible.has(control.name.slice("column-".length));
  }

  function renderAdd() {
    addHost.replaceChildren(heading(rules ? t("Add redirect") : t("Add group")));
    if (rules) addHost.append(ruleEditor(app, newRule(app, addGroupId && app.data.groups.some(group => group.id === addGroupId) ? { groupId: addGroupId } : {}), async (saved) => {
      addGroupId = saved.groupId;
      host.replaceChildren(notice(t("Redirect added."), "success")); renderAdd(); await load();
    }));
    else addHost.append(help(t("Groups organise redirects. NetPress groups run on this site; Apache and Nginx groups are intended for server exports.")), groupEditor(app, null, async () => {
      host.replaceChildren(notice(t("Group added."), "success")); await refreshGroupsAfterWrite(); renderAdd(); await load();
    }));
  }

  function chosenCount() { return allMatching ? result.total : selected.size; }
  function selectable() { return logs ? canDeleteLogs || canExport || kind === "404" && canEdit : canEdit || canExport; }
  function payload(action, ids) { return { action, ids: ids || [...selected], allMatching: ids ? false : allMatching, query: queryBody(query) }; }
  function renderSelection() {
    selectedHost.replaceChildren();
    if (!chosenCount()) return;
    selectedHost.append(node("span", {}, t("{0} selected", chosenCount())));
    if (logs && query.groupBy) selectedHost.append(help(allMatching ? t("All matching log groups are selected.") : t("The selected groups contain {0} requests.", result.items.filter((item) => selected.has(item.id)).reduce((sum, item) => sum + item.count, 0))));
    if (!allMatching && selected.size === result.items.length && result.total > selected.size) selectedHost.append(button(t("Select all {0} matching items", result.total), () => { allMatching = true; renderSelection(); renderBars(); }));
    selectedHost.append(button(t("Clear selection"), () => { selected.clear(); allMatching = false; updateSelection(); }));
  }
  function updateSelection() {
    for (const control of tableArea.querySelectorAll("[data-rd-row]")) {
      const on = selected.has(Number(control.dataset.rdRow)); control.checked = on;
      control.closest("tr")?.classList.toggle("is-selected", on);
    }
    for (const control of tableArea.querySelectorAll("[data-rd-all]")) {
      control.checked = result.items.length > 0 && selected.size === result.items.length;
      control.indeterminate = selected.size > 0 && selected.size < result.items.length;
      control.setAttribute("aria-checked", control.indeterminate ? "mixed" : String(control.checked));
    }
    renderSelection(); renderBars();
  }
  function selectAll() {
    if (loading || loadFailed || writing) return;
    const checked = selected.size !== result.items.length;
    selected = new Set(checked ? result.items.map((item) => item.id) : []); allMatching = false; updateSelection();
  }
  function header() {
    const tr = node("tr");
    if (selectable()) tr.append(node("td", { class: "np-col-check" }, input("selectPage", "", { type: "checkbox", class: "", "data-rd-all": "", disabled: loading || loadFailed || writing, "aria-label": t("Select all items on this page"), onChange: selectAll })));
    for (const [id, label, sort] of shownColumns()) {
      const th = node("th", { scope: "col", "data-np-col": id !== primaryColumn() ? id : null, class: sort ? "np-th-sortable" : "", "aria-sort": sort === query.sort ? query.descending ? "descending" : "ascending" : null });
      if (sort) th.append(node("button", { type: "button", class: `np-th-sort${sort === query.sort ? query.descending ? " is-desc" : " is-asc" : ""}`, onClick: () => changeQuery({ descending: sort === query.sort ? !query.descending : false, sort, page: 1 }) }, label, node("span", { class: "np-th-sort__ind", "aria-hidden": "true" })));
      else th.append(label);
      tr.append(th);
    }
    return tr;
  }
  function rowActions(actions) {
    return node("div", { class: "np-row-actions" }, actions.filter(Boolean).map((action) => node("span", {}, action)));
  }
  function actionLink(label, callback, danger = false, attrs = {}) { return node("button", { type: "button", class: danger ? "is-danger" : "", onClick: callback, ...attrs }, label); }
  /** 仅为可实际访问的地址创建链接，不把正则或动态替换片段当成 URL。 */
  function visitLink(label, address, origin = window.location.origin) {
    const href = safeUrl(address, origin);
    return href ? node("a", { href, target: "_blank", rel: "noopener noreferrer" }, label) : null;
  }
  function safeUrl(address, origin = window.location.origin) {
    if (typeof address !== "string" || !address.trim() || /[\u0000-\u0020\\{}]|\$[0-9&`'+_]|%(?:userid|userlogin)%|\[(?:userid|userlogin|unixtime|upper|lower|dashes|underscores|md5)\]/i.test(address)) return null;
    try {
      const base = new URL(origin || window.location.origin);
      const url = new URL(address, `${base.origin}/`);
      return ["http:", "https:"].includes(url.protocol) && !url.username && !url.password ? url.href : null;
    } catch { return null; }
  }
  function sourceUrl(item) {
    if (item.regex) return null;
    let origin = window.location.origin;
    if (item.match === "server") {
      if (item.condition?.regex || !item.condition?.value?.trim()) return null;
      const server = item.condition.value.trim();
      origin = safeUrl(/^[a-z][a-z0-9+.-]*:\/\//i.test(server) ? server : `${window.location.protocol}//${server}`);
    }
    return origin ? safeUrl(item.url, origin) : null;
  }
  function sourceLabel(source) { return ({ redirection: t("Redirection"), netpress: t("NetPress") })[source] || source || t("Unknown"); }
  function ipLink(ip) {
    return ip ? node("a", { href: `https://redirect.li/ip/?ip=${encodeURIComponent(ip)}`, target: "_blank", rel: "noopener noreferrer", referrerPolicy: "no-referrer", title: t("View IP information on redirect.li") }, ip) : node("span", {}, t("Empty value"));
  }
  function canRedirectLog(item) {
    if (query.groupBy === "ip") return Boolean(item.ip?.trim()) && typeof item.ipAnonymized === "boolean";
    if (query.groupBy === "agent") return Boolean(item.agent?.trim());
    return Boolean(item.url);
  }
  function logActions(item) {
    const canCreate = canRedirectLog(item);
    const unavailable = query.groupBy === "ip" ? t("A recorded IP address with known precision is required. Check this entry before creating a rule.") : t("A non-empty value is required to create a rule.");
    return rowActions([
      actionLink(t("Details"), () => logDetails(item)),
      (!query.groupBy || query.groupBy === "agent") && item.agent?.trim() && actionLink(t("Agent Info"), () => agentInfo(app, item.agent)),
      (query.groupBy || kind === "404") && actionLink(query.groupBy ? t("View requests") : t("Show all requests for this URL"), () => drillDown(item)),
      !query.groupBy && kind === "redirect" && item.ruleId > 0 && app.can("view") && node("a", { href: `/admin/redirection?ruleId=${item.ruleId}` }, t("View redirect")),
      !query.groupBy && visitLink(t("Open source URL"), item.url, item.domain || window.location.origin),
      !query.groupBy && visitLink(t("Open target URL"), item.target, item.domain || window.location.origin),
      kind === "404" && canEdit && actionLink(t("Add redirect"), () => redirectLogs([item.id]), false, { disabled: !canCreate, title: !canCreate ? unavailable : null }),
      kind === "404" && canEdit && query.groupBy === "ip" && actionLink(t("Block IP"), () => requestBulk("block", [item.id]), true, { disabled: !canCreate, title: !canCreate ? unavailable : null }),
      kind === "404" && canEdit && ["", "url"].includes(query.groupBy) && actionLink(t("Ignore URL"), () => requestBulk("ignore", [item.id])),
      canDeleteLogs && actionLink(t("Delete"), () => requestBulk("delete", [item.id]), true),
    ]);
  }
  function renderTable() {
    const focused = activeEdit?.contains(document.activeElement) ? document.activeElement : null;
    const expanded = new Set([...tableArea.querySelectorAll('tr[data-rd-id]:has([data-np-row-toggle][aria-expanded="true"])')].map((item) => item.dataset.rdId));
    // 列设置仅重建列表，复用正在编辑的整段 DOM，避免丢失草稿与字段状态。
    const edit = activeEdit;
    edit?.remove();
    const table = node("table", { class: "np-table rd-table" }, node("caption", { class: "np-sr" }, title), node("thead", {}, header()));
    const body = node("tbody");
    const shown = shownColumns();
    const count = shown.length + (selectable() ? 1 : 0);
    if (!result.items.length) body.append(node("tr", { class: "np-table__empty" }, node("td", { colSpan: count }, t("Nothing to display."))));
    result.items.forEach((item, index) => {
      const tr = node("tr", { class: item.enabled === false ? "is-dim" : "", "data-rd-id": item.id });
      if (selectable()) tr.append(node("td", { class: "np-col-check" }, input(`select-${item.id}`, "", {
        type: "checkbox", class: "", "data-rd-row": item.id, disabled: loading || loadFailed || writing, "aria-label": t("Select {0}", item.name || item[primaryColumn()] || item.id),
        onClick: (event) => {
          if (loading || loadFailed || writing) return;
          const on = event.target.checked;
          if (event.shiftKey && lastSelected >= 0) for (let i = Math.min(lastSelected, index); i <= Math.max(lastSelected, index); i++) {
            if (on) selected.add(result.items[i].id); else selected.delete(result.items[i].id);
          }
          else if (on) selected.add(item.id); else selected.delete(item.id);
          allMatching = false; lastSelected = index; updateSelection();
        },
      })));
      for (const [id, label] of shown) {
        const primary = id === primaryColumn();
        const td = node("td", { class: primary ? "rd-primary-cell" : "", "data-np-col-primary": primary ? "" : null,
          "data-np-col": primary ? null : id, "data-np-column-label": primary ? null : label });
        if (rules && id === "url") {
          td.append(canEdit ? node("button", { type: "button", class: "rd-title-link np-cell-title", "data-rd-edit": "", onClick: () => editRule(item, tr, count) }, item.url) : node("strong", {}, item.url));
          if (visible.has("target")) td.append(node("span", { class: "np-cell-sub rd-url" }, item.target || actionOptions().find(([value]) => value === item.action)?.[1] || item.action));
          if (visible.has("title") && item.title) td.append(node("span", { class: "np-cell-sub rd-rule-title" }, item.title));
          if (visible.has("urlFlags")) td.append(row(...[
            item.regex ? t("Regular expression") : t("Plain URL"),
            item.ignoreCase ? t("Ignore case") : t("Case sensitive"),
            ...(!item.regex ? [item.ignoreSlash ? t("Ignore trailing slash") : t("Match trailing slash")] : []),
          ].map(label => node("span", { class: "np-badge" }, label))));
          if (visible.has("query") && !item.regex) td.append(node("span", { class: "np-cell-sub rd-query-mode" }, queryOptions().find(([value]) => value === item.query)?.[1] || item.query));
          td.append(rowActions([
            canEdit && actionLink(t("Edit"), () => editRule(item, tr, count)),
            canEdit && actionLink(item.enabled ? t("Disable") : t("Enable"), () => void runBulk(item.enabled ? "disable" : "enable", [item.id])),
            canEdit && actionLink(t("Duplicate"), () => void runBulk("duplicate", [item.id])),
            item.enabled && !item.regex && item.action === "url" && ["url", "server"].includes(item.match) && sourceUrl(item) && app.can("view")
              && actionLink(t("Check redirect"), () => dialog(app, t("Check redirect"), redirectChecker(app, { url: sourceUrl(item), expectedCode: item.code, expectedTarget: item.target, expectedRuleId: item.id }))),
            !item.regex && visitLink(t("Open source URL"), sourceUrl(item)),
            ["url", "pass"].includes(item.action) && visitLink(t("Open target URL"), item.target),
            app.can("logs") && node("a", { href: `/admin/redirection/log?ruleId=${item.id}` }, t("View logs")),
            canEdit && actionLink(t("Delete"), () => requestBulk("delete", [item.id]), true),
          ]));
        } else if (groups && id === "name") {
          td.append(canEdit ? node("button", { type: "button", class: "rd-title-link np-cell-title", "data-rd-edit": "", onClick: () => editGroup(item, tr, count) }, item.name) : node("strong", {}, item.name), rowActions([
            canEdit && actionLink(t("Edit"), () => editGroup(item, tr, count)),
            node("a", { href: `/admin/redirection?groupId=${item.id}` }, t("View redirects")),
            canEdit && actionLink(item.enabled ? t("Disable") : t("Enable"), () => void runBulk(item.enabled ? "disable" : "enable", [item.id])),
            canExport && actionLink(t("Export"), () => exportSelection("json", "view", { format: "json", sections: ["redirects"], ids: [], query: { groupId: item.id } })),
            canEdit && actionLink(t("Delete"), () => requestBulk("delete", [item.id]), true),
          ]));
        } else if (logs && primary) {
          td.append(id === "ip" ? ipLink(item.ip) : node("button", { type: "button", class: "rd-title-link np-cell-title", onClick: () => logDetails(item) }, item[id] || t("Empty value")), logActions(item));
        } else if (["lastAccess", "createdAt"].includes(id)) td.append(dateText(item[id], app.ctx.locale));
        else if (id === "groupId") td.append(groupOptions(app).find(([id]) => id === item.groupId)?.[1] || String(item.groupId));
        else if (id === "module") td.append(moduleOptions().find(([id]) => id === item.module)?.[1] || String(item.module));
        else if (id === "enabled") td.append(node("span", { class: `np-badge${item.enabled ? " np-badge--success" : ""}` }, item.enabled ? t("Enabled") : t("Disabled")));
        else if (id === "match") td.append(matchOptions().find(([value]) => value === item.match)?.[1] || item.match);
        else if (id === "action") td.append(actionOptions().find(([value]) => value === item.action)?.[1] || item.action);
        else if (id === "redirectBy") td.append(sourceLabel(item.redirectBy));
        else if (logs && id === "ip") {
          td.append(ipLink(item.ip));
          if (item.ip && !query.groupBy) td.append(rowActions([actionLink(t("Filter by IP"), () => changeQuery({ searchBy: "ip", search: item.ip, searchExact: true, groupBy: "", page: 1, sort: "createdAt", descending: true }))]));
        }
        else td.append(String(item[id] ?? "—"));
        if (primary) td.append(node("button", { type: "button", class: "rd-row-toggle", "data-np-row-toggle": "", "aria-expanded": String(expanded.has(String(item.id))),
          "aria-label": t("Show or hide details for {0}", item.name || item[id] || item.id) }, node("span", { "aria-hidden": "true" }, "▾")));
        tr.append(td);
      }
      body.append(tr);
      if (edit && activeEditId === item.id) { edit.firstElementChild.colSpan = count; body.append(edit); }
    });
    table.append(body, node("tfoot", {}, header()));
    tableArea.replaceChildren(node("div", { class: "np-table-wrap" }, table));
    if (edit && !edit.isConnected) { activeEdit = null; activeEditId = null; editReturnFocus = null; }
    if (focused?.isConnected) focused.focus({ preventScroll: true });
    updateSelection();
  }
  function pager() {
    const pages = Math.max(1, Math.ceil(result.total / query.pageSize));
    const current = input("page", query.page, { type: "number", class: "np-input np-pager__current", min: 1, max: pages, "aria-label": t("Current page") });
    current.addEventListener("change", () => changeQuery({ page: Math.min(pages, Math.max(1, Math.trunc(Number(current.value)) || 1)) }));
    const go = (label, symbol, page, disabled) => button(symbol, () => changeQuery({ page }), "", { class: "np-pager__btn", disabled, "aria-label": label, "aria-disabled": String(disabled) });
    return node("div", { class: `np-pager${pages === 1 ? " np-pager--one" : ""}` }, node("span", { class: "np-pager__total" }, t("{0} items", result.total)),
      node("div", { class: "np-pager__nav" }, go(t("First page"), "«", 1, query.page === 1), go(t("Previous page"), "‹", query.page - 1, query.page === 1),
        node("label", { class: "np-pager__input" }, current, t("of {0}", pages)), go(t("Next page"), "›", query.page + 1, query.page >= pages), go(t("Last page"), "»", pages, query.page >= pages)));
  }
  function renderBars() {
    for (const bar of [top, bottom]) {
      bar.replaceChildren();
      const actions = [["", t("Bulk actions")]];
      if (canEdit && !logs) actions.push(["delete", t("Delete")], ["enable", t("Enable")], ["disable", t("Disable")]);
      if (canEdit && rules) actions.push(["reset", t("Reset hits")], ["move", t("Move to group")], ["duplicate", t("Duplicate")]);
      if (logs && canDeleteLogs) actions.push(["delete", t("Delete")]);
      if (logs && kind === "404" && canEdit) {
        if (query.groupBy !== "agent") actions.push(["redirect", query.groupBy === "ip" ? t("Redirect selected IPs") : t("Redirect selected URLs")]);
        if (query.groupBy === "ip") actions.push(["block", t("Block IP")]);
        else if (!query.groupBy || query.groupBy === "url") actions.push(["ignore", t("Ignore URL")]);
      }
      if (canExport) actions.push(["export-csv", t("Export as CSV")], ["export-json", t("Export as JSON")], ["copy-csv", t("Copy CSV")], ["copy-json", t("Copy JSON")]);
      if (actions.length > 1) {
        const disabled = chosenCount() === 0 || loading || loadFailed || writing;
        const operation = select("bulkAction", "", actions, { "aria-label": t("Bulk action"), disabled });
        bar.append(node("div", { class: "np-bulk" }, operation, button(t("Apply"), () => { if (operation.value) requestBulk(operation.value); }, "", { disabled })));
      }
      bar.append(node("div", { class: "np-toolbar__end" }, pager()));
    }
  }
  function requestBulk(action, ids) {
    if (loading || loadFailed || writing) return;
    if (logs && action === "delete" && !canDeleteLogs) return;
    if (!ids && !chosenCount()) return;
    if (action.startsWith("export-") || action.startsWith("copy-")) {
      const [mode, format] = action.split("-"); void exportSelection(format, mode === "copy" ? "copy" : "download"); return;
    }
    if (["move", "redirect", "ignore", "block"].includes(action)) { redirectLogs(ids, action); return; }
    if (["delete", "reset", "ignore"].includes(action) || allMatching) {
      const description = groups && action === "delete" ? t("Delete {0} groups and every redirect in them? Historical logs will be kept.", ids?.length || chosenCount())
        : action === "delete" ? t("Permanently delete {0} selected items?", ids?.length || chosenCount())
          : action === "ignore" ? t("Create ignore rules for {0} selected URLs?", ids?.length || chosenCount())
            : action === "reset" ? t("Reset hit statistics for {0} selected redirects?", ids?.length || chosenCount())
              : t("Apply this action to all {0} matching items?", chosenCount());
      confirm(app, t("Confirm bulk action"), description, () => runBulk(action, ids, true));
    } else void runBulk(action, ids);
  }
  async function runBulk(action, ids, propagate = false, extra = {}) {
    if (writing || loading || loadFailed) return;
    writing = true;
    tableArea.inert = true; renderBars();
    try {
      const report = await app.request(`${resource}/bulk`, { method: "POST", body: { ...payload(action, ids), ...extra } });
      if (app.disposed) return;
      host.replaceChildren(notice(t("Updated {0} items.", report.affected), "success"));
      selected.clear(); allMatching = false;
      if (groups) await refreshGroupsAfterWrite();
      await load();
    } catch (error) {
      if (propagate) throw error;
      if (!app.disposed) showError(host, error, () => requestBulk(action, ids));
    } finally { writing = false; tableArea.inert = loading || loadFailed; renderBars(); }
  }
  async function refreshGroupsAfterWrite() {
    try { await app.refreshGroups(); }
    catch (error) { if (!app.disposed) showError(host, error, refreshGroupsAfterWrite); }
  }
  function redirectLogs(ids, action = "redirect") {
    if (loading || loadFailed || writing) return;
    // 弹窗保留打开时的筛选与选择，浏览器历史变化不能扩大创建或清理日志的范围。
    const selection = payload(action, ids);
    if (action === "move") {
      const errors = statusHost();
      const form = node("form", { class: "rd-stack" }, help(t("Choose the destination group for the selected redirects.")),
        field(t("Group"), select("groupId", app.data.groups[0]?.id, groupOptions(app))), errors,
        button(t("Apply"), undefined, "primary", { type: "submit" }));
      const panel = dialog(app, t("Move to group"), form);
      bindForm(app, form, errors, async () => { await runBulk(action, ids, true, { ...selection, groupId: number(form, "groupId") }); panel.close(); });
      return;
    }
    const ip = logs && query.groupBy === "ip";
    const agent = logs && query.groupBy === "agent";
    const selectedRows = ids ? result.items.filter((item) => ids.includes(item.id)) : allMatching ? null : result.items.filter((item) => selected.has(item.id));
    const invalid = logs && selectedRows?.some((item) => !canRedirectLog(item));
    const urls = [...new Set((selectedRows || []).map(item => item.url))];
    const singleSource = !ip && !agent && selectedRows && urls.length === 1;
    const template = newRule(app, {
      url: ip || agent ? "^/.*$" : singleSource ? urls[0] : "",
      match: ip ? "ip" : agent ? "agent" : "url",
      ...(ip || agent ? { regex: true, condition: { name: "", value: [...new Set((selectedRows || []).map(item => ip ? item.ip + (item.ipAnonymized === true ? item.ip.includes(":") ? "/64" : "/24" : "") : item.agent))].join("\n"), regex: false } } : {}),
      ...(action === "block" ? { action: "error", code: 403 } : action === "ignore" ? { action: "nothing", excludeLogs: true } : {}),
    });
    const footer = stack(help(ip || agent ? t("A separate condition rule will be created for each selected value, matching every URL.")
      : singleSource ? t("You can edit the source and all rule options before creating this redirect.")
        : t("The same rule options will be applied to every selected source URL.")));
    if (allMatching && !ids) footer.append(help(t("This action applies to all {0} matching items.", result.total)));
    if (invalid) footer.append(notice(ip ? t("A recorded IP address with known precision is required. Check this entry before creating a rule.") : t("A non-empty value is required to create a rule."), "warning"));
    if (ip) footer.append(notice(t("Anonymized IP entries create rules for an entire IPv4 /24 or IPv6 /64 network. These rules affect all visitors in that network, on every URL."), "warning"),
      check("confirmIpScope", t("I understand the scope of these IP rules."), false, { required: true }));
    if (canDeleteLogs) footer.append(check("deleteLogs", t("Delete selected log entries after creating the rules")),
      help(t("Only the selected requests or groups within the current filters will be deleted. Other requests for the same URL are kept. If rule creation fails, the logs are kept.")));
    else footer.append(help(t("The log entries will be kept.")));
    const lockedFields = [
      ...(ip || agent ? ["url", "regex", "match", "condition.name", "condition.value", "condition.regex"] : []),
      ...(action === "block" ? ["action", "code"] : action === "ignore" ? ["action", "excludeLogs"] : []),
    ];
    let panel;
    const form = ruleEditor(app, template, () => panel.close(), () => panel.close(), {
      saveLabel: action === "block" ? t("Block IP") : action === "ignore" ? t("Ignore URL") : t("Add redirect"),
      requireSource: Boolean(singleSource),
      ...(!ip && !agent && !singleSource ? { sourceValues: urls } : {}),
      lockedFields, footer, canSubmit: () => !invalid,
      save: (rule, form) => runBulk(action, ids, true, { ...selection, rule, deleteLogs: canDeleteLogs && checked(form, "deleteLogs") }),
    });
    panel = dialog(app, action === "ignore" ? t("Ignore URL") : action === "block" ? t("Block IP") : t("Add redirect"), form);
  }
  async function exportSelection(format, mode, customRequest) {
    const requestBody = customRequest || { format, sections: [section], ids: allMatching ? [] : [...selected], query: queryBody(query), columns: logs && !query.groupBy ? shownColumns().map(([id]) => id) : [] };
    try {
      if (mode === "download") {
        const response = await app.request("/export", { method: "POST", body: requestBody, raw: true });
        const blob = await response.blob();
        if (!app.disposed) download(app, blob, `redirection-${section}.${format}`);
        return;
      }
      const file = await app.request("/export/preview", { method: "POST", body: requestBody });
      if (app.disposed) return;
      const copyStatus = statusHost();
      const text = node("textarea", { class: "np-textarea rd-code", readOnly: true, rows: 14, value: file.content, "aria-label": t("Export content") });
      dialog(app, file.fileName, stack(...(file.warnings || []).map((warning) => notice(serverMessage(warning), "warning")), text, copyStatus,
        row(button(t("Copy"), () => void copyText(app, file.content, copyStatus)), button(t("Download"), () => download(app, new Blob([file.content], { type: file.contentType }), file.fileName)))));
      if (mode === "copy") await copyText(app, file.content, copyStatus);
    } catch (error) { if (!app.disposed) showError(host, error, () => void exportSelection(format, mode, requestBody)); }
  }
  function clearEdit(restoreFocus = true) {
    const id = activeEditId;
    const previous = editReturnFocus;
    activeEdit?.remove(); activeEdit = null; activeEditId = null; editReturnFocus = null;
    if (restoreFocus) {
      const target = previous?.isConnected ? previous : tableArea.querySelector(`tr[data-rd-id="${id}"] [data-rd-edit]`);
      target?.focus({ preventScroll: true });
    }
  }
  function editRule(item, tr, count) {
    clearEdit(false);
    activeEditId = item.id; editReturnFocus = document.activeElement;
    tr.querySelector("[data-np-row-toggle]")?.setAttribute("aria-expanded", "true");
    const cell = node("td", { colSpan: count });
    activeEdit = node("tr", { class: "np-table__detail" }, cell); tr.after(activeEdit);
    cell.append(ruleEditor(app, item, async () => { host.replaceChildren(notice(t("Redirect saved."), "success")); await load(); }, clearEdit));
    cell.querySelector("input")?.focus();
  }
  function editGroup(item, tr, count) {
    clearEdit(false);
    activeEditId = item.id; editReturnFocus = document.activeElement;
    tr.querySelector("[data-np-row-toggle]")?.setAttribute("aria-expanded", "true");
    const cell = node("td", { colSpan: count });
    activeEdit = node("tr", { class: "np-table__detail" }, cell); tr.after(activeEdit);
    cell.append(groupEditor(app, item, async () => { host.replaceChildren(notice(t("Group saved."), "success")); await refreshGroupsAfterWrite(); await load(); }, clearEdit));
    cell.querySelector("input")?.focus();
  }
  function drillDown(item) {
    const key = query.groupBy || "url";
    changeQuery({ searchBy: key, search: item[key] || "", searchExact: true, groupBy: "", page: 1, sort: "createdAt", descending: true });
  }
  function logDetails(item) {
    const details = node("dl", { class: "rd-descriptions" });
    const labels = query.groupBy ? [[columns.find(([id]) => id === query.groupBy)[1], item[query.groupBy] || t("Empty value")], [t("Count"), item.count]]
      : [[t("Date"), dateText(item.createdAt, app.ctx.locale)], [t("Domain"), item.domain], [t("Source URL"), item.url], [t("Target URL"), item.target],
        ...(kind === "redirect" ? [[t("Redirect by"), sourceLabel(item.redirectBy)]] : []), [t("Code"), item.code], [t("Method"), item.method], [t("User agent"), item.agent], [t("Referrer"), item.referrer], [t("IP"), item.ip], [t("Rule ID"), item.ruleId], [t("Count"), item.count]];
    for (const [label, text] of labels) details.append(node("dt", {}, label), node("dd", {}, String(text ?? "—")));
    const headers = node("pre", { class: "rd-code" }, Object.entries(item.headers || {}).map(([name, value]) => `${name}: ${value}`).join("\n") || t("No captured headers."));
    const body = query.groupBy ? stack(details) : stack(details, heading(t("HTTP headers")), headers);
    const panel = dialog(app, t("Log details"), body);
    if ((!query.groupBy || query.groupBy === "agent") && item.agent?.trim()) body.append(button(t("Agent Info"), () => { panel.close(); agentInfo(app, item.agent); }));
    if (query.groupBy || kind === "404") body.append(button(t("View requests"), () => { panel.close(); drillDown(item); }));
    if (kind === "404" && canEdit && canRedirectLog(item)) body.append(button(t("Add redirect"), () => { panel.close(); redirectLogs([item.id]); }, "primary"));
  }
  async function load(historyMode = "replace") {
    syncUrl(historyMode);
    const current = ++revision; request?.abort(); request = new AbortController();
    loading = true; selected.clear(); allMatching = false; lastSelected = -1; clearEdit(false);
    tableArea.inert = true; updateSelection();
    tableHost.setAttribute("aria-busy", "true");
    try {
      const data = await app.request(`${resource}?${queryString(query)}`, { signal: request.signal });
      if (app.disposed || current !== revision) return;
      if (query.page > 1 && !data.items.length) { query.page = Math.max(1, Math.ceil(data.total / query.pageSize)); await load("replace"); return; }
      if (loadFailed) { host.replaceChildren(); loadFailed = false; }
      result = data; loading = false; tableArea.inert = writing; renderTable();
    } catch (error) { if (!app.disposed && current === revision) { loadFailed = true; showError(host, error, load); } }
    finally { if (current === revision) { loading = false; tableArea.inert = loadFailed || writing; renderBars(); tableHost.removeAttribute("aria-busy"); } }
  }
  tableArea.append(notice(t("Loading…")));
  void load();
  return root;
}

function groupEditor(app, group, onSaved, onCancel) {
  const original = group || { id: 0, version: 0, name: "", module: 1, enabled: true, position: 0 };
  const form = node("form", { class: "rd-stack rd-group-form" });
  const errors = statusHost();
  form.append(errors, field(t("Name"), input("name", original.name, { required: true, maxLength: 200 })),
    field(t("Module"), select("module", original.module, moduleOptions())),
    field(t("Position"), input("position", original.position, { type: "number", min: 0, step: 1 })), check("enabled", t("Enabled"), original.enabled),
    row(button(group ? t("Save group") : t("Add group"), undefined, "primary", { type: "submit" }), onCancel ? button(t("Cancel"), onCancel) : null));
  bindForm(app, form, errors, async () => {
    const saved = await app.request(group ? `/groups/${group.id}` : "/groups", { method: group ? "PUT" : "POST", body: { ...original, name: value(form, "name"), module: number(form, "module"), position: number(form, "position"), enabled: checked(form, "enabled") } });
    if (!app.disposed) await onSaved(saved);
  });
  return form;
}

/** 外部解析只在用户看过发送说明并点击加载后执行；关闭弹窗即取消请求。 */
function agentInfo(app, agent) {
  let pending;
  const output = statusHost();
  const load = button(t("Load agent information"), async () => {
    pending?.abort(); pending = new AbortController(); load.disabled = true;
    output.replaceChildren(notice(t("Loading…")));
    try {
      const response = await fetch(`https://api.redirect.li/v1/useragent/${encodeURIComponent(agent)}`, {
        method: "GET", credentials: "omit", referrerPolicy: "no-referrer", signal: AbortSignal.any([app.signal, pending.signal]),
      });
      if (!response.ok) throw new Error(t("Agent information could not be loaded (HTTP {0}).", response.status));
      const data = await response.json();
      if (app.disposed || !output.isConnected) return;
      const text = item => typeof item === "string" ? item.slice(0, 1000) : "";
      const version = item => [text(item?.name), text(item?.version)].filter(Boolean).join(" ");
      const values = [[t("Device type"), text(data?.device?.type)], [t("Device"), [text(data?.device?.vendor), text(data?.device?.name)].filter(Boolean).join(" ")],
        [t("Operating system"), version(data?.os)], [t("Browser"), version(data?.browser)], [t("Engine"), version(data?.engine)]].filter(([, value]) => value);
      if (!values.length) output.replaceChildren(notice(t("This user agent could not be identified.")));
      else output.replaceChildren(node("dl", { class: "rd-descriptions" }, values.map(([label, value]) => [node("dt", {}, label), node("dd", {}, value)])));
    } catch (error) {
      if (!app.disposed && output.isConnected && !pending.signal.aborted) showError(output, error);
    } finally { if (load.isConnected) load.disabled = false; }
  });
  dialog(app, t("Agent Info"), stack(help(t("Loading this information sends the user agent below to api.redirect.li.")),
    node("pre", { class: "rd-code" }, agent), load, output), { onClose: () => pending?.abort() });
}

export async function rssPanel(app, kind, host) {
  try {
    const link = await app.request("/rss-link");
    if (app.disposed) return;
    const rss = new URL(link.url, window.location.origin);
    rss.searchParams.delete("kind");
    const copyHost = statusHost();
    const text = input("rss", rss.href, { readOnly: true, "aria-label": t("RSS feed URL") });
    const type = select("rssKind", "rules", [["rules", t("Rule activity")], ["redirect", t("Redirect events")], ["404", t("404 events")]], {
      onChange: () => {
        rss.searchParams.delete("kind");
        if (type.value !== "rules") rss.searchParams.set("kind", type.value);
        text.value = rss.href; copyHost.replaceChildren();
      },
    });
    dialog(app, t("RSS feed"), stack(help(t("Anyone with this private link can read the selected feed. Keep it private; rotating the token invalidates old links.")),
      field(t("Feed type"), type), help(t("Rule activity lists enabled native rules and their last access. Event feeds list individual redirect or 404 requests.")), text, copyHost,
      button(t("Copy feed URL"), () => void copyText(app, text.value, copyHost))));
  } catch (error) { if (!app.disposed) showError(host, error, () => void rssPanel(app, kind, host)); }
}
