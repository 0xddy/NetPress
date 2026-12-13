import { createLocalizer } from "@netpress/editor-sdk";
import { assessmentCheckMessage, assessmentLevelLabel, fleschReadingEase, inclusiveChecks, inspectBody, seoUrl, units } from "./analysis.js";
import { watchAssessment } from "./assessment-request.js";

const { __: t, sprintf } = createLocalizer("netpress.seo-tools");
const pageTypes = ["WebPage", "ItemPage", "AboutPage", "FAQPage", "QAPage", "ProfilePage", "ContactPage", "CollectionPage", "MedicalWebPage", "CheckoutPage", "SearchResultsPage", "RealEstateListing"];
const articleTypes = ["None", "Article", "BlogPosting", "NewsArticle", "AdvertiserContentArticle", "SatiricalArticle", "ScholarlyArticle", "TechArticle", "Report", "SocialMediaPosting"];
const variables = ["%%title%%", "%%page%%", "%%sep%%", "%%sitename%%", "%%sitedesc%%", "%%excerpt%%", "%%tags%%"];
const defaultTitle = "%%title%% %%page%% %%sep%% %%sitename%%";
const values = (options) => options.map((value) => [value, value]);
const levelTones = { good: "good", ok: "improvements", bad: "problems", unscored: "pending" };
const checkTones = { 3: "problems", 6: "improvements", 9: "good" };
let nextInstance = 0;

