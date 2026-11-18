import { t, serverMessage, node, row, stack, button, input, select, textarea, check, field, heading, help, card, notice, statusHost, showError, bindForm, copyText, download, groupOptions, formatOptions, sectionOptions, availableSections } from "./shared.js";

export function importPage(app) {
  const root = node("div", { class: "rd-stack" });
  const form = node("form", { class: "rd-stack" });
  const errors = statusHost();
  const fileStatus = statusHost();
  const file = input("file", "", { type: "file", accept: ".json,.csv,.htaccess,.conf,.txt,_redirects", "aria-label": t("Import file") });
  const content = textarea("content", "", { rows: 10, class: "np-textarea rd-code", placeholder: t("Paste redirects or a Redirection export here"), required: true });
  const format = select("format", "json", formatOptions().filter(([id]) => id !== "nginx"));
  const group = select("groupId", 0, [[0, t("Use groups in file")], ...groupOptions(app)], { required: true });
  const duplicates = select("duplicates", "new", [["new", t("Create new redirects")], ["ignore", t("Ignore duplicates")], ["update", t("Update existing redirects")]]);
  const csvSection = select("csvSection", "redirects", sectionOptions().filter(([id]) => id !== "settings"));
  const csvField = field(t("CSV data type"), csvSection); csvField.hidden = true;
  const sections = sectionOptions().filter(([id]) => id !== "settings" || app.can("settings")).map(([id, label]) => check("sections", label, true, { value: id }));
  const sectionFields = node("fieldset", { class: "np-fieldset rd-column-options" }, node("legend", {}, t("JSON sections")), sections);
  let previewRequest = null; let previewSignature = ""; let committed = false; let reading = 0; let pendingSource = false; let source = "";
  const previewHost = node("section", { class: "rd-stack" });
  const commitErrors = statusHost();
  const approval = check("reviewed", t("I reviewed the preview and warnings and want to import this data."), false, { required: true });
  const importButton = button(t("Import"), undefined, "primary", { type: "submit", disabled: true });
  const previewButton = button(t("Preview import"), undefined, "", { type: "submit", disabled: true });
  const clearFile = button(t("Clear file"), () => clearSource(), "", { disabled: true });
  const clearPaste = button(t("Clear pasted content"), () => clearSource(), "", { disabled: true });
  const commitForm = node("form", { class: "rd-stack", hidden: true }, previewHost, approval, commitErrors, importButton);
  const selectedSections = () => format.value === "json" ? sections.filter((item) => item.control.checked).map((item) => item.control.value) : format.value === "csv" ? [csvSection.value] : ["redirects"];
  const currentRequest = () => ({
    format: format.value, content: content.value, groupId: group.disabled ? 0 : Number(group.value), duplicates: duplicates.value,
    sections: selectedSections(),
  });
  const canPreview = () => !pendingSource && Boolean(content.value.trim()) && selectedSections().length > 0 && (group.disabled || group.value !== "");
  const canImport = () => !pendingSource && !committed && previewRequest !== null && approval.control.checked && previewSignature === JSON.stringify(currentRequest());
  const syncSource = () => {
    previewButton.disabled = Boolean(form.dataset.busy) || !canPreview();
    clearFile.disabled = source !== "file";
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
    syncGroups(); syncSource();
  };
  /** 文件和粘贴共用一个来源版本；切换或清除后，旧的异步读取不能覆盖新内容。 */
  function clearSource() {
    reading++; pendingSource = false; source = ""; file.value = ""; content.value = "";
    fileStatus.replaceChildren(); errors.replaceChildren(); commitErrors.replaceChildren(); previewHost.replaceChildren();
    invalidate(); content.focus();
  }
  const inferFormat = (name, text) => {
    if (/\.json$/i.test(name) || /^[\s\uFEFF]*[\[{]/.test(text)) return "json";
    if (/\.htaccess$/i.test(name) || /^\s*(Redirect|RewriteRule|RewriteEngine)\s/im.test(text)) return "apache";
    if (/(?:^|\/)\_redirects$/.test(name) || /^\s*\S+\s+\S+\s+[1-5]\d\d!?\s*$/m.test(text)) return "redirects";
    return "csv";
  };
  const readFile = async (selectedFile) => {
    if (!selectedFile) return;
    const current = ++reading;
    pendingSource = true; source = "file"; content.value = ""; errors.replaceChildren();
    fileStatus.replaceChildren(notice(t("Reading file…"))); invalidate();
    try {
      const text = await selectedFile.text();
      if (app.disposed || current !== reading) return;
      pendingSource = false; content.value = text; format.value = inferFormat(selectedFile.name, text); syncGroups(true); invalidate();
      fileStatus.replaceChildren(notice(t("Loaded {0} ({1} bytes).", selectedFile.name, selectedFile.size), "success"));
    } catch (error) { if (!app.disposed && current === reading) { pendingSource = false; syncSource(); showError(fileStatus, error, () => void readFile(selectedFile)); } }
  };
  file.addEventListener("change", () => { if (file.files?.[0]) void readFile(file.files[0]); else clearSource(); });
  root.addEventListener("dragover", (event) => { if (event.dataTransfer?.types.includes("Files")) { event.preventDefault(); root.classList.add("rd-drop-active"); } });
  root.addEventListener("dragleave", (event) => { if (!root.contains(event.relatedTarget)) root.classList.remove("rd-drop-active"); });
  root.addEventListener("drop", (event) => { event.preventDefault(); root.classList.remove("rd-drop-active"); if (event.dataTransfer?.files.length) { file.value = ""; void readFile(event.dataTransfer.files[0]); } });
  form.addEventListener("input", (event) => {
    if (event.target === content) { reading++; pendingSource = false; source = content.value ? "paste" : ""; file.value = ""; fileStatus.replaceChildren(); }
    invalidate();
  });
  form.addEventListener("change", invalidate);
  format.addEventListener("change", () => syncGroups(true));
  content.addEventListener("paste", () => { reading++; pendingSource = false; });
  approval.control.addEventListener("change", () => { importButton.disabled = Boolean(commitForm.dataset.busy) || !canImport(); });
  const paste = button(t("Paste from clipboard"), async () => {
    const current = ++reading;
    pendingSource = true; source = "paste"; file.value = ""; fileStatus.replaceChildren(); invalidate();
    try {
      if (!navigator.clipboard?.readText) throw new Error(t("Paste into the text area with your keyboard."));
      const text = await navigator.clipboard.readText();
      if (app.disposed || current !== reading) return;
      pendingSource = false; content.value = text; source = text ? "paste" : ""; format.value = inferFormat("", text); syncGroups(true); invalidate(); content.focus();
    } catch (error) { if (!app.disposed && current === reading) { pendingSource = false; syncSource(); showError(errors, error); } }
  });
  form.append(help(t("Import from a file or paste exported data. You can also drop a file onto this page.")),
    notice(t("CSV redirects use source URL and target URL, optionally followed by regex and HTTP code. Use JSON for complete data and settings.")),
    node("div", { class: "rd-transfer-sources" },
      card(t("Import file"), help(t("Supported formats: CSV, JSON, .htaccess and _redirects.")), file, fileStatus, help(t("Drop a file here or choose one from your device.")), clearFile),
      card(t("Copy and paste"), field(t("Import content"), content), row(paste, clearPaste))),
    heading(t("Import options")), node("div", { class: "rd-filter-grid" }, field(t("Format"), format), field(t("Destination group"), group), field(t("Duplicate handling"), duplicates)),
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
  root.append(form, commitForm);
  return root;
}

function importReport(report) {
  const values = [[t("Created"), report.created], [t("Updated"), report.updated], [t("Skipped"), report.skipped], [t("Groups"), report.groups], [t("Logs"), report.logs], [t("Settings"), report.settings ? t("Yes") : t("No")]];
  const details = node("dl", { class: "rd-import-report" }, values.map(([label, count]) => node("div", {}, node("dt", {}, label), node("dd", {}, count))));
  return stack(details, ...(report.warnings || []).map((warning) => notice(serverMessage(warning), "warning")), !report.warnings?.length ? help(t("No warnings were reported.")) : null);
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
  const group = select("groupId", "", groupOptions(app, true));
  const enabled = select("enabled", "", [["", t("All statuses")], ["true", t("Enabled")], ["false", t("Disabled")]]);
  const previewHost = node("section", { class: "np-card rd-export-preview" });
  const previewBody = node("div", { class: "np-card__body rd-stack" }, help(t("No export selected."))); previewHost.append(previewBody);
  let lastFile = null; let lastSignature = ""; let downloading = false;
  const all = check("allSections", t("Select all"), false);
  const view = button(t("View preview"), undefined, "", { type: "submit", disabled: true });
  const downloadButton = button(t("Download"), () => void downloadExport(), "primary", { disabled: true });
  const descriptions = {
    redirects: t("Export redirect rules and their matching options."), logs: t("Export redirect activity logs."), errors_404: t("Export 404 request logs."),
    groups: t("Export groups and their module assignments."), settings: t("Export portable settings and site rules. Private tokens are excluded."),
  };
  const request = () => ({ format: format.value, sections: [...selected], ids: [], query: { groupId: group.disabled || group.value === "" ? null : Number(group.value), enabled: enabled.disabled || enabled.value === "" ? null : enabled.value === "true" } });
  const invalidate = () => {
    lastFile = null; lastSignature = "";
    previewBody.replaceChildren(help(selected.size ? t("Choose View preview to inspect the export.") : t("No export selected.")));
  };
  const sync = () => {
    for (const [id, control] of controls) { control.checked = selected.has(id); control.closest(".np-card").classList.toggle("is-selected", control.checked); }
    all.control.checked = selected.size === sections.length; all.control.indeterminate = selected.size > 0 && selected.size < sections.length;
    all.control.setAttribute("aria-checked", all.control.indeterminate ? "mixed" : String(all.control.checked));
    const options = selected.size !== 1 || selected.has("settings") ? formatOptions().slice(0, 1) : selected.has("redirects") ? formatOptions() : formatOptions().slice(0, 2);
    const current = format.value;
    format.replaceChildren(...options.map(([id, label]) => node("option", { value: id }, label)));
    format.value = options.some(([id]) => id === current) ? current : "json";
    group.disabled = !selected.has("redirects") && !selected.has("logs") && !selected.has("errors_404");
    enabled.disabled = !selected.has("redirects") && !selected.has("groups");
    view.disabled = Boolean(form.dataset.busy) || !selected.size; downloadButton.disabled = downloading || !selected.size; invalidate();
  };
  for (const [id, label] of sections) {
    const include = check(`export-${id}`, t("Include in export"), false, { onChange: (event) => { if (event.target.checked) selected.add(id); else selected.delete(id); sync(); } });
    controls.set(id, include.control);
    cards.append(card(label, help(descriptions[id]), node("strong", {}, id === "redirects" ? t("5 formats") : id === "settings" ? t("1 format") : t("2 formats")), include));
  }
  all.control.addEventListener("change", () => { if (all.control.checked) sections.forEach(([id]) => selected.add(id)); else selected.clear(); sync(); });
  for (const control of [format, group, enabled]) control.addEventListener("change", invalidate);
  form.append(help(t("Export redirects, logs, groups or settings. Multiple sections are combined into one JSON backup.")),
    notice(t("For more precise filtering or selected rows, export directly from the corresponding table.")), all, cards, heading(t("Export options")),
    node("div", { class: "rd-filter-grid" }, field(t("Format"), format), field(t("Group"), group), field(t("Status"), enabled)),
    errors, previewHost, row(view, downloadButton));
  bindForm(app, form, errors, async () => {
    if (!selected.size) throw new Error(t("Select at least one section."));
    const payload = request(); const signature = JSON.stringify(payload);
    const file = await app.request("/export/preview", { method: "POST", body: payload });
    if (app.disposed || signature !== JSON.stringify(request())) return;
    lastFile = file; lastSignature = signature;
    const copyHost = statusHost();
    const content = textarea("exportContent", file.content, { readOnly: true, rows: 16, class: "np-textarea rd-code", "aria-label": t("Export content") });
    previewBody.replaceChildren(heading(t("Export preview")), node("strong", {}, file.fileName),
      help(t("{0} bytes", new TextEncoder().encode(file.content).length)), ...(file.warnings || []).map((warning) => notice(serverMessage(warning), "warning")),
      content, copyHost, button(t("Copy"), () => void copyText(app, file.content, copyHost)));
  }, { canSubmit: () => selected.size > 0 });
  async function downloadExport() {
    if (!selected.size || downloadButton.disabled) return;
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
    finally { downloading = false; downloadButton.disabled = !selected.size; downloadButton.removeAttribute("aria-busy"); }
  }
  root.append(form); sync();
  return root;
}
