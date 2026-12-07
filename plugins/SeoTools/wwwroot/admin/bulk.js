import { base, button, field, heading, help, input, link, node, notice, number, qualityName, query, row, safeUrl,
  select, showError, stack, statusHost, statusName, t, textarea } from "./shared.js";
import { assessmentLevelLabel, assessmentLevels, imageCheckCodes, imageCheckLabel } from "../editor/analysis.js";

function fields(tab, includeKeywords = false) {
  return tab === "social" ? [
    ["ogTitle", t("Open Graph title"), 300],
    ["ogDescription", t("Open Graph description"), 1000],
  ] : [
    ["seoTitle", t("SEO title"), 300],
    ["description", t("Meta description"), 1000],
    ...(includeKeywords ? [["keywords", t("Meta keywords"), 300]] : []),
    ["keyphrase", t("Focus keyphrase"), 120],
  ];
}

const statusValues = ["published", "draft", "pending", "future", "private"];
const qualityValues = [...assessmentLevels, "needs-attention", "noindex", "cornerstone"];
const missingFields = (tab) => tab === "social"
  ? [["missing-social-title", t("Missing social title")], ["missing-social-description", t("Missing social description")]]
  : [["missing-title", t("Missing SEO title")], ["missing-description", t("Missing meta description")]];

function getState(params, types) {
  const tab = params.get("tab") === "social" ? "social" : "search";
  const requestedFields = (params.get("field") ?? "").split(",");
  const taxonomy = params.get("taxonomy") ?? "";
  return {
    type: types.some(({ name }) => name === params.get("type")) ? params.get("type") : (types.find(({ name }) => name === "post") ?? types[0])?.name,
    tab,
    search: params.get("search") ?? "",
    status: statusValues.includes(params.get("status")) ? params.get("status") : "",
    quality: params.get("quality") === "optimized" ? "good" : qualityValues.includes(params.get("quality")) ? params.get("quality") : "",
    readability: assessmentLevels.includes(params.get("readability")) ? params.get("readability") : "",
    image: imageCheckCodes.includes(params.get("image")) ? params.get("image") : "",
    taxonomy,
    term: taxonomy && /^[1-9]\d{0,18}$/.test(params.get("term")) ? params.get("term") : "",
    field: missingFields(tab).filter(([id]) => requestedFields.includes(id)).map(([id]) => id).join(","),
    ids: [...new Set((params.get("ids") ?? "").split(",").filter((id) => /^[1-9]\d{0,18}$/.test(id)))].slice(0, 100).join(","),
    page: /^\d{1,8}$/.test(params.get("page") ?? "") ? Math.max(1, Number(params.get("page"))) : 1,
  };
}

function bulkUrl(state) {
  return `${base}/bulk${query({ ...state, tab: state.tab === "search" ? "" : state.tab, page: state.page === 1 ? "" : state.page })}`;
}

function qualityLabel(value) {
  if (value === "noindex") return t("Excluded from indexing");
  if (value === "cornerstone") return t("Cornerstone content");
  return value === "needs-attention" ? qualityName(value) : assessmentLevelLabel(value, t);
}

const qualityChoices = () => [["", t("All quality levels")], ...qualityValues.map((name) => [name, qualityLabel(name)])];

function scoreCell(level, score) {
  const label = assessmentLevelLabel(level, t);
  return node("td", { class: "seo-bulk-assessment" },
    level ? node("span", { class: "seo-bulk-score", "data-level": level }, score ? t("{0} ({1})", label, number(score)) : label) : t("Unavailable"));
}

function imageCell(checks) {
  const issues = checks?.filter(({ score }) => score < 9) ?? [];
  return node("td", { class: "seo-bulk-assessment" }, issues.length
    ? node("ul", { class: "seo-bulk-image-issues" }, issues.map(({ code, count }) => node("li", {}, t("{0} ({1})", imageCheckLabel(code, t), number(count)))))
    : checks?.length ? t("No issues") : checks ? t("Not applicable") : t("Unavailable"));
}

function resultText(result) {
  switch (result.status) {
    case "conflict": return t("This content changed elsewhere. Review the latest values before retrying.");
    case "forbidden": return t("You do not have permission to edit this content.");
    case "missing": return t("This content is no longer available.");
    case "invalid": return result.message ? t(result.message) : t("One or more field values are invalid.");
    default: return result.message ? t(result.message) : t("The item could not be saved.");
  }
}