/** Mount the document panel. All mutations use the editor's existing save pipeline. */
export default function mount(el, ctx) {
  const doc = el.ownerDocument;
  const view = doc.defaultView;
  const id = `np-seo-${++nextInstance}`;
  const { data, site } = ctx;
  const { features = {}, rule = {} } = data;
  const base = site.url || view.location.origin;
  const siteName = data.siteName || site.name;
  const formatNumber = new Intl.NumberFormat(ctx.locale || undefined);
  const templateVariables = data.primaryFields?.category ? [...variables, "%%primary_category%%"] : variables;
  const initial = ctx.get();
  let documentAddress = initial.url;
  let documentAddressSlug = initial.slug;
  const fieldUpdates = [];
  const updates = [];
  const assessmentUpdates = [];
  const termRequests = new view.AbortController();
  let categoryNames;
  const tagTaxonomy = ctx.taxonomies?.find((item) => item.name === "tag");
  const tagNames = new Map((tagTaxonomy?.terms ?? []).map(({ id: termId, name }) => [String(termId), name]));
  const pendingTagRequests = new Set();

  async function loadTagName(termId) {
    pendingTagRequests.add(termId);
    try {
      const response = await view.fetch(`/api/v1/terms/tag/${encodeURIComponent(termId)}`, {
        mode: "same-origin",
        signal: termRequests.signal,
      });
      if (!response.ok) return;
      const term = await response.json();
      if (termRequests.signal.aborted || String(term.id) !== termId || typeof term.name !== "string" || !term.name) return;
      tagNames.set(termId, term.name);
      schedule();
    } catch {
      // 忽略单个标签名称加载失败，保留未缓存状态以便后续重试。
    } finally {
      pendingTagRequests.delete(termId);
    }
  }
  const plainText = doc.createElement("textarea");
  let renderFrame = null;
  let assessmentSignature = null;
  let linkRequest;

  function node(tag, attrs = {}, ...children) {
    const item = doc.createElement(tag);
    for (const [name, value] of Object.entries(attrs)) item.setAttribute(name, value);
    item.append(...children.filter((child) => child !== undefined && child !== null));
    return item;
  }

  function button(label, callback, attrs = {}) {
    const item = node("button", { type: "button", class: "np-btn np-btn--sm", ...attrs }, label);
    item.addEventListener("click", callback);
    return item;
  }

  function accordion(label, content, status) {
    return node("details", { class: "npseo-disclosure" },
      node("summary", {}, node("span", { class: "npseo-disclosure-heading" }, node("span", {}, label), status)),
      node("div", { class: "npseo-disclosure-body" }, content));
  }

  function updateText(target, value) {
    if (target.textContent !== value) target.textContent = value;
  }

  function textField(name, label, maxLength, options = {}) {
    const inputId = `${id}-${name}`;
    const input = node(options.multiline ? "textarea" : "input", {
      id: inputId, class: options.multiline ? "np-textarea" : "np-input", maxlength: maxLength,
      ...(options.multiline ? { rows: 3 } : { type: "text" }),
      ...(options.url ? { inputmode: "url", autocomplete: "off", spellcheck: "false" } : {}),
    });
    const info = node("p", { id: `${inputId}-info`, class: "np-help", hidden: "" });
    input.setAttribute("aria-describedby", info.id);
    const renderUrl = () => {
      const value = input.value.trim();
      const url = seoUrl(input.value, base);
      if (url && options.canonical) url.hash = "";
      const invalid = Boolean(value && !url);
      input.setAttribute("aria-invalid", String(invalid));
      info.className = invalid ? "np-field-error" : "np-help";
      info.hidden = !value;
      updateText(info, invalid ? t("Enter an HTTP or HTTPS URL, or a site path starting with a single slash.") : url?.href ?? "");
    };
    const write = () => {
      if (name === "slug") ctx.editSlug(input.value);
      else ctx.setField(name, input.value);
      if (options.url) renderUrl();
      schedule();
    };
    input.addEventListener("input", (event) => { if (!event.isComposing) write(); });
    input.addEventListener("compositionend", write);
    input.addEventListener("blur", schedule);
    fieldUpdates.push((state) => {
      const value = (name === "slug" ? state.slug : state.fields[name]) ?? "";
      if (doc.activeElement !== input && input.value !== value) input.value = value;
      if (options.url) renderUrl();
    });
    return {
      input,
      root: node("div", { class: "npseo-field" }, node("label", { class: "np-label", for: inputId }, label), input, info),
    };
  }

  function selectField(name, label, choices) {
    const inputId = `${id}-${name}`;
    const select = node("select", { id: inputId, class: "np-select" }, ...choices.map(([value, text]) => node("option", { value }, text)));
    select.addEventListener("change", () => { ctx.setField(name, select.value); schedule(); });
    fieldUpdates.push(({ fields }) => { select.value = choices.some(([value]) => value === fields[name]) ? fields[name] : choices[0][0]; });
    return node("div", { class: "npseo-field" }, node("label", { class: "np-label", for: inputId }, label), select);
  }

  function primaryTermFields() {
    if (!data.primaryFields || !ctx.taxonomies) return [];
    const controls = [];
    for (const taxonomy of ctx.taxonomies) {
      if (!taxonomy.hierarchical || !Object.hasOwn(data.primaryFields, taxonomy.name)) continue;
      const field = data.primaryFields[taxonomy.name];
      const names = new Map((taxonomy.terms ?? []).map(({ id, name }) => [String(id), name]));
      if (taxonomy.name === "category") categoryNames = names;
      const inputId = `${id}-${field}`;
      const empty = node("option", { value: "" }, t("No primary term"));
      const select = node("select", { id: inputId, class: "np-select" }, empty);
      const error = node("p", { id: `${inputId}-error`, class: "np-field-error", role: "alert", hidden: "" });
      const label = taxonomy.name === "category" ? t("Primary category") : sprintf(t("Primary term in {0}"), taxonomy.label);
      const control = node("div", { class: "npseo-field", hidden: "" }, node("label", { class: "np-label", for: inputId }, label), select, error);
      let options = new Map();

      async function loadTermName(termId) {
        try {
          const response = await view.fetch(`/api/v1/terms/${encodeURIComponent(taxonomy.name)}/${encodeURIComponent(termId)}`, {
            mode: "same-origin", signal: termRequests.signal,
          });
          if (!response.ok) return;
          const term = await response.json();
          if (termRequests.signal.aborted || String(term.id) !== termId || typeof term.name !== "string" || !term.name) return;
          names.set(termId, term.name);
          const option = options.get(termId);
          if (option) {
            updateText(option, term.name);
            schedule();
          }
        } catch {
          // Keep the ID label when the term name cannot be loaded.
        }
      }

      select.addEventListener("change", () => {
        const current = ctx.get();
        const assigned = current.terms?.[taxonomy.name] ?? [];
        if (assigned.length > 1 && (!select.value || assigned.some((termId) => String(termId) === select.value))) {
          if (ctx.setField(field, select.value)) {
            error.hidden = true;
            updateText(error, "");
          } else {
            const currentValue = String(current.fields?.[field] ?? "");
            select.value = options.has(currentValue) ? currentValue : "";
            updateText(error, t("Could not update the primary term."));
            error.hidden = false;
          }
        }
        schedule();
      });
      fieldUpdates.push(({ fields, terms }) => {
        const assigned = new Set((terms?.[taxonomy.name] ?? []).map(String));
        control.hidden = assigned.size < 2;
        if (control.hidden) {
          assigned.clear();
          error.hidden = true;
          updateText(error, "");
        }
        if (assigned.size !== options.size || [...assigned].some((termId) => !options.has(termId))) {
          options = new Map([...assigned].map((termId) => {
            if (!names.has(termId)) {
              names.set(termId, null);
              void loadTermName(termId);
            }
            return [termId, node("option", { value: termId }, names.get(termId) ?? sprintf(t("Term #{0}"), termId))];
          }));
          select.replaceChildren(empty, ...options.values());
        }
        const value = String(fields[field] ?? "");
        select.value = options.has(value) ? value : "";
      });
      controls.push(control);
    }
    return controls;
  }

  function toggle(label, onChange) {
    const input = node("input", { type: "checkbox" });
    input.addEventListener("change", () => { onChange(input.checked); schedule(); });
    return { input, root: node("label", { class: "np-check" }, input, node("span", {}, label)) };
  }

  function variablesFor(field) {
    let start = 0;
    let end = 0;
    const remember = () => {
      start = field.input.selectionStart ?? field.input.value.length;
      end = field.input.selectionEnd ?? start;
    };
    field.input.addEventListener("blur", remember);
    const picker = node("select", { class: "np-select np-select--sm npseo-variables", "aria-label": t("Insert a template variable") },
      node("option", { value: "" }, t("Insert variable")), ...templateVariables.map((token) => node("option", { value: token }, token)));
    picker.addEventListener("change", () => {
      if (picker.value && field.input.value.length - (end - start) + picker.value.length <= field.input.maxLength) {
        field.input.setRangeText(picker.value, start, end, "end");
        field.input.dispatchEvent(new view.Event("input", { bubbles: true }));
        field.input.focus();
      }
      picker.value = "";
    });
    return picker;
  }

  function checkGroups(results) {
    const groups = { problems: t("Problems"), improvements: t("Improvements"), good: t("Good results") };
    return Object.entries(groups).flatMap(([type, title]) => {
      const messages = results.filter(([kind]) => kind === type);
      return messages.length ? [node("section", { "data-tone": type }, node("h4", {}, title),
        node("ul", {}, ...messages.map(([, message]) => node("li", {}, message))))] : [];
    });
  }

  function analysisPanel(label, evaluate, pending) {
    const status = node("span", { class: "npseo-status" });
    const output = node("div", { class: "npseo-checks" });
    let previous = "";
    const statusLabels = { pending: t("Pending"), problems: t("Needs attention"), improvements: t("Can improve"), good: t("Good") };
    updates.push((state) => {
      const results = evaluate(state);
      const key = JSON.stringify(results);
      if (key === previous) return;
      previous = key;
      const tone = results.some(([type]) => type === "problems") ? "problems" : results.some(([type]) => type === "improvements") ? "improvements" : results.length ? "good" : "pending";
      status.dataset.tone = tone;
      updateText(status, statusLabels[tone]);
      output.replaceChildren(...(results.length ? checkGroups(results) : [node("p", { class: "np-help" }, pending)]));
    });
    return accordion(label, output, status);
  }

  function assessmentPanel(label, kind, empty) {
    const status = node("span", { class: "npseo-status" });
    const output = node("div", { class: "npseo-checks", "aria-live": "polite" });
    assessmentUpdates.push((phase, result, preserve) => {
      output.setAttribute("aria-busy", String(phase === "loading"));
      if (preserve) return;
      if (!result) {
        status.dataset.tone = phase === "error" ? "problems" : "pending";
        updateText(status, phase === "error" ? t("Unavailable") : t("Loading…"));
        output.replaceChildren();
        return;
      }
      const checks = result[kind];
      const messages = checks.map((check) => {
        const message = assessmentCheckMessage(check, t);
        return [checkTones[check.score], check.count > 0 ? sprintf(t("{0} ({1})"), message, formatNumber.format(check.count)) : message];
      });
      let hint;
      if (kind === "images") {
        const issues = checks.filter(({ score }) => score < 9).length;
        status.dataset.tone = checks.some(({ score }) => score === 3) ? "problems" : issues ? "improvements" : checks.length ? "good" : "pending";
        updateText(status, issues ? sprintf(t("Flagged checks: {0}"), formatNumber.format(issues)) : checks.length ? t("Good") : t("Not applicable"));
        if (!checks.length) hint = empty;
      } else {
        const level = result[`${kind}Level`];
        const score = result[`${kind}Score`];
        const levelLabel = assessmentLevelLabel(level, t);
        status.dataset.tone = levelTones[level] ?? "pending";
        updateText(status, level === "unscored" ? levelLabel : sprintf(t("{0} ({1})"), levelLabel, formatNumber.format(score)));
        if (level === "unscored") hint = empty;
      }
      output.replaceChildren(...(hint ? [node("p", { class: "np-help" }, hint)] : []), ...checkGroups(messages));
    });
    return accordion(label, output, status);
  }

  function metaPreview() {
    const title = textField("seo_title", t("SEO title"), 300);
    const description = textField("seo_description", t("Meta description"), 1000, { multiline: true });
    const slug = textField("slug", t("Slug"), 200);
    const titleMeasure = node("span", { class: "npseo-length" });
    const descriptionMeasure = node("span", { class: "npseo-length" });
    const result = node("div", { class: "npseo-search-result", "data-device": "desktop" });
    const previewSite = node("span", { class: "npseo-result-site" });
    const resultUrl = node("span", { class: "npseo-result-url" });
    const resultTitle = node("p", { class: "npseo-result-title" });
    const resultDescription = node("p", { class: "npseo-result-description" });
    const indexNote = node("p", { class: "np-help", hidden: "" });
    result.append(previewSite, resultUrl, resultTitle, resultDescription);
    const devices = node("div", { class: "npseo-actions", role: "group", "aria-label": t("Preview device") });
    for (const [mode, label] of [["desktop", t("Desktop")], ["mobile", t("Mobile")]]) {
      const pick = button(label, () => {
        result.dataset.device = mode;
        for (const child of devices.children) child.setAttribute("aria-pressed", String(child === pick));
      }, { "aria-pressed": String(mode === "desktop") });
      devices.append(pick);
    }
    const modalTitle = `${id}-search`;
    const dialog = node("dialog", { class: "npseo-dialog", "aria-labelledby": modalTitle },
      node("header", { class: "npseo-dialog-header" }, node("h3", { id: modalTitle }, t("Search appearance")),
        button(t("Close"), () => dialog.close())),
      node("div", { class: "npseo-dialog-body" }, devices, result, indexNote,
        node("p", { class: "np-help" }, t("Search engines may display a different title or description.")),
        title.root, node("div", { class: "npseo-field-actions" }, variablesFor(title), titleMeasure),
        slug.root, description.root, node("div", { class: "npseo-field-actions" }, variablesFor(description), descriptionMeasure)),
      node("footer", { class: "npseo-dialog-footer" }, button(t("Done"), () => dialog.close(), { class: "np-btn np-btn--primary" })));
    const open = button(t("Edit search appearance"), () => {
      update();
      dialog.showModal();
    }, { "aria-haspopup": "dialog" });
    dialog.addEventListener("close", () => { if (open.isConnected) open.focus({ preventScroll: true }); });
    updates.push(({ preview, fields, protected: protectedContent }) => {
      updateText(previewSite, siteName || new URL(base).hostname);
      updateText(resultUrl, preview.url);
      updateText(resultTitle, preview.title || t("Search result title"));
      updateText(resultDescription, preview.description);
      resultDescription.hidden = !preview.description;
      const indexing = fields.seo_index ?? "inherit";
      const note = protectedContent ? t("Search engines cannot index password-protected content.")
        : data.siteIndexable === false ? t("The site discourages search engines from indexing its content.")
        : indexing === "noindex" || (indexing === "inherit" && rule.index === false) ? t("Indexing is disabled for this content.") : "";
      updateText(indexNote, note);
      indexNote.hidden = !note;
      title.input.placeholder = preview.titleTemplate;
      description.input.placeholder = rule.description ?? "";
      measure(titleMeasure, preview.title, 60);
      measure(descriptionMeasure, preview.description, 160);
    });
    return { open, dialog };
  }

  function measure(target, text, suggested) {
    const length = [...text].length;
    const estimatedWidth = length + units(text).han;
    const count = sprintf(t("{0} characters"), formatNumber.format(length));
    const tooLong = estimatedWidth > suggested;
    updateText(target, tooLong ? sprintf(t("{0} · May be shortened in search results"), count) : count);
    target.dataset.tone = tooLong ? "improvements" : "";
  }

  function socialPanel(network, heading, parent) {
    const title = textField(`seo_${network}_title`, network === "og" ? t("Open Graph title") : t("X title"), 300);
    const description = textField(`seo_${network}_description`, network === "og" ? t("Open Graph description") : t("X description"), 1000, { multiline: true });
    const image = textField(`seo_${network}_image`, network === "og" ? t("Open Graph image URL") : t("X image URL"), 2048, { url: true });
    const previewImage = node("img", { class: "npseo-social-image", alt: "", referrerpolicy: "no-referrer", hidden: "" });
    previewImage.addEventListener("error", () => { previewImage.hidden = true; });
    previewImage.addEventListener("load", () => { previewImage.hidden = false; });
    const previewTitle = node("strong");
    const previewDescription = node("p");
    const previewHost = node("small");
    const preview = node("div", { class: "npseo-social-preview" }, previewImage,
      node("div", { class: "npseo-social-copy" }, previewHost, previewTitle, previewDescription));
    const content = node("div", { class: "npseo-stack" }, title.root, description.root, image.root, preview);
    const group = accordion(heading, content);
    group.addEventListener("toggle", () => { if (group.open) schedule(); });
    updates.push(({ preview: search, fields, featuredMediaUrl }) => {
      const usesOpenGraph = network === "og" || Boolean(parent);
      const defaults = {
        title: (usesOpenGraph && search.expand(rule.socialTitle)) || search.title,
        description: (usesOpenGraph && search.expand(rule.socialDescription)) || search.description || search.excerpt || (usesOpenGraph ? search.expand(data.siteDescription) : ""),
      };
      const valueFor = (type, prefix) => fields[`seo_${prefix}_${type}`];
      const inheritedTitle = (parent && search.expand(valueFor("title", parent))) || defaults.title;
      const inheritedDescription = (parent && search.expand(valueFor("description", parent))) || defaults.description;
      const inheritedImage = [parent ? valueFor("image", parent) : "", usesOpenGraph ? rule.socialImage : "", featuredMediaUrl, data.defaultImage]
        .map((value) => seoUrl(value ?? "", base)?.href).find(Boolean) ?? "";
      const socialTitle = search.expand(valueFor("title", network)) || inheritedTitle;
      const socialDescription = search.expand(valueFor("description", network)) || inheritedDescription;
      const socialImage = seoUrl(valueFor("image", network) ?? "", base)?.href || inheritedImage;
      title.input.placeholder = inheritedTitle;
      description.input.placeholder = inheritedDescription;
      image.input.placeholder = inheritedImage;
      updateText(previewTitle, socialTitle || t("Social card title"));
      updateText(previewDescription, socialDescription);
      previewDescription.hidden = !socialDescription;
      updateText(previewHost, seoUrl(search.url, base)?.hostname || siteName);
      // Do not load image URLs in a collapsed panel.
      const open = group.open && !group.closest("details:not([open])");
      const url = open ? socialImage : undefined;
      if (url && previewImage.getAttribute("src") !== url) {
        previewImage.hidden = true;
        previewImage.src = url;
      } else if (!url && previewImage.hasAttribute("src")) {
        previewImage.hidden = true;
        previewImage.removeAttribute("src");
      }
    });
    return group;
  }

  function advancedPanel() {
    const controls = [
      selectField("seo_index", t("Search engine indexing"), [
        ["inherit", rule.index === false ? t("Use site default (noindex)") : t("Use site default (index)")],
        ["index", t("Allow indexing")], ["noindex", t("Prevent indexing")],
      ]),
      selectField("seo_follow", t("Follow links"), [["follow", t("Follow links")], ["nofollow", t("Do not follow links")]]),
    ];
    const directives = node("fieldset", { class: "np-fieldset npseo-stack npseo-choices" }, node("legend", {}, t("Additional robots directives")));
    const choices = [];
    for (const [value, label] of [["noimageindex", t("Do not index images")], ["noarchive", t("Do not store a cached copy")], ["nosnippet", t("Do not show a text snippet")]]) {
      const option = toggle(label, () => ctx.setField("seo_robots", choices.filter(([, control]) => control.checked).map(([key]) => key)));
      directives.append(option.root);
      choices.push([value, option.input]);
    }
    fieldUpdates.push(({ fields }) => {
      const selected = Array.isArray(fields.seo_robots) ? fields.seo_robots : [];
      for (const [value, input] of choices) input.checked = selected.includes(value);
    });
    const canonical = textField("seo_canonical", t("Canonical URL"), 2048, { url: true, canonical: true });
    const breadcrumb = textField("seo_breadcrumb", t("Breadcrumb title"), 150);
    return accordion(t("Advanced"), node("div", { class: "npseo-stack" }, ...controls, directives, canonical.root, breadcrumb.root));
  }

  function makePreview(state) {
    const plain = (value) => {
      plainText.innerHTML = value.replace(/<[^>]+>/gu, " ");
      return plainText.value.replace(/\s+/gu, " ").trim();
    };
    const separator = data.separator ?? "-";
    const categoryId = String(state.fields[data.primaryFields?.category] ?? "");
    const primaryCategory = state.terms?.category?.some((termId) => String(termId) === categoryId) ? categoryNames?.get(categoryId) : "";
    const assignedTags = (state.terms?.tag ?? []).map(String);
    for (const termId of assignedTags) {
      if (!tagNames.has(termId) && !pendingTagRequests.has(termId)) {
        void loadTagName(termId);
      }
    }
    const tags = assignedTags.map((termId) => tagNames.get(termId)).filter(Boolean).join(", ");
    const parts = { title: state.title, page: "", sep: separator, sitename: siteName, sitedesc: data.siteDescription,
      excerpt: state.excerpt, excerpt_only: state.excerpt, primary_category: primaryCategory, tags };
    const expand = (pattern) => {
      if (!pattern) return "";
      let output = plain(pattern.replace(/%%([a-z_][a-z0-9_]*)%%/giu, (_, key) => parts[key.toLowerCase()] ?? ""));
      if (separator && output.startsWith(`${separator} `)) output = output.slice(separator.length + 1);
      if (separator && output.endsWith(` ${separator}`)) output = output.slice(0, -separator.length - 1);
      return output === separator ? "" : output;
    };
    const titleTemplate = rule.title || defaultTitle;
    const title = expand(state.fields.seo_title) || expand(titleTemplate) || plain(state.title || "");
    const description = expand(state.fields.seo_description) || expand(rule.description);
    const slug = state.slug || "";
    if (state.url !== documentAddress) {
      documentAddress = state.url;
      documentAddressSlug = slug;
    }
    const address = seoUrl(state.url || "", base);
    if (address && slug && slug !== documentAddressSlug) {
      const path = address.pathname.split("/");
      const end = path.length - (path.at(-1) ? 1 : 2);
      if (path[end] === encodeURIComponent(documentAddressSlug || "")) {
        path[end] = encodeURIComponent(slug);
        address.pathname = path.join("/");
      }
    }
    const url = address?.href || (slug ? `${base.replace(/\/$/u, "")}/${encodeURIComponent(slug)}` : base);
    return { expand, title, description, url, titleTemplate, excerpt: plain(state.excerpt ?? "") };
  }

  const root = node("div", { class: "npseo-panel" });
  const search = metaPreview();
  const keyphrase = textField("seo_focus_keyphrase", t("Focus keyphrase"), 120);
  if (features.seoAnalysis !== false) {
    root.append(keyphrase.root, assessmentPanel(t("SEO analysis"), "seo", t("Add a focus keyphrase to get an SEO score.")));
  }
  if (features.readability !== false) root.append(assessmentPanel(t("Readability"), "readability", t("Add body text to see readability suggestions.")));
  if (features.seoAnalysis !== false) root.append(assessmentPanel(t("Image alt text"), "images", t("No image alt text is available for these checks.")));
  const assessmentError = node("div", { class: "npseo-assessment-error", hidden: "" });
  const assessmentErrorMessage = node("p", { class: "np-field-error", role: "alert" });
  assessmentError.append(assessmentErrorMessage, button(t("Retry"), () => assessment?.retry()));
  if (assessmentUpdates.length) root.append(assessmentError);
  if (features.inclusiveLanguage === true) root.append(analysisPanel(t("Inclusive language"), ({ body, title }) =>
    inclusiveChecks(`${title ?? ""} ${body.text}`, ctx.locale, t), t("Add text to see inclusive language suggestions.")));
  root.append(node("div", { class: "npseo-panel-action" }, search.open), search.dialog);
  if (features.metaKeywords === true) {
    const keywords = textField("seo_keywords", t("Meta keywords"), 300);
    keywords.input.placeholder = rule.keywords ?? "";
    const keywordsHelp = node("p", { class: "np-help" }, t("Separate keywords with commas. Does not affect focus keyphrase scoring."));
    root.append(node("div", { class: "npseo-stack" }, keywords.root, node("div", { class: "npseo-field-actions" }, variablesFor(keywords)), keywordsHelp));
  }
  root.append(...primaryTermFields());

  if (features.openGraph !== false || features.twitter !== false) {
    const groups = node("div", { class: "npseo-stack" });
    if (features.openGraph !== false) groups.append(socialPanel("og", t("Open Graph")));
    if (features.twitter !== false) groups.append(socialPanel("twitter", t("X"), features.openGraph !== false ? "og" : undefined));
    const social = accordion(t("Social appearance"), groups);
    social.addEventListener("toggle", schedule);
    root.append(social);
  }
  if (features.schema !== false) root.append(accordion(t("Schema"), node("div", { class: "npseo-stack" },
    selectField("seo_schema_page", t("Page schema type"), [["inherit", sprintf(t("Use site default ({0})"), rule.pageType || "WebPage")], ...values(pageTypes)]),
    selectField("seo_schema_article", t("Article schema type"), [["inherit", sprintf(t("Use site default ({0})"), rule.articleType || "None")], ...values(articleTypes)]))));

  const cornerstone = toggle(t("Mark as cornerstone content"), (checked) => ctx.setField("seo_cornerstone", checked));
  fieldUpdates.push(({ fields }) => { cornerstone.input.checked = fields.seo_cornerstone === true; });
  root.append(accordion(t("Cornerstone content"), node("div", { class: "npseo-stack" }, cornerstone.root,
    node("p", { class: "np-help" }, t("Use this for content central to your site. It gets more demanding analysis checks.")))));
  if (data.allowAdvanced) root.append(advancedPanel());

  const stats = node("dl", { class: "npseo-stats" });
  const statValues = [t("Words"), t("Han characters"), t("Reading time")].map((label) => {
    const value = node("dd");
    stats.append(node("div", {}, node("dt", {}, label), value));
    return value;
  });
  const readingEaseValue = node("dd");
  const readingEaseRow = node("div", { hidden: "" }, node("dt", {}, t("Flesch reading ease (estimate)")), readingEaseValue);
  stats.append(readingEaseRow);
  if (features.textLinkCounter === true) {
    const rows = [["outgoing", t("Outgoing internal links")], ["incoming", t("Incoming internal links")]];
    const counts = new Map(rows.map(([key, label]) => {
      const value = node("dd", {}, "—");
      stats.append(node("div", {}, node("dt", {}, label), value));
      return [key, value];
    }));
    let requested;
    fieldUpdates.push(({ id: contentId, version }) => {
      const signature = `${contentId}:${version}`;
      if (signature === requested) return;
      requested = signature;
      linkRequest?.abort();
      if (!contentId) return;
      const request = linkRequest = new AbortController();
      void view.fetch(`/api/netpress.seo-tools/v1/links/${encodeURIComponent(contentId)}`, {
        headers: { Accept: "application/json" }, cache: "no-store", signal: request.signal,
      }).then(response => response.ok ? response.json() : null).catch(() => null).then(result => {
        if (request.signal.aborted) return;
        for (const [key, value] of counts) {
          const count = result?.[key];
          updateText(value, typeof count === "number" ? formatNumber.format(count) : "—");
        }
      });
    });
  }
  let previousCopy = null;
  updates.push(({ body }) => {
    const copy = body.parts.join("\n");
    if (previousCopy === copy) return;
    previousCopy = copy;
    const { han, words } = units(body.text);
    const minutes = Math.ceil(han / 400 + words / 220);
    updateText(statValues[0], formatNumber.format(words));
    updateText(statValues[1], formatNumber.format(han));
    updateText(statValues[2], sprintf(t("{0} min"), formatNumber.format(minutes)));
    const readingEase = fleschReadingEase(body, data.siteLocale);
    readingEaseRow.hidden = readingEase === null;
    updateText(readingEaseValue, readingEase === null ? "" : formatNumber.format(readingEase));
  });
  root.append(accordion(t("Insights"), stats));
  root.append(node("p", { class: "np-help" },
    node("a", { href: "/admin/seo/preferences", target: "_blank", rel: "noopener" }, t("SEO analysis preferences"))));

  function paintAssessment({ phase, result, error }) {
    const signature = result ? JSON.stringify(result) : null;
    const preserve = assessmentSignature !== null && (signature === null || signature === assessmentSignature);
    assessmentSignature = signature ?? assessmentSignature;
    assessmentError.hidden = phase !== "error";
    updateText(assessmentErrorMessage, error ?? "");
    for (const paint of assessmentUpdates) paint(phase, result, preserve);
  }

  function update() {
    const state = ctx.get();
    for (const updater of fieldUpdates) updater(state);
    const viewState = { ...state, preview: makePreview(state), body: inspectBody(state.body, doc) };
    for (const paint of updates) paint(viewState);
  }

  function schedule() {
    if (renderFrame !== null) return;
    renderFrame = view.requestAnimationFrame(() => {
      renderFrame = null;
      update();
    });
  }

  el.append(root);
  const unsubscribe = ctx.subscribe(schedule);
  const assessment = assessmentUpdates.length ? watchAssessment(el, ctx, paintAssessment) : null;
  update();
  return () => {
    unsubscribe();
    termRequests.abort();
    linkRequest?.abort();
    assessment?.stop();
    if (renderFrame !== null) view.cancelAnimationFrame(renderFrame);
    if (search.dialog.open) search.dialog.close();
    root.remove();
  };
}
