import { assessmentCheckMessage, assessmentLevelLabel, inclusiveChecks } from "../editor/analysis.js";
import { button, help, node, t } from "./shared.js";

const variables = ["%%term_title%%", "%%term_description%%", "%%sitename%%", "%%sitedesc%%", "%%sep%%"];
const termChecks = {
  "term-description-present": (good) => good ? t("The term has a description.") : t("Add a description to explain what this term covers."),
  "term-name-keyphrase": (good) => good ? t("The term name contains your focus keyphrase.") : t("Consider using the focus keyphrase in the term name."),
  "term-description-keyphrase": (good) => good ? t("The term description contains your focus keyphrase.") : t("Work the focus keyphrase into the term description."),
};
let nextId = 0;

/** Enhance the host's fields in place. The normal term form owns submission. */
export default function mount(el, ctx) {
  const form = el.closest("form");
  const source = el.parentElement.querySelector(":scope > [data-np-term-panel-fields]");
  if (!form || !source || !ctx.data?.assessmentUrl) return;

  const { features, initial, siteName, locale } = ctx.data;
  const id = `term-seo-${++nextId}`;
  const field = (name) => sourceRows.get(name)?.querySelector(`[name="field.${name}"]`) ?? null;
  const sourceRows = new Map();
  for (const row of source.children) {
    const name = row.querySelector('[name^="field."]')?.name.slice("field.".length);
    if (name) sourceRows.set(name, row);
  }
  const name = form.elements.namedItem("name");
  const slug = form.elements.namedItem("slug");
  const description = form.elements.namedItem("description");
  const title = field("seo_title");
  const meta = field("seo_description");
  const keywords = field("seo_keywords");
  const keyphrase = field("seo_focus_keyphrase");
  const index = field("seo_index");
  const lifetime = new AbortController();
  const { signal } = lifetime;
  const groups = [];

  const resultTitle = node("p", { class: "term-seo__result-title" });
  const resultUrl = node("p", { class: "term-seo__result-url" });
  const resultDescription = node("p", { class: "term-seo__result-description" });
  const preview = node("div", { class: "term-seo__result", "data-device": "mobile", "data-term-search-preview": "" },
    node("strong", { class: "term-seo__result-site" }, siteName), resultUrl, resultTitle, resultDescription);
  const devices = node("div", { class: "term-seo__devices", role: "group", "aria-label": t("Search preview") });
  for (const [device, label] of [["mobile", t("Mobile")], ["desktop", t("Desktop")]]) {
    devices.append(button(label, () => {
      preview.dataset.device = device;
      for (const option of devices.children) option.setAttribute("aria-pressed", String(option.dataset.device === device));
    }, { "data-device": device, "aria-pressed": String(device === "mobile") }));
  }

  const warning = node("p", { class: "np-help", hidden: true }, t("Not indexed"));
  const status = node("p", { class: "np-help", role: "status", hidden: true });
  const editorSlug = node("input", { type: "text", id: `${id}-slug`, class: "np-input", value: slug.value, maxLength: slug.maxLength });
  editorSlug.addEventListener("input", (event) => {
    slug.value = editorSlug.value;
    if (!event.isComposing) slug.dispatchEvent(new Event("input", { bubbles: true }));
  }, { signal });
  editorSlug.addEventListener("compositionend", () => slug.dispatchEvent(new Event("input", { bubbles: true })), { signal });
  const slugRow = node("div", { class: "np-field" }, node("label", { class: "np-label", htmlFor: editorSlug.id }, t("Slug")), editorSlug);
  const titleSlot = node("div", { class: "np-fields" });
  const metaSlot = node("div", { class: "np-fields" });
  const keywordsSlot = node("div", { class: "np-fields" });
  groups.push([titleSlot, ["seo_title"]], [metaSlot, ["seo_description"]], [features.metaKeywords ? keywordsSlot : null, ["seo_keywords"]]);
  const search = disclosure(t("Search appearance"), [devices, preview, warning, status, titleSlot, slugRow, metaSlot, ...(features.metaKeywords ? [keywordsSlot] : [])], true);
  const seoOutput = node("div", { "data-term-seo-analysis": "" });
  const readabilityOutput = node("div", { "data-term-readability": "" });
  const inclusiveOutput = node("div", { "data-term-inclusive": "" });
  const focus = node("div", { class: "np-fields" });
  groups.push([features.seoAnalysis ? focus : null, ["seo_focus_keyphrase"]]);
  const seo = [focus, search];
  if (features.seoAnalysis) seo.push(disclosure(t("SEO analysis"), seoOutput, true));
  const advanced = node("div", { class: "np-fields" });
  const advancedFields = ["seo_index", "seo_follow", "seo_robots", "seo_canonical", "seo_breadcrumb", "seo_schema_page", "seo_schema_article"];
  groups.push([advanced, advancedFields.filter((key) => key !== "seo_breadcrumb" || features.breadcrumbs)]);
  if (!features.breadcrumbs) groups.push([null, ["seo_breadcrumb"]]);
  if (advancedFields.some((key) => sourceRows.has(key))) seo.push(disclosure(t("Advanced"), advanced));
  const cornerstone = node("div", { class: "np-fields" });
  if (sourceRows.has("seo_cornerstone")) {
    groups.push([cornerstone, ["seo_cornerstone"]]);
    seo.push(disclosure(t("Cornerstone content"), cornerstone));
  }

  const tabs = [[t("SEO"), seo]];
  if (features.readability) tabs.push([t("Readability analysis"), readabilityOutput]);
  if (features.inclusiveLanguage) tabs.push([t("Inclusive language"), inclusiveOutput]);
  const social = [];
  for (const [enabled, prefix, label] of [[features.openGraph, "seo_og_", t("Open Graph")], [features.twitter, "seo_twitter_", t("X")]]) {
    const fields = ["title", "description", "image"].map((key) => prefix + key);
    const slot = node("div", { class: "np-fields" });
    groups.push([enabled ? slot : null, fields]);
    if (enabled && fields.some((key) => sourceRows.has(key))) social.push(disclosure(label, slot, true));
  }
  if (social.length) tabs.push([t("Social media appearance"), social]);

  const ui = node("div", { class: "term-seo" });
  const selectTab = buildTabs(ui, tabs, id);
  el.append(ui);

  const restore = [];
  let errorTab = null;
  for (const [slot, fields] of groups) {
    for (const key of fields) {
      const row = sourceRows.get(key);
      if (!row) continue;
      const hasError = row.querySelector('[aria-invalid="true"], .np-field-error');
      if (slot) {
        const marker = document.createComment("");
        row.before(marker);
        slot.append(row);
        restore.push(() => { if (marker.parentNode === source) marker.replaceWith(row); });
        if (hasError) {
          const parent = row.closest("details");
          if (parent) parent.open = true;
          errorTab ??= row.closest('[role="tabpanel"]');
        }
      } else if (!hasError) {
        row.hidden = true;
        restore.push(() => { row.hidden = false; });
      }
    }
  }
  if (errorTab) selectTab(errorTab);
  addVariables(title, titleSlot);
  addVariables(meta, metaSlot);
  if (features.metaKeywords) addVariables(keywords, keywordsSlot);

  function render(result) {
    resultTitle.textContent = result.title;
    resultUrl.textContent = result.url ?? "";
    resultDescription.textContent = result.description ?? "";
    warning.hidden = result.indexable;
    if (features.seoAnalysis) {
      showChecks(seoOutput, result.assessment.seo, result.assessment.seoLevel, result.assessment.seoScore);
    }
    if (features.readability) {
      showChecks(readabilityOutput, result.assessment.readability, result.assessment.readabilityLevel, result.assessment.readabilityScore);
    }
    if (features.inclusiveLanguage) {
      const feedback = inclusiveChecks(`${name.value}\n${description.value}`, locale, t);
      inclusiveOutput.replaceChildren(feedback.length ? node("ul", {}, feedback.map(([tone, message]) =>
        node("li", { "data-level": tone === "good" ? "good" : "ok" }, message))) : help(t("Not scored")));
    }
  }

  let timer;
  let request;
  async function assess() {
    if (!ctx.csrf?.token || !ctx.csrf.header) return;
    const pending = new AbortController();
    const payload = {
      name: name.value, slug: slug.value, description: description.value,
      seoTitle: title?.value ?? "", seoDescription: meta?.value ?? "", keyphrase: keyphrase?.value ?? "", index: index?.value,
    };
    request = pending;
    try {
      const response = await fetch(ctx.data.assessmentUrl, {
        method: "POST", headers: { "Content-Type": "application/json", [ctx.csrf.header]: ctx.csrf.token },
        body: JSON.stringify(payload), credentials: "same-origin", signal: pending.signal,
      });
      if (!response.ok) throw new Error(String(response.status));
      const result = await response.json();
      if (!pending.signal.aborted) {
        status.hidden = true;
        render(result);
      }
    } catch {
      if (!pending.signal.aborted) {
        status.hidden = false;
        status.textContent = t("The term preview could not be refreshed.");
      }
    }
  }
  function schedule(event) {
    if (event.isComposing) return;
    editorSlug.value = slug.value;
    request?.abort();
    clearTimeout(timer);
    timer = setTimeout(assess, 250);
  }
  for (const control of [name, slug, description, title, meta, keyphrase, index].filter(Boolean)) {
    for (const event of ["input", "change", "compositionend"]) control.addEventListener(event, schedule, { signal });
  }
  render(initial);
  return () => {
    clearTimeout(timer);
    request?.abort();
    lifetime.abort();
    for (const reset of restore) reset();
    ui.remove();
  };
}

