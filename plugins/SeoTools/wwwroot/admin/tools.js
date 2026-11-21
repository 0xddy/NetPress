import { action, base, bindForm, button, card, field, heading, help, input, link, node, notice, number, row, select,
  showError, stack, statusHost, submit, t, textarea } from "./shared.js";

export function toolsPage(app) {
  return stack(heading(t("SEO tools")),
    node("div", { class: "seo-tool-grid" },
      app.can("bulk") && card(t("Bulk editor"), help(t("Review and edit search and social metadata across multiple content items.")),
        row(action(t("Open bulk editor"), `${base}/bulk`))),
      card(t("Import and export"), help(t("Back up Site SEO settings or preview a migration from WordPress and Yoast SEO.")),
        row(action(t("Open import and export"), `${base}/transfer`))),
      card(t("robots.txt editor"), help(t("Review the rules delivered to crawlers and manage site-specific directives.")),
        row(action(t("Open robots.txt editor"), `${base}/robots`))),
      linkCounter(app)));
}

function linkCounter(app) {
  const enabled = app.data.settings.features?.textLinkCounter !== false;
  const status = statusHost();
  const rebuild = node("form", { class: "seo-stack" }, row(submit(t("Rebuild link counts"))), status);
  rebuild.querySelector('[type="submit"]').disabled = !enabled;
  if (enabled) bindForm(app, rebuild, status, async () => {
    await app.request("/links/rebuild", { method: "POST" });
    if (!app.disposed) status.replaceChildren(notice(t("Link count rebuild queued."), "success"));
  });
  return card(t("Text link counter"), help(enabled
    ? t("Queue a rebuild of link counts for published content.")
    : t("Enable the text link counter in Site features to rebuild link counts.")),
  rebuild, !enabled && row(action(t("Review site features"), `${base}/settings?section=features&field=textLinkCounter`)));
}

function transferSummary(data, completed, format) {
  return stack(
    notice(completed ? t("Import complete.") : t("Preview ready. Review the changes before confirming."), completed ? "success" : "info"),
    node("dl", { class: "seo-metrics" },
      node("dt", {}, t("Site settings")), node("dd", {}, data.settingsChanged ? t("Changed") : t("Unchanged")),
      node("dt", {}, t("Content matches")), node("dd", {}, number(data.matchCount)),
      node("dt", {}, t("Skipped entries")), node("dd", {}, number(data.skippedCount))),
    data.examples?.length ? node("ul", { class: "seo-list" }, data.examples.map(({ title, message }) => node("li", { class: "seo-transfer-example" },
      node("strong", {}, format === "wxr" ? title : t(title)), help(t(message))))) : null);
}

function importPanel(app) {
  let prepared = null;
  let fileRevision = 0;
  let readingFile = false;
  const status = statusHost();
  const fileStatus = statusHost();
  const preview = statusHost();
  const format = select("format", "settings", [
    ["settings", t("Site SEO settings (JSON)")],
    ["yoast", t("Yoast SEO settings")],
    ["wxr", t("WordPress export (WXR/XML)")],
  ]);
  const text = textarea("content", "", { required: true, rows: 8, spellcheck: false });
  const upload = input("file", "", { type: "file", accept: ".json,.ini,.txt,.xml,.wxr", class: "np-sr np-dropzone__input" });
  const previewButton = submit(t("Preview import"));
  previewButton.disabled = true;
  const confirm = submit(t("Confirm import"));
  confirm.hidden = true;
  const picker = button(t("Choose file"), () => upload.click());
  upload.setAttribute("aria-label", t("Choose file"));
  upload.tabIndex = -1;
  const dropzone = node("div", { class: "np-dropzone seo-dropzone",
    onDragover(event) {
      if (!controls.disabled) { event.preventDefault(); dropzone.classList.add("is-over"); }
    },
    onDragleave(event) {
      if (!dropzone.contains(event.relatedTarget)) dropzone.classList.remove("is-over");
    },
    onDrop(event) {
      event.preventDefault();
      dropzone.classList.remove("is-over");
      if (!controls.disabled) void readFile(event.dataTransfer?.files[0]);
    },
  }, node("p", { class: "np-dropzone__title" }, t("Drop a file here")), upload, picker);
  const controls = node("fieldset", { class: "seo-form-fields" },
    field(t("Import format"), format), dropzone, fileStatus,
    field(t("Import content"), text, t("Choose a file or paste its contents here. Preview always uses the text shown below.")),
    row(previewButton), preview, row(confirm));
  const form = node("form", {}, controls);
  form.addEventListener("keydown", (event) => {
    if (event.key === "Enter" && event.target === format) event.preventDefault();
  });

  function invalidate() {
    prepared = null;
    preview.replaceChildren();
    status.replaceChildren();
    confirm.hidden = true;
    previewButton.disabled = readingFile || !text.value.trim();
  }

  async function readFile(file) {
    if (!file) return;
    readingFile = true;
    const revision = ++fileRevision;
    invalidate();
    fileStatus.replaceChildren(notice(t("Reading file…")));
    try {
      const content = await file.text();
      if (app.disposed || revision !== fileRevision) return;
      text.value = content;
      fileStatus.replaceChildren(help(t("Loaded {0}.", file.name)));
    } catch (error) {
      if (!app.disposed && revision === fileRevision) showError(fileStatus, error);
    } finally {
      if (!app.disposed && revision === fileRevision) { readingFile = false; invalidate(); }
    }
  }

  upload.addEventListener("change", () => { void readFile(upload.files[0]); upload.value = ""; });
  format.addEventListener("change", invalidate);
  text.addEventListener("input", () => {
    fileRevision += 1;
    readingFile = false;
    fileStatus.replaceChildren();
    invalidate();
  });

  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (controls.disabled || readingFile || !text.value.trim()) return;
    const body = { format: format.value, content: text.value };
    const apply = event.submitter === confirm;
    if (apply && (!prepared || prepared.format !== body.format || prepared.content !== body.content)) {
      invalidate();
      status.replaceChildren(notice(t("Preview the current import before confirming."), "warning"));
      return;
    }
    if (!apply) invalidate();
    controls.disabled = true;
    status.replaceChildren(notice(apply ? t("Importing…") : t("Preparing preview…")));
    try {
      const data = await app.request(apply ? "/import" : "/import/preview", { method: "POST", body: apply ? { ...body, token: prepared.token } : body });
      if (app.disposed) return;
      status.replaceChildren();
      prepared = apply ? null : { ...body, token: data.token };
      confirm.hidden = !prepared;
      preview.replaceChildren(transferSummary(data, apply, body.format));
    } catch (error) {
      if (!app.disposed) showError(status, error);
    } finally { controls.disabled = false; }
  });
  return card(t("Import SEO data"), form, status);
}

