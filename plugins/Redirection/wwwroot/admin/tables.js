import { t, serverMessage, node, row, stack, button, input, select, check, field, heading, help, notice, statusHost, showError, bindForm, dialog, confirm, copyText, download, queryString, queryBody, groupOptions, moduleOptions, dateText, suggestions, value, number, checked } from "./shared.js";
import { newRule, ruleEditor, matchOptions, actionOptions } from "./rule-editor.js";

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
  const root = node("div", { class: "rd-stack" });
  const host = statusHost();
  const tableHost = node("div", { class: "np-dataview" });
  const tableArea = node("div");
  const selectedHost = node("div", { class: "rd-selection", "aria-live": "polite" });
  const top = node("div", { class: "np-toolbar" });
  const bottom = node("div", { class: "np-toolbar" });
  const addHost = node("section", { class: "rd-add" });
  const query = { page: 1, pageSize: 25, search: "", searchBy: groups ? "name" : "url", sort: logs ? "createdAt" : groups ? "name" : "id", descending: !groups, groupId: "", ruleId: "", enabled: "", code: "", groupBy: "", from: "", to: "" };
  const urlParams = new URLSearchParams(window.location.search);
  for (const key of ["groupId", "ruleId", "search", "searchBy"]) if (urlParams.has(key)) query[key] = urlParams.get(key);
  let result = { items: [], total: 0, page: 1, pageSize: query.pageSize };
  let selected = new Set(); let allMatching = false; let lastSelected = -1; let request; let revision = 0;
  let activeEdit = null; let writing = false; let loadFailed = false;
  const columns = rules ? [
    ["url", t("URL"), "url"], ["code", t("Code")], ["hits", t("Hits"), "hits"], ["lastAccess", t("Last access"), "lastAccess"],
    ["title", t("Title"), "title"], ["groupId", t("Group")], ["position", t("Position"), "position"], ["enabled", t("Status")], ["match", t("Match")], ["action", t("Action")], ["id", t("ID"), "id"],
  ] : groups ? [
    ["name", t("Name"), "name"], ["count", t("Redirects")], ["module", t("Module")], ["position", t("Position"), "position"], ["enabled", t("Status")], ["id", t("ID"), "id"],
  ] : [
    ["createdAt", t("Date"), "createdAt"], ["url", t("Source URL"), "url"], ...(kind === "redirect" ? [["target", t("Target URL")]] : []),
    ["agent", t("User agent"), "agent"], ["ip", t("IP"), "ip"], ["count", t("Count"), "count"], ["code", t("Code")],
    ["method", t("Method")], ["referrer", t("Referrer")], ["ruleId", t("Rule ID")], ["id", t("ID"), "id"],
  ];
  const primaryColumn = rules ? "url" : groups ? "name" : "url";
  const defaultColumns = rules ? ["url", "code", "hits", "lastAccess"] : groups ? ["name", "count", "module"] : ["createdAt", "url", ...(kind === "redirect" ? ["target"] : []), "agent", "ip"];
  let visible = new Set(defaultColumns);
  try {
    const stored = JSON.parse(localStorage.getItem(`netpress.redirection.columns.${page}`));
    if (Array.isArray(stored)) visible = new Set(stored.filter((name) => columns.some(([id]) => id === name)));
  } catch { /* 无存储访问时使用默认列。 */ }
  visible.add(primaryColumn);
  const screenOptions = node("details", { class: "rd-screen-options" }, node("summary", {}, t("Display options")));
  const columnOptions = node("div", { class: "rd-column-options" });
  for (const [id, label] of columns) columnOptions.append(check(`column-${id}`, label, visible.has(id), {
    disabled: id === primaryColumn,
    onChange: (event) => {
      if (event.target.checked) visible.add(id); else visible.delete(id);
      try { localStorage.setItem(`netpress.redirection.columns.${page}`, JSON.stringify([...visible])); } catch { /* 仅影响显示偏好。 */ }
      renderTable();
    },
  }));
  const pageSize = select("pageSize", query.pageSize, [10, 25, 50, 100, 200].map((size) => [size, String(size)]), {
    onChange: () => { query.pageSize = Number(pageSize.value); query.page = 1; void load(); },
  });
  screenOptions.append(columnOptions, field(t("Items per page"), pageSize));

  const searchByOptions = groups ? [["name", t("Name")]] : rules ? [["url", t("Source URL")], ["target", t("Target URL")], ["title", t("Title")]] : [["url", t("Source URL")], ["target", t("Target URL")], ["agent", t("User agent")], ["ip", t("IP")], ["referrer", t("Referrer")]];
  const searchBy = select("searchBy", query.searchBy, searchByOptions, { "aria-label": t("Search field") });
  const search = input("search", query.search, { type: "search", "aria-label": t("Search"), placeholder: t("Search") });
  const searchForm = node("form", { class: "np-search-box rd-search" }, searchBy, search, button(t("Search"), undefined, "", { type: "submit" }));
  searchForm.addEventListener("submit", (event) => { event.preventDefault(); query.search = search.value; query.searchBy = searchBy.value; query.page = 1; void load(); });
  const listHead = node("div", { class: "np-list-head rd-list-head" }, screenOptions, searchForm);
  const filters = node("details", { class: "rd-filters" }, node("summary", {}, t("Filters")));
  const filterForm = node("form", { class: "rd-filter-grid" });
  const filterControls = {};
  const addFilter = (name, label, control) => { filterControls[name] = control; filterForm.append(field(label, control)); };
  if (rules || logs) addFilter("groupId", t("Group"), select("groupId", query.groupId, groupOptions(app, true)));
  if (!logs) addFilter("enabled", t("Status"), select("enabled", "", [["", t("All statuses")], ["true", t("Enabled")], ["false", t("Disabled")]]));
  if (rules || logs) addFilter("code", t("HTTP code"), input("code", "", { type: "number", min: 100, max: 599, placeholder: t("Any code") }));
  if (logs) {
    addFilter("ruleId", t("Rule ID"), input("ruleId", query.ruleId, { type: "number", min: 1 }));
    addFilter("from", t("From"), input("from", "", { type: "datetime-local" }));
    addFilter("to", t("To"), input("to", "", { type: "datetime-local" }));
  }
  filterForm.append(row(button(t("Apply filters"), undefined, "", { type: "submit" }), button(t("Clear filters"), () => {
    for (const [name, control] of Object.entries(filterControls)) { control.value = ""; query[name] = ""; }
    query.search = ""; search.value = ""; query.page = 1; void load();
  })));
  filterForm.addEventListener("submit", (event) => {
    event.preventDefault(); if (!filterForm.reportValidity()) return;
    for (const [name, control] of Object.entries(filterControls)) query[name] = ["from", "to"].includes(name) && control.value ? new Date(control.value).toISOString() : control.value;
    query.page = 1; void load();
  });
  filters.append(filterForm);
  const grouping = logs ? select("groupBy", "", [["", t("No grouping")], ["url", t("Group by URL")], ["agent", t("Group by user agent")], ["ip", t("Group by IP")]], {
    "aria-label": t("Group logs"), onChange: (event) => { query.groupBy = event.target.value; if (query.groupBy) visible.add("count"); query.page = 1; void load(); },
  }) : null;
  const tools = row(filters, grouping);
  if (logs) tools.append(button(t("RSS feed"), () => void rssPanel(app, kind, host)));
  tableHost.append(listHead, tools, top, selectedHost, tableArea, bottom);
  root.append(host, tableHost);
  if (!logs && canEdit) { root.append(addHost); renderAdd(); }

  function renderAdd() {
    addHost.replaceChildren(heading(rules ? t("Add redirect") : t("Add group")));
    if (rules) addHost.append(ruleEditor(app, newRule(app, query.groupId ? { groupId: Number(query.groupId) } : {}), async () => {
      host.replaceChildren(notice(t("Redirect added."), "success")); renderAdd(); await load();
    }));
    else addHost.append(help(t("Groups organise redirects. NetPress groups run on this site; Apache and Nginx groups are intended for server exports.")), groupEditor(app, null, async () => {
      host.replaceChildren(notice(t("Group added."), "success")); await refreshGroupsAfterWrite(); renderAdd(); await load();
    }));
  }

  function chosenCount() { return allMatching ? result.total : selected.size; }
  function selectable() { return logs || canEdit || canExport; }
  function payload(action, ids) { return { action, ids: ids || [...selected], allMatching: ids ? false : allMatching, query: queryBody(query) }; }
  function renderSelection() {
    selectedHost.replaceChildren();
    if (!chosenCount()) return;
    selectedHost.append(node("span", {}, t("{0} selected", chosenCount())));
    if (logs && query.groupBy) selectedHost.append(help(allMatching ? t("All matching log groups are selected.") : t("The selected groups contain {0} requests. Actions apply to every request in these groups.", result.items.filter((item) => selected.has(item.id)).reduce((sum, item) => sum + item.count, 0))));
    if (!allMatching && selected.size === result.items.length && result.total > selected.size) selectedHost.append(button(t("Select all {0} matching items", result.total), () => { allMatching = true; renderSelection(); renderBars(); }));
    selectedHost.append(button(t("Clear selection"), () => { selected.clear(); allMatching = false; renderTable(); renderBars(); }));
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
    const checked = selected.size !== result.items.length;
    selected = new Set(checked ? result.items.map((item) => item.id) : []); allMatching = false; updateSelection();
  }
  function header() {
    const tr = node("tr");
    if (selectable()) tr.append(node("td", { class: "np-col-check" }, input("selectPage", "", { type: "checkbox", class: "", "data-rd-all": "", "aria-label": t("Select all items on this page"), onChange: selectAll })));
    for (const [id, label, sort] of columns.filter(([name]) => visible.has(name))) {
      const th = node("th", { scope: "col", class: sort ? "np-th-sortable" : "", "aria-sort": sort === query.sort ? query.descending ? "descending" : "ascending" : null });
      if (sort) th.append(node("button", { type: "button", class: `np-th-sort${sort === query.sort ? query.descending ? " is-desc" : " is-asc" : ""}`, onClick: () => { query.descending = sort === query.sort ? !query.descending : false; query.sort = sort; query.page = 1; void load(); } }, label, node("span", { class: "np-th-sort__ind", "aria-hidden": "true" })));
      else th.append(label);
      tr.append(th);
    }
    return tr;
  }
  function rowActions(actions) {
    return node("div", { class: "np-row-actions" }, actions.filter(Boolean).map((action) => node("span", {}, action)));
  }
  function actionLink(label, callback, danger = false) { return node("button", { type: "button", class: danger ? "is-danger" : "", onClick: callback }, label); }
  function renderTable() {
    activeEdit = null;
    const table = node("table", { class: "np-table rd-table" }, node("caption", { class: "np-sr" }, title), node("thead", {}, header()));
    const body = node("tbody");
    const count = columns.filter(([id]) => visible.has(id)).length + (selectable() ? 1 : 0);
    if (!result.items.length) body.append(node("tr", { class: "np-table__empty" }, node("td", { colSpan: count }, t("Nothing to display."))));
    result.items.forEach((item, index) => {
      const tr = node("tr", { class: item.enabled === false ? "is-dim" : "" });
      if (selectable()) tr.append(node("td", { class: "np-col-check" }, input(`select-${item.id}`, "", {
        type: "checkbox", class: "", "data-rd-row": item.id, "aria-label": t("Select {0}", item.name || item.url || item.id),
        onClick: (event) => {
          const on = event.target.checked;
          if (event.shiftKey && lastSelected >= 0) for (let i = Math.min(lastSelected, index); i <= Math.max(lastSelected, index); i++) {
            if (on) selected.add(result.items[i].id); else selected.delete(result.items[i].id);
          }
          else if (on) selected.add(item.id); else selected.delete(item.id);
          allMatching = false; lastSelected = index; updateSelection();
        },
      })));
      for (const [id] of columns.filter(([name]) => visible.has(name))) {
        const td = node("td", { class: id === primaryColumn ? "rd-primary-cell" : "" });
        if (rules && id === "url") {
          td.append(canEdit ? node("button", { type: "button", class: "rd-title-link np-cell-title", onClick: () => editRule(item, tr, count) }, item.url) : node("strong", {}, item.url),
            node("span", { class: "np-cell-sub rd-url" }, item.target || actionOptions().find(([value]) => value === item.action)?.[1] || item.action));
          if (item.title) td.append(node("span", { class: "np-cell-sub" }, item.title));
          td.append(rowActions([
            canEdit && actionLink(t("Edit"), () => editRule(item, tr, count)),
            canEdit && actionLink(item.enabled ? t("Disable") : t("Enable"), () => void runBulk(item.enabled ? "disable" : "enable", [item.id])),
            canEdit && actionLink(t("Duplicate"), () => void runBulk("duplicate", [item.id])),
            app.can("logs") && node("a", { href: `/admin/redirection/log?ruleId=${item.id}` }, t("View logs")),
            canEdit && actionLink(t("Delete"), () => requestBulk("delete", [item.id]), true),
          ]));
        } else if (groups && id === "name") {
          td.append(canEdit ? node("button", { type: "button", class: "rd-title-link np-cell-title", onClick: () => editGroup(item, tr, count) }, item.name) : node("strong", {}, item.name), rowActions([
            canEdit && actionLink(t("Edit"), () => editGroup(item, tr, count)),
            node("a", { href: `/admin/redirection?groupId=${item.id}` }, t("View redirects")),
            canEdit && actionLink(item.enabled ? t("Disable") : t("Enable"), () => void runBulk(item.enabled ? "disable" : "enable", [item.id])),
            canExport && actionLink(t("Export"), () => exportSelection("json", "view", { format: "json", sections: ["redirects"], ids: [], query: { groupId: item.id } })),
            canEdit && actionLink(t("Delete"), () => requestBulk("delete", [item.id]), true),
          ]));
        } else if (logs && id === "url") {
          td.append(node("button", { type: "button", class: "rd-title-link np-cell-title", onClick: () => logDetails(item) }, item.url || t("Empty value")), rowActions([
            actionLink(t("Details"), () => logDetails(item)),
            query.groupBy && actionLink(t("View requests"), () => drillDown(item)),
            kind === "404" && canEdit && actionLink(t("Add redirect"), () => redirectLogs([item.id])),
            kind === "404" && canEdit && actionLink(t("Ignore URL"), () => requestBulk("ignore", [item.id])),
            actionLink(t("Delete"), () => requestBulk("delete", [item.id]), true),
          ]));
        } else if (["lastAccess", "createdAt"].includes(id)) td.append(dateText(item[id], app.ctx.locale));
        else if (id === "groupId") td.append(app.data.groups.find((group) => group.id === item.groupId)?.name || String(item.groupId));
        else if (id === "module") td.append(moduleOptions().find(([id]) => id === item.module)?.[1] || String(item.module));
        else if (id === "enabled") td.append(node("span", { class: `np-badge${item.enabled ? " np-badge--success" : ""}` }, item.enabled ? t("Enabled") : t("Disabled")));
        else if (id === "match") td.append(matchOptions().find(([value]) => value === item.match)?.[1] || item.match);
        else if (id === "action") td.append(actionOptions().find(([value]) => value === item.action)?.[1] || item.action);
        else td.append(String(item[id] ?? "—"));
        tr.append(td);
      }
      body.append(tr);
    });
    table.append(body, node("tfoot", {}, header()));
    tableArea.replaceChildren(node("div", { class: "np-table-wrap" }, table));
    updateSelection();
  }
  function pager() {
    const pages = Math.max(1, Math.ceil(result.total / query.pageSize));
    const current = input("page", query.page, { type: "number", class: "np-input np-pager__current", min: 1, max: pages, "aria-label": t("Current page") });
    current.addEventListener("change", () => { query.page = Math.min(pages, Math.max(1, Number(current.value) || 1)); void load(); });
    const go = (label, symbol, page, disabled) => button(symbol, () => { query.page = page; void load(); }, "", { class: "np-pager__btn", disabled, "aria-label": label, "aria-disabled": String(disabled) });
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
      if (logs) actions.push(["delete", t("Delete")]);
      if (logs && kind === "404" && canEdit) actions.push(["redirect", t("Redirect selected URLs")], ["ignore", t("Ignore URL")]);
      if (canExport) actions.push(["export-csv", t("Export as CSV")], ["export-json", t("Export as JSON")], ["copy-csv", t("Copy CSV")], ["copy-json", t("Copy JSON")]);
      if (actions.length > 1) {
        const operation = select("bulkAction", "", actions, { "aria-label": t("Bulk action"), disabled: chosenCount() === 0 });
        bar.append(node("div", { class: "np-bulk" }, operation, button(t("Apply"), () => { if (operation.value) requestBulk(operation.value); }, "", { disabled: chosenCount() === 0 })));
      }
      bar.append(node("div", { class: "np-toolbar__end" }, pager()));
    }
  }
  function requestBulk(action, ids) {
    if (!ids && !chosenCount()) return;
    if (action.startsWith("export-") || action.startsWith("copy-")) {
      const [mode, format] = action.split("-"); void exportSelection(format, mode === "copy" ? "copy" : "download"); return;
    }
    if (["move", "redirect", "ignore"].includes(action)) { redirectLogs(ids, action); return; }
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
    if (writing) return;
    writing = true;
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
    } finally { writing = false; }
  }
  async function refreshGroupsAfterWrite() {
    try { await app.refreshGroups(); }
    catch (error) { if (!app.disposed) showError(host, error, refreshGroupsAfterWrite); }
  }
  function redirectLogs(ids, action = "redirect") {
    const errors = statusHost();
    const form = node("form", { class: "rd-stack" });
    const target = input("target", "", { required: action === "redirect", placeholder: t("Target URL") });
    form.append(help(action === "move" ? t("Choose the destination group for the selected redirects.") : action === "ignore" ? t("Create ignore rules for the selected URLs in this group. The log entries are kept.") : t("Create a redirect for each selected URL. The log entries are kept.")),
      field(t("Group"), select("groupId", app.data.groups.find((item) => item.module === 1 && item.enabled)?.id, groupOptions(app))));
    if (action === "redirect") form.append(field(t("Target URL"), suggestions(app, target)));
    form.append(errors, button(t("Apply"), undefined, "primary", { type: "submit" }));
    const panel = dialog(app, action === "move" ? t("Move to group") : action === "ignore" ? t("Ignore URL") : t("Add redirect"), form);
    bindForm(app, form, errors, async () => { await runBulk(action, ids, true, { groupId: number(form, "groupId"), target: target.value }); panel.close(); });
  }
  async function exportSelection(format, mode, customRequest) {
    const requestBody = customRequest || { format, sections: [section], ids: allMatching ? [] : [...selected], query: queryBody(query) };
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
  function clearEdit() { activeEdit?.remove(); activeEdit = null; }
  function editRule(item, tr, count) {
    clearEdit();
    const cell = node("td", { colSpan: count });
    activeEdit = node("tr", { class: "np-table__detail" }, cell); tr.after(activeEdit);
    cell.append(ruleEditor(app, item, async () => { host.replaceChildren(notice(t("Redirect saved."), "success")); await load(); }, clearEdit));
    cell.querySelector("input")?.focus();
  }
  function editGroup(item, tr, count) {
    clearEdit();
    const cell = node("td", { colSpan: count });
    activeEdit = node("tr", { class: "np-table__detail" }, cell); tr.after(activeEdit);
    cell.append(groupEditor(app, item, async () => { host.replaceChildren(notice(t("Group saved."), "success")); await refreshGroupsAfterWrite(); await load(); }, clearEdit));
    cell.querySelector("input")?.focus();
  }
  function drillDown(item) {
    query.searchBy = query.groupBy; query.search = item[query.groupBy] || ""; query.groupBy = ""; query.page = 1;
    search.value = query.search; searchBy.value = query.searchBy; grouping.value = ""; void load();
  }
  function logDetails(item) {
    const details = node("dl", { class: "rd-descriptions" });
    const labels = [[t("Date"), dateText(item.createdAt, app.ctx.locale)], [t("Source URL"), item.url], [t("Target URL"), item.target], [t("Code"), item.code], [t("Method"), item.method], [t("User agent"), item.agent], [t("Referrer"), item.referrer], [t("IP"), item.ip], [t("Rule ID"), item.ruleId], [t("Count"), item.count]];
    for (const [label, text] of labels) details.append(node("dt", {}, label), node("dd", {}, String(text ?? "—")));
    const headers = node("pre", { class: "rd-code" }, Object.entries(item.headers || {}).map(([name, value]) => `${name}: ${value}`).join("\n") || t("No captured headers."));
    const body = stack(details, heading(t("HTTP headers")), headers);
    const panel = dialog(app, t("Log details"), body);
    if (query.groupBy) body.append(button(t("View requests"), () => { panel.close(); drillDown(item); }));
    if (kind === "404" && canEdit) body.append(button(t("Add redirect"), () => { panel.close(); redirectLogs([item.id]); }, "primary"));
  }
  async function load() {
    const current = ++revision; request?.abort(); request = new AbortController();
    tableHost.setAttribute("aria-busy", "true");
    try {
      const data = await app.request(`${resource}?${queryString(query)}`, { signal: request.signal });
      if (app.disposed || current !== revision) return;
      if (query.page > 1 && !data.items.length) { query.page = Math.max(1, Math.ceil(data.total / query.pageSize)); await load(); return; }
      if (loadFailed) { host.replaceChildren(); loadFailed = false; }
      result = data; selected.clear(); allMatching = false; lastSelected = -1; renderTable();
    } catch (error) { if (!app.disposed && current === revision) { loadFailed = true; showError(host, error, load); } }
    finally { if (current === revision) tableHost.removeAttribute("aria-busy"); }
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

export async function rssPanel(app, kind, host) {
  try {
    const link = await app.request("/rss-link");
    if (app.disposed) return;
    const rss = new URL(link.url, window.location.origin); rss.searchParams.set("kind", kind);
    const copyHost = statusHost();
    const text = input("rss", rss.href, { readOnly: true, "aria-label": t("RSS feed URL") });
    dialog(app, t("RSS feed"), stack(help(t("Anyone with this private link can read these logs. Keep it private; rotating the token invalidates old links.")), text, copyHost,
      button(t("Copy feed URL"), () => void copyText(app, text.value, copyHost))));
  } catch (error) { if (!app.disposed) showError(host, error, () => void rssPanel(app, kind, host)); }
}