function disclosure(label, contents, open = false) {
  return node("details", { class: "term-seo__disclosure", open },
    node("summary", {}, label), node("div", { class: "term-seo__disclosure-body" }, contents));
}

function buildTabs(host, tabs, id) {
  const tablist = node("div", { class: "term-seo__tabs", role: "tablist", "aria-label": t("Search engine optimization") });
  const buttons = [];
  const panels = [];
  function select(panel) {
    panels.forEach((item, index) => {
      const active = item === panel;
      item.hidden = !active;
      buttons[index].setAttribute("aria-selected", String(active));
      buttons[index].tabIndex = active ? 0 : -1;
    });
  }
  tabs.forEach(([label, contents], index) => {
    const tabId = `${id}-tab-${index}`;
    const panel = node("div", { id: `${tabId}-panel`, role: "tabpanel", "aria-labelledby": tabId, class: "term-seo__tab" }, contents);
    const control = button(label, () => select(panel), { id: tabId, role: "tab", "aria-controls": panel.id });
    control.addEventListener("keydown", (event) => {
      const targets = { ArrowLeft: (index + tabs.length - 1) % tabs.length, ArrowRight: (index + 1) % tabs.length, Home: 0, End: tabs.length - 1 };
      if (!Object.hasOwn(targets, event.key)) return;
      event.preventDefault();
      select(panels[targets[event.key]]);
      buttons[targets[event.key]].focus();
    });
    buttons.push(control);
    panels.push(panel);
  });
  tablist.append(...buttons);
  host.append(tablist, ...panels);
  select(panels[0]);
  return select;
}

function addVariables(input, slot) {
  if (!input) return;
  const picker = node("select", { class: "np-select np-select--sm", "aria-label": t("Insert a template variable") },
    node("option", { value: "" }, t("Insert variable")), variables.map((value) => node("option", { value }, value)));
  picker.addEventListener("change", () => {
    const start = input.selectionStart ?? input.value.length;
    const end = input.selectionEnd ?? start;
    if (picker.value && input.value.length - (end - start) + picker.value.length <= input.maxLength) {
      input.setRangeText(picker.value, start, end, "end");
      input.dispatchEvent(new Event("input", { bubbles: true }));
      input.focus();
    }
    picker.value = "";
  });
  slot.append(picker);
}

function showChecks(output, checks, level, score) {
  const label = assessmentLevelLabel(level, t);
  output.replaceChildren(node("p", { class: "term-seo__score", "data-level": level }, score ? t("{0} ({1})", label, score) : label),
    checks.length ? node("ul", {}, checks.map((check) => node("li", { "data-level": check.score === 9 ? "good" : check.score === 6 ? "ok" : "bad" },
      Object.hasOwn(termChecks, check.code) ? termChecks[check.code](check.score === 9) : assessmentCheckMessage(check, t)))) : null);
}
