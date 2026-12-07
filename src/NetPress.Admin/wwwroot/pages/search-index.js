import { apiFetch, createLocalizer, isAbortError } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress");
const t = (key, ...args) => localizer.sprintf(localizer.__(key), ...args);

function node(tag, className, text) {
  const el = document.createElement(tag);
  if (className) el.className = className;
  if (text !== undefined && text !== null) el.textContent = String(text);
  return el;
}

function makeButton(label, variant = "", type = "button") {
  const cls = variant ? `np-btn np-btn--${variant}` : "np-btn";
  const btn = node("button", cls, label);
  btn.type = type;
  btn.dataset.npLabel = label;
  return btn;
}

function setButtonLoading(btn, loading, loadingLabel = "") {
  const orig = btn.dataset.npLabel ?? btn.textContent ?? "";
  if (loading) {
    if (!btn.classList.contains("is-loading")) {
      const rect = btn.getBoundingClientRect();
      if (rect.width > 0) btn.style.minWidth = `${Math.ceil(rect.width)}px`;
    }
    btn.disabled = true;
    btn.classList.add("is-loading");
    btn.setAttribute("aria-busy", "true");
    const spinner = node("span", "np-spinner");
    spinner.setAttribute("aria-hidden", "true");
    btn.replaceChildren(spinner, document.createTextNode(loadingLabel || orig));
  } else {
    btn.classList.remove("is-loading");
    btn.removeAttribute("aria-busy");
    btn.style.minWidth = "";
    btn.textContent = orig;
    btn.disabled = false;
  }
}

function providerLabel(name) {
  if (!name) return t("SearchIndex.Unknown");
  const key = String(name).toLowerCase();
  if (key === "database") return t("SearchIndex.ProviderDatabase");
  if (key === "meilisearch") return t("SearchIndex.ProviderMeilisearch");
  return String(name);
}

function contentTypeLabel(type) {
  if (!type) return "";
  const key = String(type).toLowerCase();
  if (key === "post") return t("SearchIndex.TypePost");
  if (key === "page") return t("SearchIndex.TypePage");
  return String(type);
}

function formatCompactTime(iso, locale) {
  if (!iso) return { text: t("SearchIndex.Never"), title: "" };
  try {
    const date = new Date(iso);
    if (Number.isNaN(date.getTime())) return { text: t("SearchIndex.Never"), title: "" };
    const pad = (n) => String(n).padStart(2, "0");
    const short = `${pad(date.getMonth() + 1)}-${pad(date.getDate())} ${pad(date.getHours())}:${pad(date.getMinutes())}`;
    return { text: short, title: date.toLocaleString(locale) };
  } catch {
    return { text: String(iso), title: String(iso) };
  }
}

