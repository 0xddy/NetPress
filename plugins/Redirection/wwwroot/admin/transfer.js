import { t, serverMessage, node, row, stack, button, input, select, textarea, check, field, heading, help, card, notice, statusHost, showError, bindForm, copyText, download, groupOptions, moduleOptions, formatOptions, sectionOptions, availableSections } from "./shared.js";

export function importPage(app) {
  const root = node("div", { class: "rd-stack" });
  const form = node("form", { class: "rd-stack" });
  const errors = statusHost();
  const fileStatus = statusHost();
  fileStatus.classList.add("rd-import-file-status");
  const file = input("file", "", { class: "np-sr np-dropzone__input", type: "file", accept: ".json,.csv,.htaccess,.conf,.txt,_redirects" });
  const dropzone = node("div", { class: "np-dropzone rd-import-dropzone" },
    node("p", { class: "np-dropzone__title" }, t("Drop a file here")), file,
    node("label", { class: "np-btn", htmlFor: file.id }, t("Choose file")));
  const content = textarea("content", "", { rows: 10, class: "np-textarea rd-code", placeholder: t("Paste redirects or a Redirection export here"), required: true });
  const format = select("format", "json", formatOptions().filter(([id]) => id !== "nginx"));
  const group = select("groupId", 0, [[0, t("Use groups in file")], ...groupOptions(app)], { required: true });
  const duplicateMatch = select("duplicateMatch", "source", [["source", t("Source URL and regex (WordPress)")], ["definition", t("Full matching definition")]]);
  const duplicateMatchField = field(t("Match duplicates by"), duplicateMatch, t("Source matching updates the same URL and regex across groups. Full definition also compares the group, query settings and condition, preserving distinct conditional rules."));
  const duplicates = select("duplicates", "new", [["new", t("Create new redirects")], ["ignore", t("Ignore duplicates")], ["update", t("Update existing redirects")]]);
  const csvSection = select("csvSection", "redirects", sectionOptions().filter(([id]) => id !== "settings"));
  const csvField = field(t("CSV data type"), csvSection); csvField.hidden = true;
  const sections = sectionOptions().filter(([id]) => id !== "settings" || app.can("settings")).map(([id, label]) => check("sections", label, true, { value: id }));
  const sourceInfo = statusHost();
  const sectionFields = node("fieldset", { class: "np-fieldset rd-column-options" }, node("legend", {}, t("JSON sections")), sections);
  let previewRequest = null; let previewSignature = ""; let committed = false; let reading = 0; let pendingSource = false; let source = "";
  const previewHost = node("section", { class: "rd-stack" });
  const commitErrors = statusHost();
  const approval = check("reviewed", t("I reviewed the preview and warnings and want to import this data."), false, { required: true });
  const importButton = button(t("Import"), undefined, "primary", { type: "submit", disabled: true });
  const previewButton = button(t("Preview import"), undefined, "", { type: "submit", disabled: true });
  const clearFile = button(t("Clear file"), () => clearSource(file), "", { hidden: true });
  const clearPaste = button(t("Clear pasted content"), () => clearSource(content), "", { disabled: true });
  const commitForm = node("form", { class: "rd-stack", hidden: true }, previewHost, approval, commitErrors, importButton);
  const selectedSections = () => format.value === "json" ? sections.filter((item) => !item.hidden && item.control.checked).map((item) => item.control.value) : format.value === "csv" ? [csvSection.value] : ["redirects"];
  const currentRequest = () => ({
    format: format.value, content: content.value, groupId: group.disabled ? 0 : Number(group.value), duplicates: duplicates.value, duplicateMatch: duplicateMatch.value,
    sections: selectedSections(),
  });
  const canPreview = () => !pendingSource && Boolean(content.value.trim()) && selectedSections().length > 0 && (group.disabled || group.value !== "");
  const canImport = () => !pendingSource && !committed && previewRequest !== null && approval.control.checked && previewSignature === JSON.stringify(currentRequest());
  const syncSource = () => {
    previewButton.disabled = Boolean(form.dataset.busy) || !canPreview();
    clearFile.hidden = source !== "file";
    clearPaste.disabled = source !== "paste" || (!content.value && !pendingSource);
  };
  const syncGroups = (reset = false) => {
    const choices = [...(format.value === "json" ? [[0, t("Use groups in file")]] : []), ...groupOptions(app)];
    const fallback = format.value === "json" ? 0 : app.data.groups.find((item) => item.module === 1 && item.enabled)?.id ?? app.data.groups[0]?.id;
    const previous = reset ? fallback : group.value;
    group.replaceChildren(...choices.map(([id, label]) => node("option", { value: String(id) }, label)));
    group.value = String(choices.some(([id]) => String(id) === String(previous)) ? previous : fallback ?? "");
    group.disabled = !selectedSections().includes("redirects");
    group.required = !group.disabled;
  };
  const invalidate = () => {
    previewRequest = null; previewSignature = ""; committed = false; importButton.disabled = true; approval.control.checked = false;
    if (!commitForm.hidden) previewHost.replaceChildren(notice(t("The import source or options changed. Preview again before importing."), "warning"));
    commitForm.hidden = true; sectionFields.hidden = format.value !== "json"; csvField.hidden = format.value !== "csv";
    inspectSource(); syncGroups(); syncSource();
    duplicateMatchField.hidden = duplicates.value === "new";
  };
  /** 文件和粘贴共用一个来源版本；切换或清除后，旧的异步读取不能覆盖新内容。 */
  function clearSource(focusTarget) {
    reading++; pendingSource = false; source = ""; content.value = "";
    fileStatus.replaceChildren(); errors.replaceChildren(); commitErrors.replaceChildren(); previewHost.replaceChildren();
    invalidate(); focusTarget.focus();
  }
  const inferFormat = (name, text) => {
    if (/\.json$/i.test(name) || /^[\s\uFEFF]*[\[{]/.test(text)) return "json";
    if (/\.htaccess$/i.test(name) || /^\s*(Redirect|RewriteRule|RewriteEngine)\s/im.test(text)) return "apache";
    if (/(?:^|\/)\_redirects$/.test(name) || /^\s*\S+\s+\S+\s+[1-5]\d\d!?\s*$/m.test(text)) return "redirects";
    return "csv";
  };
  const inspectSource = () => {
    const text = content.value.trim();
    let counts = null;
    if (format.value === "json" && text) {
      try {
        const data = JSON.parse(text.replace(/^\uFEFF/, ""));
        if (data && !Array.isArray(data) && typeof data === "object") {
          counts = {};
          for (const [id] of sectionOptions()) {
            const entry = data[id === "errors_404" && !(id in data) ? "errors404" : id];
            if (entry !== undefined) counts[id] = Array.isArray(entry) ? entry.length : entry && typeof entry === "object" ? Object.keys(entry).length : 0;
          }
        }
      } catch { /* 解析错误由服务端预览统一解释；正在输入时不打断编辑。 */ }
    }
    for (const item of sections) {
      const id = item.control.value;
      item.hidden = !text || counts !== null && !(id in counts);
      item.control.disabled = item.hidden;
      const label = sectionOptions().find(([key]) => key === id)[1];
      item.querySelector(".np-check__text").textContent = counts && id in counts ? t("{0} ({1})", label, counts[id]) : label;
    }
    sourceInfo.replaceChildren();
    if (text) {
      const label = formatOptions().find(([id]) => id === format.value)?.[1] || format.value;
      sourceInfo.append(help(t("Detected format: {0}; source size: {1} bytes", label, new TextEncoder().encode(content.value).length)));
      if (counts !== null && !Object.keys(counts).length) sourceInfo.append(notice(t("This JSON does not contain Redirection data sections."), "warning"));
    }
  };
  const detectSource = (name = "") => {
    format.value = inferFormat(name, content.value);
    if (format.value === "csv") {
      const sample = csvSample(content.value);
      const headers = sample[0]?.map((value) => value.trim().toLowerCase().replaceAll(" ", "_")) || [];
      if (headers.includes("name") && (headers.includes("module_id") || headers.includes("module"))) csvSection.value = "groups";
      else if (headers.includes("url") && (headers.includes("created") || headers.includes("createdat"))) {
        const kind = sample[1]?.[headers.indexOf("kind")];
        csvSection.value = kind === "404" ? "errors_404" : "logs";
      } else csvSection.value = "redirects";
    }
    syncGroups(true);
  };
  const readFile = async (selectedFile) => {
    if (!selectedFile) return;
    const current = ++reading;
    file.value = "";
    pendingSource = true; source = "file"; content.value = ""; errors.replaceChildren();
    fileStatus.replaceChildren(notice(t("Reading {0}…", selectedFile.name))); invalidate();
    try {
      const text = await selectedFile.text();
      if (app.disposed || current !== reading) return;
      pendingSource = false; content.value = text; detectSource(selectedFile.name); invalidate();
      fileStatus.replaceChildren(notice(t("Loaded {0} ({1} bytes).", selectedFile.name, selectedFile.size), "success"));
    } catch (error) {
      if (app.disposed || current !== reading) return;
      pendingSource = false; syncSource();
      showError(fileStatus, error, () => { file.focus(); void readFile(selectedFile); });
      fileStatus.prepend(node("strong", {}, selectedFile.name));
    }
  };
  file.addEventListener("change", () => void readFile(file.files?.[0]));
  root.addEventListener("dragover", (event) => {
    if (!event.dataTransfer?.types.includes("Files")) return;
    event.preventDefault();
    dropzone.classList.add("is-over");
  });
  root.addEventListener("dragleave", (event) => {
    if (!root.contains(event.relatedTarget)) dropzone.classList.remove("is-over");
  });
  root.addEventListener("drop", (event) => {
    dropzone.classList.remove("is-over");
    const droppedFile = event.dataTransfer?.files[0];
    if (!droppedFile) return;
    event.preventDefault();
    void readFile(droppedFile);
  });
  form.addEventListener("input", (event) => {
    if (event.target === content) { reading++; pendingSource = false; source = content.value ? "paste" : ""; fileStatus.replaceChildren(); detectSource(); }
    invalidate();
  });
  form.addEventListener("change", invalidate);
  format.addEventListener("change", () => syncGroups(true));
  content.addEventListener("paste", () => { reading++; pendingSource = false; });
  approval.control.addEventListener("change", () => { importButton.disabled = Boolean(commitForm.dataset.busy) || !canImport(); });
  const paste = button(t("Paste from clipboard"), async () => {
    const current = ++reading;
    pendingSource = true; source = "paste"; fileStatus.replaceChildren(); invalidate();
    try {
      if (!navigator.clipboard?.readText) throw new Error(t("Paste into the text area with your keyboard."));
      const text = await navigator.clipboard.readText();
      if (app.disposed || current !== reading) return;
      pendingSource = false; content.value = text; source = text ? "paste" : ""; detectSource(); invalidate(); content.focus();
    } catch (error) { if (!app.disposed && current === reading) { pendingSource = false; syncSource(); showError(errors, error); } }
  });
  form.append(help(t("Import from a file or paste exported data. You can also drop a file onto this page.")),
    notice(t("CSV redirects use source URL and target URL, optionally followed by regex and HTTP code. Use JSON for complete data and settings.")),
    node("div", { class: "rd-transfer-sources" },
      card(t("Import file"), help(t("Supported formats: CSV, JSON, .htaccess and _redirects.")), dropzone, fileStatus, clearFile),
      card(t("Copy and paste"), field(t("Import content"), content), row(paste, clearPaste))),
    sourceInfo, heading(t("Import options")), node("div", { class: "rd-filter-grid rd-import-options" }, field(t("Format"), format), field(t("Destination group"), group), field(t("Duplicate handling"), duplicates), duplicateMatchField),
    sectionFields, csvField, errors, previewButton);
  bindForm(app, form, errors, async () => {
    const request = currentRequest();
    if (!request.sections.length) throw new Error(t("Select at least one section."));
    const signature = JSON.stringify(request);
    const report = await app.request("/import/preview", { method: "POST", body: request });
    if (app.disposed) return;
    if (JSON.stringify(currentRequest()) !== signature) { invalidate(); errors.replaceChildren(notice(t("The import source or options changed. Preview again before importing."), "warning")); return; }
    previewRequest = request; previewSignature = signature; committed = false;
    previewHost.replaceChildren(heading(t("Import preview")), importReport(report));
    commitErrors.replaceChildren(); commitForm.hidden = false; importButton.hidden = false; approval.hidden = false; approval.control.checked = false; importButton.disabled = true;
    commitForm.scrollIntoView({ behavior: "smooth", block: "nearest" });
  }, { canSubmit: canPreview });
  bindForm(app, commitForm, commitErrors, async () => {
    if (committed || !previewRequest || previewSignature !== JSON.stringify(currentRequest())) throw new Error(t("Preview the current data before importing."));
    const report = await app.request("/import", { method: "POST", body: previewRequest });
    if (app.disposed) return;
    committed = true; previewRequest = null; approval.hidden = true;
    previewHost.replaceChildren(heading(t("Import complete")), importReport(report));
    importButton.hidden = true; commitErrors.replaceChildren(notice(t("The import was committed successfully."), "success"));
    try { await app.refreshGroups(); if (!app.disposed) syncGroups(); }
    catch (error) { if (!app.disposed) showError(errors, error, async () => { try { await app.refreshGroups(); errors.replaceChildren(); } catch (next) { showError(errors, next); } }); }
  }, { canSubmit: canImport });
  root.append(form, commitForm); invalidate();
  return root;
}

/** 仅读取前两条 CSV 记录用于识别类型，完整解析和验证由服务端负责。 */
function csvSample(text) {
  const first = text.split(/\r?\n/, 1)[0];
  const separator = [",", ";", "|"].sort((a, b) => first.split(b).length - first.split(a).length)[0];
  const records = []; let cells = []; let cell = ""; let quoted = false;
  for (let i = 0; i < Math.min(text.length, 65536); i++) {
    const ch = text[i];
    if (ch === '"') { if (quoted && text[i + 1] === '"') { cell += ch; i++; } else quoted = !quoted; }
    else if (!quoted && (ch === separator || ch === "\r" || ch === "\n")) {
      cells.push(cell); cell = "";
      if (ch !== separator) { records.push(cells); cells = []; if (ch === "\r" && text[i + 1] === "\n") i++; if (records.length === 2) return records; }
    } else cell += ch;
  }
  if (cell || cells.length) records.push([...cells, cell]);
  return records;
}

function importReport(report) {
  const values = [[t("Created"), report.created], [t("Updated"), report.updated], [t("Skipped"), report.skipped],
    [t("Groups created"), report.groupsCreated], [t("Groups updated"), report.groupsUpdated], [t("Groups skipped"), report.groupsSkipped],
    [t("Redirect logs"), report.redirectLogs], [t("404 logs"), report.notFoundLogs], [t("Settings"), report.settings ? t("Yes") : t("No")]];
  const details = node("dl", { class: "rd-import-report" }, values.map(([label, count]) => node("div", {}, node("dt", {}, label), node("dd", {}, count ?? 0))));
  const root = stack(details, ...(report.warnings || []).map((warning) => notice(serverMessage(warning), "warning")), !report.warnings?.length ? help(t("No warnings were reported.")) : null);
  if (report.items?.length) {
    const labels = [t("Source URL"), t("Target URL"), t("Code"), t("Regex"), t("Group"), t("Result")];
    const results = { created: t("Created"), updated: t("Updated"), skipped: t("Skipped") };
    const body = node("tbody");
    for (const item of report.items) {
      const source = item.id ? node("a", { href: `/admin/redirection?ruleId=${encodeURIComponent(item.id)}` }, item.url) : item.url;
      const values = [source, item.target || "—", item.code, item.regex ? t("Yes") : t("No"), item.groupName || item.groupId || "—", results[item.result] || item.result];
      body.append(node("tr", {}, values.map((value, index) => node("td", { "data-np-column-label": labels[index] }, value))));
    }
    root.append(help(t("Showing up to 20 redirects from this import.")), node("div", { class: "np-table-wrap" }, node("table", { class: "np-table" },
      node("thead", {}, node("tr", {}, labels.map((label) => node("th", { scope: "col" }, label)))), body)));
  }
  return root;
}

export function exportPage(app) {
  const root = node("div", { class: "rd-stack" });
  const errors = statusHost();
  const form = node("form", { class: "rd-stack" });
  const sections = availableSections(app);
  const selected = new Set();
  const cards = node("div", { class: "rd-export-cards" });
  const controls = new Map();
  const format = select("format", "json", [["json", t("JSON (complete data)")]]);
  const scope = select("scope", "all", [["all", t("Everything")], ["module", t("Module")], ["group", t("Group")]]);
  const module = select("module", 1, moduleOptions());
  const group = select("groupId", "", groupOptions(app, true));
  const scopeField = field(t("Scope"), scope); const moduleField = field(t("Module"), module); const groupField = field(t("Group"), group);
  const enabled = select("enabled", "", [["", t("All statuses")], ["true", t("Enabled")], ["false", t("Disabled")]]);
  const previewHost = node("section", { class: "np-card rd-export-preview" });
  const previewBody = node("div", { class: "np-card__body rd-stack" }, help(t("No export selected."))); previewHost.append(previewBody);
  let lastFile = null; let lastSignature = ""; let downloading = false;
  let previewTimer; let previewRequest; let previewRevision = 0;
  const all = check("allSections", t("Select all"), false);
  const view = button(t("View preview"), undefined, "", { type: "submit", disabled: true });
  const downloadButton = button(t("Download"), () => void downloadExport(), "primary", { disabled: true });
  const descriptions = {
    redirects: t("Export redirect rules and their matching options."), logs: t("Export redirect activity logs."), errors_404: t("Export 404 request logs."),
    groups: t("Export groups and their module assignments."), settings: t("Export portable settings and site rules. Private tokens are excluded."),
  };
  const request = () => ({ format: format.value, sections: [...selected], ids: [], query: {
    groupId: group.disabled || group.value === "" ? null : Number(group.value), module: module.disabled ? null : Number(module.value),
    enabled: enabled.disabled || enabled.value === "" ? null : enabled.value === "true" } });
  const canExport = () => selected.size > 0 && (!selected.has("redirects") || scope.value !== "group" || group.value !== "");
  const syncFilters = () => {
    scopeField.hidden = !selected.has("redirects");
    moduleField.hidden = !selected.has("redirects") || scope.value !== "module"; module.disabled = moduleField.hidden;
    groupField.hidden = selected.has("redirects") ? scope.value !== "group" : !selected.has("logs") && !selected.has("errors_404");
    group.disabled = groupField.hidden; group.required = selected.has("redirects") && scope.value === "group";
    if (group.required && !group.value && app.data.groups.length) group.value = String(app.data.groups[0].id);
    enabled.disabled = !selected.has("redirects") && !selected.has("groups");
    view.disabled = Boolean(form.dataset.busy) || !canExport(); downloadButton.disabled = downloading || !canExport();
  };
  const invalidate = () => {
    lastFile = null; lastSignature = ""; clearTimeout(previewTimer); previewRequest?.abort(); previewRevision++;
    previewBody.replaceChildren(help(!selected.size ? t("No export selected.") : !canExport() ? t("Choose a group to export.") : t("Preparing export summary…")));
    previewHost.removeAttribute("aria-busy");
    if (canExport()) previewTimer = setTimeout(() => { void loadPreview(false).catch((error) => { if (!app.disposed) showError(errors, error, () => void loadPreview(false)); }); }, 350);
  };
  const renderPreview = (file, reveal) => {
    const summary = exportSummary(file.content, format.value);
    previewBody.replaceChildren(heading(t("Export preview")), node("strong", {}, file.fileName),
      help(t("Actual export size: {0} bytes; items: {1}", new TextEncoder().encode(file.content).length, summary)),
      ...(file.warnings || []).map((warning) => notice(serverMessage(warning), "warning")));
    if (reveal) {
      const copyHost = statusHost();
      previewBody.append(textarea("exportContent", file.content, { readOnly: true, rows: 16, class: "np-textarea rd-code", "aria-label": t("Export content") }),
        copyHost, button(t("Copy"), () => void copyText(app, file.content, copyHost)));
    } else previewBody.append(help(t("Choose View preview to inspect the export.")));
  };
  async function loadPreview(reveal) {
    clearTimeout(previewTimer);
    if (!canExport()) return;
    const payload = request(); const signature = JSON.stringify(payload);
    if (lastFile && lastSignature === signature) { renderPreview(lastFile, reveal); return; }
    const revision = ++previewRevision; previewRequest?.abort(); previewRequest = new AbortController();
    previewHost.setAttribute("aria-busy", "true");
    try {
      const file = await app.request("/export/preview", { method: "POST", body: payload, signal: previewRequest.signal });
      if (app.disposed || revision !== previewRevision || signature !== JSON.stringify(request())) return;
      lastFile = file; lastSignature = signature; errors.replaceChildren(); renderPreview(file, reveal);
    } catch (error) {
      if (!app.disposed && revision === previewRevision && error.name !== "AbortError") throw error;
    } finally { if (revision === previewRevision) previewHost.removeAttribute("aria-busy"); }
  }
  app.signal.addEventListener("abort", () => { clearTimeout(previewTimer); previewRequest?.abort(); previewRevision++; }, { once: true });
  const sync = () => {
    for (const [id, control] of controls) { control.checked = selected.has(id); control.closest(".np-card").classList.toggle("is-selected", control.checked); }
    all.control.checked = selected.size === sections.length; all.control.indeterminate = selected.size > 0 && selected.size < sections.length;
    all.control.setAttribute("aria-checked", all.control.indeterminate ? "mixed" : String(all.control.checked));
    const options = selected.size !== 1 || selected.has("settings") ? formatOptions().slice(0, 1) : selected.has("redirects") ? formatOptions() : formatOptions().slice(0, 2);
    const current = format.value;
    format.replaceChildren(...options.map(([id, label]) => node("option", { value: id }, label)));
    format.value = options.some(([id]) => id === current) ? current : "json";
    syncFilters(); invalidate();
  };
  for (const [id, label] of sections) {
    const include = check(`export-${id}`, t("Include in export"), false, { onChange: (event) => { if (event.target.checked) selected.add(id); else selected.delete(id); sync(); } });
    controls.set(id, include.control);
    cards.append(card(label, help(descriptions[id]), node("strong", {}, id === "redirects" ? t("5 formats") : id === "settings" ? t("1 format") : t("2 formats")), include));
  }
  all.control.addEventListener("change", () => { if (all.control.checked) sections.forEach(([id]) => selected.add(id)); else selected.clear(); sync(); });
  for (const control of [format, scope, module, group, enabled]) control.addEventListener("change", () => { syncFilters(); invalidate(); });
  form.append(help(t("Export redirects, logs, groups or settings. Multiple sections are combined into one JSON backup.")),
    notice(t("For more precise filtering or selected rows, export directly from the corresponding table.")), all, cards, heading(t("Export options")),
    node("div", { class: "rd-filter-grid" }, field(t("Format"), format), scopeField, moduleField, groupField, field(t("Status"), enabled)),
    errors, previewHost, row(view, downloadButton));
  bindForm(app, form, errors, async () => { await loadPreview(true); }, { canSubmit: canExport });
  async function downloadExport() {
    if (!canExport() || downloadButton.disabled) return;
    downloading = true; downloadButton.disabled = true; downloadButton.setAttribute("aria-busy", "true");
    const payload = request();
    try {
      const response = await app.request("/export", { method: "POST", body: payload, raw: true });
      const blob = await response.blob();
      if (app.disposed) return;
      const known = lastFile && lastSignature === JSON.stringify(payload) ? lastFile.fileName : null;
      const disposition = response.headers.get("Content-Disposition") || "";
      const encoded = disposition.match(/filename\*=UTF-8''([^;]+)/i)?.[1];
      let filename = known || disposition.match(/filename="?([^";]+)"?/i)?.[1] || `redirection.${payload.format}`;
      if (encoded) { try { filename = decodeURIComponent(encoded); } catch { /* 保留普通文件名。 */ } }
      download(app, blob, filename); errors.replaceChildren(notice(t("Export downloaded."), "success"));
    } catch (error) { if (!app.disposed) showError(errors, error, () => void downloadExport()); }
    finally { downloading = false; downloadButton.disabled = !canExport(); downloadButton.removeAttribute("aria-busy"); }
  }
  root.append(form); sync();
  return root;
}

/** 摘要来自实际预览文件，不将格式转换前的条目数冒充最终文件内容。 */
function exportSummary(content, format) {
  if (format === "json") {
    try { const data = JSON.parse(content); return sectionOptions().reduce((count, [id]) => count + (Array.isArray(data[id]) ? data[id].length : id === "settings" && data[id] ? 1 : 0), 0); }
    catch { return t("Unknown"); }
  }
  if (format === "csv") {
    let quoted = false; let rows = 0;
    for (let i = 0; i < content.length; i++) {
      if (content[i] === '"') { if (quoted && content[i + 1] === '"') i++; else quoted = !quoted; }
      else if (content[i] === "\n" && !quoted) rows++;
    }
    return Math.max(0, rows + (content.endsWith("\n") ? 0 : 1) - 1);
  }
  return Number(content.match(/^# Exported redirects: (\d+)$/m)?.[1] || 0);
}