export function transferPage(app) {
  const status = statusHost();
  const download = button(t("Download settings"), async () => {
    download.disabled = true;
    status.replaceChildren(notice(t("Preparing download…")));
    try {
      const response = await app.request("/export", { raw: true });
      const blob = await response.blob();
      if (app.disposed) return;
      const objectUrl = URL.createObjectURL(blob);
      const anchor = link("", objectUrl, { download: "netpress-site-seo.json", hidden: true });
      app.el.append(anchor);
      anchor.click();
      anchor.remove();
      setTimeout(() => URL.revokeObjectURL(objectUrl), 1000);
      status.replaceChildren(notice(t("Settings download started."), "success"));
    } catch (error) {
      if (!app.disposed) showError(status, error);
    } finally { download.disabled = false; }
  });
  return stack(heading(t("Import and export")),
    card(t("Export settings"), help(t("Download the Site SEO configuration as JSON. This file contains site settings.")),
      row(download), status),
    importPanel(app));
}

export async function robotsPage(app) {
  const [settings, rendered] = await Promise.all([app.request("/settings"), app.request("/robots")]);
  app.data.settings = settings;
  const rules = textarea("robotsRules", settings.robotsRules, { class: "np-textarea seo-robots-rules", rows: 9, maxLength: 10000, spellcheck: false });
  const output = node("pre", { class: "seo-code", tabIndex: 0 }, rendered.text);
  const previewStatus = statusHost();
  const formStatus = statusHost();
  const form = node("form", { class: "seo-stack" },
    field(t("Custom rules"), rules, t("Enter one directive per line. Leave this field empty to use NetPress defaults.")),
    help(t("Directives: User-agent, Allow, Disallow, Sitemap and Crawl-delay. Start comments with #.")),
    formStatus, row(submit(t("Save rules"))));
  async function reloadPreview() {
    previewStatus.replaceChildren(notice(t("Loading…")));
    try {
      const result = await app.request("/robots");
      if (app.disposed) return;
      output.textContent = result.text;
      previewStatus.replaceChildren();
    } catch (error) {
      if (!app.disposed) showError(previewStatus, error, reloadPreview);
    }
  }
  bindForm(app, form, formStatus, async () => {
    rules.readOnly = true;
    try {
      const saved = await app.saveSettings({ ...app.data.settings, robotsRules: rules.value });
      if (app.disposed) return;
      rules.value = saved.robotsRules;
      formStatus.replaceChildren(notice(t("Rules saved."), "success"));
      await reloadPreview();
    } finally { rules.readOnly = false; }
  });
  return stack(heading(t("robots.txt editor")),
    help(t("NetPress generates this file at /robots.txt using your saved directives and the site configuration.")),
    node("div", { class: "seo-split seo-robots" },
      card(t("Crawler directives"), form),
      card(t("Live output"), previewStatus, output, row(link(t("Open robots.txt"), "/robots.txt")))));
}