export default function mount(root, ctx) {
  const controller = new AbortController();
  const { signal } = controller;
  const locale = ctx?.locale || localizer.currentLocale() || undefined;

  root.replaceChildren();
  const outerClass = root.closest(".np-admin-page")
    ? "np-admin-stack np-search-index"
    : "np-admin-page np-search-index";
  const page = node("div", outerClass);

  const statusBar = node("div", "np-admin-status");
  statusBar.setAttribute("aria-live", "polite");
  page.append(statusBar);

  const setStatus = (tone, message) => {
    statusBar.replaceChildren();
    if (!message) return;
    const alert = node("div", `np-inline-alert np-inline-alert--${tone}`);
    alert.setAttribute("role", tone === "danger" ? "alert" : "status");
    alert.textContent = message;
    statusBar.append(alert);
  };

  // 卡片 1：索引状态与维护
  const overviewCard = node("section", "np-card");
  const overviewHead = node("div", "np-card__head");
  const healthBadge = node("span", "np-badge", t("SearchIndex.Loading"));
  overviewHead.append(
    node("h2", "np-card__title", t("SearchIndex.OverviewTitle")),
    healthBadge,
  );

  const overviewBody = node("div", "np-card__body");
  const kpiGrid = node("div", "np-kpi-grid");

  const makeKpi = (label) => {
    const kpi = node("div", "np-kpi");
    const lbl = node("div", "np-kpi__label", label);
    const val = node("div", "np-kpi__value", t("SearchIndex.Unknown"));
    const sub = node("div", "np-kpi__sub", "");
    kpi.append(lbl, val, sub);
    kpiGrid.append(kpi);
    return { val, sub };
  };

  const kpiEngine = makeKpi(t("SearchIndex.ActiveEngine"));
  const kpiDocs = makeKpi(t("SearchIndex.IndexedDocs"));
  const kpiSync = makeKpi(t("SearchIndex.SyncMode"));
  const kpiRebuilt = makeKpi(t("SearchIndex.LastRebuild"));

  const healthAlert = node("div", "np-inline-alert np-inline-alert--warning");
  healthAlert.setAttribute("role", "status");
  healthAlert.hidden = true;

  const actions = node("div", "np-card-actions");
  const btnRebuild = makeButton(t("SearchIndex.RebuildNow"), "primary");
  const btnQueue = makeButton(t("SearchIndex.EnqueueRebuild"));
  const btnRefresh = makeButton(t("SearchIndex.Refresh"));
  actions.append(btnRebuild, btnQueue, btnRefresh);

  overviewBody.append(kpiGrid, healthAlert, actions);
  overviewCard.append(overviewHead, overviewBody);
  page.append(overviewCard);

  // 卡片 2：搜索预览
  const previewCard = node("section", "np-card");
  const previewHead = node("div", "np-card__head");
  previewHead.append(node("h2", "np-card__title", t("SearchIndex.SandboxTitle")));

  const previewBody = node("div", "np-card__body");
  const previewForm = node("form", "np-search-index__bar");
  const queryInput = node("input", "np-input");
  queryInput.type = "search";
  queryInput.id = "np-search-preview-query";
  queryInput.name = "query";
  queryInput.placeholder = t("SearchIndex.QueryPlaceholder");
  queryInput.setAttribute("aria-label", t("SearchIndex.SandboxTitle"));
  const btnSearch = makeButton(t("SearchIndex.RunSearch"), "primary", "submit");
  btnSearch.disabled = true;
  previewForm.append(queryInput, btnSearch);

  const summaryLine = node("p", "np-help np-search-index__summary");
  summaryLine.hidden = true;

  const hitsContainer = node("div", "np-search-index__hits");
  hitsContainer.hidden = true;

  previewBody.append(previewForm, summaryLine, hitsContainer);
  previewCard.append(previewHead, previewBody);
  page.append(previewCard);
  root.append(page);

  let overviewBusy = false;
  let searchBusy = false;

  const syncSearchButton = () => {
    if (!searchBusy) {
      btnSearch.disabled = queryInput.value.trim().length === 0;
    }
  };

  const setOverviewBusy = (busy, activeBtn = null, loadingText = "") => {
    overviewBusy = busy;
    for (const btn of [btnRebuild, btnQueue, btnRefresh]) {
      if (busy && btn === activeBtn) {
        setButtonLoading(btn, true, loadingText);
      } else if (!busy && btn.classList.contains("is-loading")) {
        setButtonLoading(btn, false);
      } else {
        btn.disabled = busy;
      }
    }
  };

  const renderStatus = (data) => {
    const isDatabase = String(data.provider || "").toLowerCase() === "database";
    healthBadge.className = data.healthy ? "np-badge np-badge--success" : "np-badge np-badge--danger";
    healthBadge.textContent = data.healthy ? t("SearchIndex.Healthy") : t("SearchIndex.Unhealthy");

    kpiEngine.val.textContent = providerLabel(data.provider);
    kpiEngine.sub.textContent = isDatabase
      ? t("SearchIndex.ProviderNativeSub")
      : t("SearchIndex.ProviderExternalSub");

    const countText = data.documentCount === null || data.documentCount === undefined
      ? t("SearchIndex.Unknown")
      : Number(data.documentCount).toLocaleString(locale);
    kpiDocs.val.textContent = countText;
    kpiDocs.sub.textContent = data.lastRebuildIndexed !== null && data.lastRebuildIndexed !== undefined
      ? t("SearchIndex.LastRebuildIndexedSub", Number(data.lastRebuildIndexed).toLocaleString(locale))
      : t("SearchIndex.IndexedDocsSub");

    kpiSync.val.textContent = data.supportsTransactionalIndexing
      ? t("SearchIndex.SyncRealtime")
      : t("SearchIndex.SyncAsync");
    const features = [
      data.supportsSnippets ? t("SearchIndex.CapSnippets") : null,
      data.supportsTypoTolerance ? t("SearchIndex.CapTypo") : null,
      data.supportsSuggestions ? t("SearchIndex.CapSuggestions") : null,
    ].filter(Boolean);
    kpiSync.sub.textContent = features.length > 0 ? features.join(" · ") : t("SearchIndex.SyncDefaultSub");

    const rebuilt = formatCompactTime(data.lastRebuiltAt, locale);
    kpiRebuilt.val.textContent = rebuilt.text;
    if (rebuilt.title) kpiRebuilt.val.title = rebuilt.title;
    else kpiRebuilt.val.removeAttribute("title");
    kpiRebuilt.sub.textContent = data.lastRebuildElapsedMs !== null && data.lastRebuildElapsedMs !== undefined
      ? t("SearchIndex.LastRebuildElapsed", data.lastRebuildElapsedMs)
      : t("SearchIndex.LastRebuildHint");

    if (!data.healthy && data.message) {
      healthAlert.textContent = data.message;
      healthAlert.hidden = false;
    } else {
      healthAlert.textContent = "";
      healthAlert.hidden = true;
    }
  };

  const loadStatus = async ({ clearNotice = false, showSpinner = false } = {}) => {
    if (clearNotice) setStatus("", "");
    if (showSpinner) setOverviewBusy(true, btnRefresh, t("SearchIndex.Refreshing"));
    try {
      const data = await apiFetch(ctx, "/api/v1/admin/search/status", { signal });
      renderStatus(data);
    } catch (err) {
      if (!isAbortError(err)) {
        healthBadge.className = "np-badge np-badge--danger";
        healthBadge.textContent = t("SearchIndex.Unhealthy");
        setStatus("danger", err?.message || t("SearchIndex.LoadFailed"));
      }
    } finally {
      if (showSpinner) setOverviewBusy(false);
    }
  };

  const runRebuild = async (asyncMode) => {
    if (overviewBusy) return;
    const triggerBtn = asyncMode ? btnQueue : btnRebuild;
    const loadingText = asyncMode ? t("SearchIndex.Queueing") : t("SearchIndex.Rebuilding");
    setOverviewBusy(true, triggerBtn, loadingText);
    setStatus("", "");
    try {
      const url = asyncMode ? "/api/v1/admin/search/rebuild?async=true" : "/api/v1/admin/search/rebuild";
      const data = await apiFetch(ctx, url, { method: "POST", signal });
      if (data.queued) {
        setStatus("info", t("SearchIndex.QueuedOk"));
      } else {
        setStatus("success", t("SearchIndex.RebuiltOk", data.indexed, data.skipped, data.elapsedMs));
      }
      await loadStatus({ clearNotice: false, showSpinner: false });
    } catch (err) {
      if (!isAbortError(err)) {
        setStatus("danger", err?.message || t("SearchIndex.ActionFailed"));
      }
    } finally {
      setOverviewBusy(false);
    }
  };

  btnRebuild.addEventListener("click", () => void runRebuild(false), { signal });
  btnQueue.addEventListener("click", () => void runRebuild(true), { signal });
  btnRefresh.addEventListener("click", () => void loadStatus({ clearNotice: true, showSpinner: true }), { signal });
  queryInput.addEventListener("input", syncSearchButton, { signal });

  previewForm.addEventListener("submit", async (e) => {
    e.preventDefault();
    const q = queryInput.value.trim();
    if (!q || searchBusy) return;
    searchBusy = true;
    setButtonLoading(btnSearch, true, t("SearchIndex.Searching"));
    hitsContainer.replaceChildren();
    hitsContainer.hidden = true;
    summaryLine.hidden = true;
    setStatus("", "");
    try {
      const data = await apiFetch(ctx, "/api/v1/admin/search/test", {
        method: "POST",
        body: { query: q, pageSize: 10 },
        signal,
      });
      summaryLine.textContent = t("SearchIndex.SummaryHits", Number(data.total || 0).toLocaleString(locale), data.elapsedMs ?? 0);
      summaryLine.hidden = false;
      hitsContainer.hidden = false;

      if (!data.hits || data.hits.length === 0) {
        const empty = node("div", "np-empty np-empty--compact");
        empty.append(node("div", "np-empty__title", t("SearchIndex.EmptyHits")));
        hitsContainer.append(empty);
      } else {
        for (const hit of data.hits) {
          const item = node("article", "np-search-index__hit");
          const head = node("div", "np-search-index__hit-head");
          if (hit.url) {
            const link = node("a", "np-search-index__hit-title", hit.title);
            link.href = hit.url;
            link.target = "_blank";
            link.rel = "noopener";
            head.append(link);
          } else {
            head.append(node("span", "np-search-index__hit-title", hit.title));
          }
          const meta = node("div", "np-search-index__meta");
          if (hit.type) {
            meta.append(node("span", "np-badge", contentTypeLabel(hit.type)));
          }
          const formattedScore = Number.isFinite(hit.score)
            ? Number(hit.score).toFixed(2).replace(/\.?0+$/, "")
            : String(hit.score);
          meta.append(node("span", "np-badge np-badge--info", t("SearchIndex.ScoreLabel", formattedScore)));
          head.append(meta);
          item.append(head);
          if (hit.snippet) {
            item.append(node("p", "np-search-index__hit-snippet", hit.snippet));
          }
          hitsContainer.append(item);
        }
      }
    } catch (err) {
      if (!isAbortError(err)) {
        setStatus("danger", err?.message || t("SearchIndex.ActionFailed"));
      }
    } finally {
      searchBusy = false;
      setButtonLoading(btnSearch, false);
      syncSearchButton();
    }
  }, { signal });

  void loadStatus();
  const panel = root.closest('[role="tabpanel"]');
  if (panel) {
    panel.addEventListener("np:tab-activated", () => {
      void loadStatus({ clearNotice: false, showSpinner: false });
    }, { signal });
  }

  return () => {
    controller.abort();
    root.replaceChildren();
  };
}