function editingGuide(app) {
  const key = `netpress.seo-tools.bulk-guide:${app.data.site.url}:${app.ctx.user.id}`;
  let open = true;
  try {
    open = localStorage.getItem(key) !== "seen";
    if (open) localStorage.setItem(key, "seen");
  } catch { /* Browser storage is optional. */ }
  return node("details", { class: "np-box np-box--flat seo-bulk-guide", open },
    node("summary", {}, t("How to use the bulk editor")),
    node("div", { class: "np-box__body" }, node("ol", {},
      node("li", {}, t("Choose a content type, then filter by search text, SEO or readability.")),
      node("li", {}, t("Edit the search fields or switch to social appearance. Open an item to review suggestions in the editor.")),
      node("li", {}, t("Save all changes or select the rows you want to save.")))));
}

export function bulkPage(app) {
  const settings = app.data.settings;
  const canKeyphrase = settings?.features?.seoAnalysis !== false;
  const canKeywords = settings?.features?.metaKeywords === true;
  const types = (app.data.types ?? []).filter(({ name }) => settings?.contentTypes?.[name]?.controls !== false);
  if (!types.length) return stack(heading(t("Bulk editor")), notice(t("No content types are available for bulk editing.")));
  const root = node("div", { class: "seo-sidebar-layout seo-bulk" });
  const state = getState(app.url.searchParams, types);
  const selected = new Set();
  const seenInScope = new Set();
  const drafts = new Map();
  const status = statusHost();
  const content = node("div", { class: "seo-stack" });
  const nav = node("aside", { class: "seo-sidebar" });
  const toolbar = node("div");
  const saveActions = row();
  const saveAll = button(t("Save all changes"), () => void save(false), { class: "np-btn np-btn--primary" });
  const saveSelected = button(t("Save selected"), () => void save(true));
  const discard = button(t("Discard changes"), () => {
    if (!window.confirm(t("Discard all unsaved changes?"))) return;
    drafts.clear();
    status.replaceChildren();
    renderRows();
  });
  saveActions.append(saveAll, saveSelected, discard);
  const counts = node("span", { class: "seo-muted", "aria-live": "polite" });
  const pane = stack(heading(t("Bulk editor")), editingGuide(app), toolbar, status,
    node("div", { class: "seo-bulk-actions" }, counts, saveActions), content);
  root.append(nav, pane);
  let response;
  let loading;
  let saving = false;
  let headerCheck;
  let currentRows = [];

  app.onRouteUpdate?.((nextUrl) => {
    updateState(getState(nextUrl.searchParams, types));
    renderFilters();
    void load();
  });
  app.setBeforeNavigate?.((targetUrl) => {
    if (!drafts.size) return true;
    if (targetUrl.pathname.replace(/\/+$/, "") === `${base}/bulk`) return true;
    return window.confirm(t("Discard all unsaved changes?"));
  });
  addEventListener("beforeunload", (event) => {
    if (!drafts.size) return;
    event.preventDefault();
    event.returnValue = "";
  }, { signal: app.signal });

  function updateState(values) {
    if ("ids" in values && values.ids !== state.ids) {
      for (const id of seenInScope) selected.delete(id);
      seenInScope.clear();
    }
    Object.assign(state, values);
  }

  function change(values, focus) {
    if (saving) return;
    updateState(values);
    const url = bulkUrl(state);
    if (location.pathname + location.search !== url) {
      if (app.pushHistory) app.pushHistory(url);
      else history.pushState(history.state, "", url);
    }
    renderFilters();
    if (focus) root.querySelector(focus)?.focus();
    void load();
  }

  function navigate(label, values, attrs = {}, focus) {
    const href = bulkUrl({ ...state, ...values });
    return link(label, href, { ...attrs, onClick(event) {
      if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
      event.preventDefault();
      change(values, focus);
    } });
  }

  function renderFilters() {
    nav.replaceChildren(node("nav", { class: "seo-side-nav", "aria-label": t("Bulk editor content types") },
      node("h3", { class: "seo-nav-heading" }, t("Content types")),
      node("ul", {}, types.map(({ name, label }) => node("li", {},
        navigate(label, name === state.type ? {} : { type: name, page: 1, taxonomy: "", term: "", ids: "" },
          { "aria-current": state.type === name ? "page" : null }, '.seo-side-nav a[aria-current="page"]'))))));
    const tabs = node("nav", { class: "np-tabs np-tabs--line seo-tabs", role: "tablist", "aria-label": t("Metadata fields") },
      [["search", t("Search appearance")], ["social", t("Social appearance")]].map(([tab, label]) =>
        navigate(label, tab === state.tab ? {} : { tab, field: "", page: state.field ? 1 : state.page },
          {
            class: `np-tabs__item${state.tab === tab ? " is-current" : ""}`,
            role: "tab",
            "aria-selected": state.tab === tab ? "true" : "false",
            tabIndex: state.tab === tab ? 0 : -1,
            "aria-current": state.tab === tab ? "page" : null,
          }, '.seo-bulk-toolbar .np-tabs a[aria-current="page"]')));
    tabs.addEventListener("keydown", (event) => {
      const tabEls = [...tabs.querySelectorAll('[role="tab"]')];
      const idx = tabEls.indexOf(event.target);
      if (idx < 0 || tabEls.length === 0) return;
      let next = idx;
      if (event.key === "ArrowRight") next = (idx + 1) % tabEls.length;
      else if (event.key === "ArrowLeft") next = (idx - 1 + tabEls.length) % tabEls.length;
      else if (event.key === "Home") next = 0;
      else if (event.key === "End") next = tabEls.length - 1;
      else return;
      event.preventDefault();
      const targetTab = next === 0 ? "search" : "social";
      change(targetTab === state.tab ? {} : { tab: targetTab, field: "", page: state.field ? 1 : state.page },
        '.seo-bulk-toolbar .np-tabs a[aria-current="page"]');
    });
    const search = input("search", state.search, { type: "search" });
    const status = select("status", state.status, [["", t("All statuses")], ...statusValues.map((name) => [name, statusName(name)])]);
    const quality = select("quality", state.quality, qualityChoices());
    const readability = select("readability", state.readability,
      [["", t("All readability levels")], ...assessmentLevels.map((name) => [name, assessmentLevelLabel(name, t)])]);
    const image = select("image", state.image,
      [["", t("All image alt text results")], ...imageCheckCodes.map((code) => [code, imageCheckLabel(code, t)])]);
    const missing = missingFields(state.tab).map(([id, label]) => node("label", { class: "np-check" },
      input("field", id, { class: "", type: "checkbox", checked: state.field.split(",").includes(id) }),
      node("span", { class: "np-check__text" }, label)));
    const apply = button(t("Apply filters"), undefined, { class: "np-btn np-btn--primary seo-bulk-apply", type: "submit" });
    const form = node("form", { class: "seo-filters", onSubmit(event) {
      event.preventDefault();
      const field = new FormData(form).getAll("field").join(",");
      change({ search: search.value.trim(), status: status.value, quality: quality.value,
        readability: readability.value, image: image.value, field, page: 1 }, ".seo-bulk-apply");
    } },
    field(t("Search content"), search), field(t("Status"), status), field(t("SEO score"), quality),
    field(t("Readability score"), readability), field(t("Image alt text issues"), image),
    node("fieldset", { class: "seo-missing-fields" }, node("legend", { class: "np-label" }, t("Missing fields")), missing), apply);
    const activeTaxonomy = app.data.taxonomies?.find(({ name }) => name === state.taxonomy)?.label ?? state.taxonomy;
    const scope = state.ids || state.taxonomy ? row(
      state.ids && navigate(t("Clear content selection filter"), { ids: "", page: 1 }, { class: "np-btn" }, ".seo-bulk-apply"),
      state.taxonomy && navigate(t("Clear taxonomy filter ({0})", activeTaxonomy), { taxonomy: "", term: "", page: 1 }, { class: "np-btn" }, ".seo-bulk-apply"),
    ) : null;
    toolbar.className = "seo-bulk-toolbar";
    toolbar.replaceChildren(tabs, form, ...(scope ? [scope] : []));
  }

  function updateControls() {
    saveAll.disabled = saving || !drafts.size;
    saveSelected.disabled = saving || ![...drafts.keys()].some((id) => selected.has(id));
    discard.disabled = saving || !drafts.size;
    counts.textContent = t("{0} selected · {1} with unsaved changes", number(selected.size), number(drafts.size));
    if (headerCheck) {
      const count = currentRows.filter(({ id }) => selected.has(id)).length;
      headerCheck.checked = count > 0 && count === currentRows.length;
      headerCheck.indeterminate = count > 0 && count !== currentRows.length;
    }
  }

  function updateDraft(item, key, value, stateHost, tr) {
    const draft = drafts.get(item.id) ?? { id: item.id, title: item.title, version: item.version, values: {}, original: { ...item } };
    if (value === (draft.original[key] ?? "") && !draft.result) delete draft.values[key];
    else draft.values[key] = value;
    if (Object.keys(draft.values).length) drafts.set(item.id, draft);
    else drafts.delete(item.id);
    renderDraftStatus(item, stateHost);
    tr.classList.toggle("seo-has-draft", drafts.has(item.id));
    updateControls();
  }

  function renderDraftStatus(item, host) {
    const draft = drafts.get(item.id);
    if (!draft) { host.replaceChildren(); return; }
    const stale = draft.version !== item.version;
    const action = stale ? button(t("Use latest version for this draft"), () => {
      draft.version = item.version;
      draft.original = { ...item };
      delete draft.result;
      for (const key of Object.keys(draft.values)) if (draft.values[key] === (item[key] ?? "")) delete draft.values[key];
      if (!Object.keys(draft.values).length) drafts.delete(item.id);
      renderRows();
    }) : null;
    host.replaceChildren(
      draft.result || stale ? notice(resultText(draft.result ?? { status: "conflict" }), "warning") : null,
      stale ? node("details", { class: "seo-conflict" },
        node("summary", {}, t("Review latest values")),
        node("dl", { class: "seo-metrics" }, [...fields("search", true), ...fields("social")]
          .filter(([key]) => key in draft.values)
          .map(([key, label]) => [node("dt", {}, label), node("dd", {}, item[key] || t("Empty"))])),
        action) : null);
  }

  function renderRows() {
    content.replaceChildren();
    currentRows = response?.items ?? [];
    headerCheck = null;
    updateControls();
    if (!response) return;
    if (!currentRows.length) {
      content.append(notice(t("No content matches these filters.")));
    } else {
      const columns = fields(state.tab, canKeywords);
      const controlRows = [];
      headerCheck = input("selection", "", { class: "", type: "checkbox", "aria-label": t("Select all rows on this page"),
        onChange(event) {
          for (const [item, control, tr] of controlRows) {
            if (event.target.checked) selected.add(item.id); else selected.delete(item.id);
            control.checked = event.target.checked;
            tr.classList.toggle("is-selected", control.checked);
          }
          updateControls();
        },
      });
      const head = node("thead", {}, node("tr", {},
        node("th", { scope: "col", class: "np-col-check" }, headerCheck),
        node("th", { scope: "col" }, t("Content")), columns.map(([, label]) => node("th", { scope: "col" }, label)),
        [t("SEO score"), t("Readability score"), t("Image alt text issues")].map((label) => node("th", { scope: "col" }, label))));
      const body = node("tbody", {}, currentRows.map((item) => {
        const tr = node("tr", {});
        const draftStatus = statusHost();
        renderDraftStatus(item, draftStatus);
        const checked = selected.has(item.id);
        tr.classList.toggle("is-selected", checked);
        tr.classList.toggle("seo-has-draft", drafts.has(item.id));
        const control = input("selection", "", { type: "checkbox", class: "", checked, "aria-label": t("Select {0}", item.title), onChange(event) {
          if (event.target.checked) selected.add(item.id); else selected.delete(item.id);
          tr.classList.toggle("is-selected", event.target.checked);
          updateControls();
        } });
        controlRows.push([item, control, tr]);
        const editUrl = safeUrl(item.editUrl, true);
        const url = safeUrl(item.url);
        const assessment = item.assessment?.contentVersion === item.version ? item.assessment : null;
        tr.append(node("td", { class: "np-col-check" }, control),
          node("th", { scope: "row", class: "seo-bulk-item" }, node("strong", {}, editUrl ? link(item.title, editUrl) : item.title),
            node("span", { class: "seo-muted" }, statusName(item.status), item.cornerstone ? ` · ${t("Cornerstone content")}` : ""),
            url ? link(t("View"), url) : null, draftStatus),
          ...columns.map(([key, label, maxLength]) => {
            const draft = drafts.get(item.id);
            const attrs = { maxLength, readOnly: key === "keyphrase" && !canKeyphrase, "aria-label": t("{0} — {1}", label, item.title) };
            const value = draft?.values[key] ?? item[key] ?? "";
            const field = maxLength === 1000 ? textarea(key, value, { ...attrs, rows: 2 }) : input(key, value, attrs);
            field.addEventListener("input", () => { updateDraft(item, key, field.value, draftStatus, tr); });
            return node("td", { class: "seo-bulk-cell" }, field);
          }),
          scoreCell(assessment?.seoLevel, assessment?.seoScore),
          scoreCell(assessment?.readabilityLevel, assessment?.readabilityScore),
          imageCell(assessment?.images));
        return tr;
      }));
      const table = node("table", { class: "np-table np-table--plain seo-bulk-table" }, head, body);
      const wrapped = node("div", { class: "np-table-wrap", tabIndex: 0, "aria-label": t("Bulk metadata table"), role: "region" }, table);
      if (!canKeyphrase && state.tab === "search") {
        content.append(help(t("Focus keyphrases are read-only because SEO analysis is disabled.")));
      }
      content.append(node("div", { class: "np-card" }, wrapped));
    }
    const last = Math.max(1, Math.ceil(response.total / (response.pageSize || 1)));
    const page = response.page ?? state.page;
    const pager = node("nav", { class: "seo-pagination", "aria-label": t("Content pages") },
      node("span", {}, t("Page {0} of {1} · {2} items", number(page), number(last), number(response.total))),
      row(page > 1 ? navigate(t("Previous page"), { page: page - 1 }, { class: "np-btn" }) : null,
        page < last ? navigate(t("Next page"), { page: page + 1 }, { class: "np-btn" }) : null));
    content.append(pager);
    updateControls();
  }

  async function load() {
    loading?.abort();
    const request = new AbortController();
    loading = request;
    const { type, page, search, status, quality, readability, image, taxonomy, term, field, ids } = state;
    response = null;
    content.replaceChildren(notice(t("Loading…")));
    try {
      const result = await app.request(`/bulk${query({ type, page, search, status, quality, readability, image, taxonomy, term, field, ids })}`, { signal: request.signal });
      if (app.disposed || request.signal.aborted) return;
      if (ids) {
        for (const { id } of result.items) {
          if (seenInScope.has(id)) continue;
          seenInScope.add(id);
          selected.add(id);
        }
      }
      response = result;
      renderRows();
    } catch (error) {
      if (!app.disposed && !request.signal.aborted) showError(content, error, load);
    } finally {
      if (loading === request) loading = null;
    }
  }

  async function save(onlySelected) {
    if (saving) return;
    const pending = [...drafts.values()].filter((draft) => (!onlySelected || selected.has(draft.id)) && draft.result?.status !== "conflict");
    if (!pending.length) {
      status.replaceChildren(notice(t("Review conflicting items before retrying."), "warning"));
      return;
    }
    saving = true;
    updateControls();
    const visible = content.querySelectorAll("input,textarea,button");
    for (const control of visible) control.disabled = true;
    status.replaceChildren(notice(t("Saving changes…")));
    let saved = 0;
    try {
      for (let index = 0; index < pending.length; index += 50) {
        const batch = pending.slice(index, index + 50);
        const result = await app.request("/bulk", { method: "POST", body: { items: batch.map(({ id, version, values }) => ({ id, version, ...values })) } });
        if (app.disposed) return;
        for (const draft of batch) {
          const item = result.items.find(({ id }) => id === draft.id);
          if (item?.status === "saved") {
            drafts.delete(draft.id);
            saved += 1;
            const current = response?.items.find(({ id }) => id === draft.id);
            if (current) Object.assign(current, draft.values, { version: item.version ?? current.version });
          } else {
            draft.result = item ?? { status: "unknown" };
          }
        }
      }
      const failures = pending.filter((draft) => drafts.has(draft.id) && draft.result);
      const unavailable = failures.length > 0;
      status.replaceChildren(notice(t("{0} items saved.", number(saved)), unavailable ? "warning" : "success"),
        unavailable ? node("ul", { class: "seo-list" }, failures.map((draft) => node("li", {}, node("strong", {}, draft.title), help(resultText(draft.result))))) : null);
      await load();
    } catch (error) {
      if (!app.disposed) {
        showError(status, error);
        if (saved) status.prepend(notice(t("{0} items saved.", number(saved)), "success"));
        renderRows();
      }
    } finally {
      saving = false;
      if (!app.disposed) updateControls();
    }
  }

  renderFilters();
  updateControls();
  void load();
  return root;
}
