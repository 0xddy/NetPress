import { apiFetch, createLocalizer, isAbortError } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress");
const t = (key, ...args) => localizer.sprintf(localizer.__(key), ...args);

function createEl(tag, className, text) {
  const el = document.createElement(tag);
  if (className) el.className = className;
  if (text !== undefined && text !== null) el.textContent = String(text);
  return el;
}

export default function mount(root, ctx) {
  const controller = new AbortController();
  const { signal } = controller;

  root.textContent = "";
  const page = createEl("div", "np-admin-page");
  const statusBar = createEl("div", "np-admin-status");
  statusBar.setAttribute("role", "status");
  statusBar.setAttribute("aria-live", "polite");
  page.appendChild(statusBar);

  const setStatus = (tone, message) => {
    statusBar.textContent = "";
    if (!message) return;
    const alert = createEl("div", `np-inline-alert np-inline-alert--${tone}`);
    alert.textContent = message;
    statusBar.appendChild(alert);
  };

  // 概览与索引操作卡片
  const overviewCard = createEl("section", "np-card");
  const overviewHead = createEl("div", "np-card__header");
  overviewHead.appendChild(createEl("h2", "np-card__title", t("SearchIndex.OverviewTitle")));
  overviewCard.appendChild(overviewHead);

  const overviewBody = createEl("div", "np-card__body np-admin-stack");
  overviewBody.appendChild(createEl("p", "np-muted", t("SearchIndex.OverviewHint")));

  const kpiGrid = createEl("div", "np-kpi-grid");
  const makeKpi = (label) => {
    const kpi = createEl("div", "np-kpi");
    const val = createEl("div", "np-kpi__value", "—");
    const lbl = createEl("div", "np-kpi__label", label);
    kpi.append(val, lbl);
    kpiGrid.appendChild(kpi);
    return val;
  };
  const kpiEngine = makeKpi(t("SearchIndex.ActiveEngine"));
  const kpiHealth = makeKpi(t("SearchIndex.HealthStatus"));
  const kpiDocs = makeKpi(t("SearchIndex.IndexedDocs"));
  const kpiRebuilt = makeKpi(t("SearchIndex.LastRebuild"));
  overviewBody.appendChild(kpiGrid);

  const capsRow = createEl("div", "np-search-index__caps");
  overviewBody.appendChild(capsRow);

  const healthMessage = createEl("p", "np-muted");
  healthMessage.hidden = true;
  overviewBody.appendChild(healthMessage);

  const actions = createEl("div", "np-card-actions");
  const btnRebuild = createEl("button", "np-btn np-btn--primary", t("SearchIndex.RebuildNow"));
  btnRebuild.type = "button";
  const btnQueue = createEl("button", "np-btn", t("SearchIndex.EnqueueRebuild"));
  btnQueue.type = "button";
  const btnRefresh = createEl("button", "np-btn", t("SearchIndex.Refresh"));
  btnRefresh.type = "button";
  actions.append(btnRebuild, btnQueue, btnRefresh);
  overviewBody.appendChild(actions);

  overviewCard.appendChild(overviewBody);
  page.appendChild(overviewCard);

  // 全文检索沙盒卡片
  const sandboxCard = createEl("section", "np-card");
  const sandboxHead = createEl("div", "np-card__header");
  sandboxHead.appendChild(createEl("h2", "np-card__title", t("SearchIndex.SandboxTitle")));
  sandboxCard.appendChild(sandboxHead);

  const sandboxBody = createEl("div", "np-card__body np-admin-stack");
  sandboxBody.appendChild(createEl("p", "np-muted", t("SearchIndex.SandboxHint")));

  const sandboxForm = createEl("form", "np-search-index__query");
  const queryInput = createEl("input", "np-input");
  queryInput.type = "search";
  queryInput.name = "query";
  queryInput.placeholder = t("SearchIndex.QueryPlaceholder");
  queryInput.setAttribute("aria-label", t("SearchIndex.SandboxTitle"));
  const btnSearch = createEl("button", "np-btn np-btn--primary", t("SearchIndex.RunSearch"));
  btnSearch.type = "submit";
  sandboxForm.append(queryInput, btnSearch);
  sandboxBody.appendChild(sandboxForm);

  const summaryLine = createEl("p", "np-muted");
  summaryLine.hidden = true;
  sandboxBody.appendChild(summaryLine);

  const hitsContainer = createEl("div", "np-search-index__hits");
  sandboxBody.appendChild(hitsContainer);

  sandboxCard.appendChild(sandboxBody);
  page.appendChild(sandboxCard);
  root.appendChild(page);

  const formatTime = (iso) => {
    if (!iso) return t("SearchIndex.Never");
    try {
      const date = new Date(iso);
      return Number.isNaN(date.getTime()) ? t("SearchIndex.Never") : date.toLocaleString(ctx?.locale || localizer.currentLocale());
    } catch {
      return iso;
    }
  };

  const renderStatus = (data) => {
    kpiEngine.textContent = data.provider || "—";
    kpiHealth.textContent = data.healthy ? t("SearchIndex.Healthy") : t("SearchIndex.Unhealthy");
    kpiDocs.textContent = data.documentCount === null || data.documentCount === undefined
      ? t("SearchIndex.Unknown")
      : String(data.documentCount);
    kpiRebuilt.textContent = formatTime(data.lastRebuiltAt);

    capsRow.textContent = "";
    const badges = [
      data.supportsTransactionalIndexing ? t("SearchIndex.CapTransactional") : t("SearchIndex.CapAsyncJobs"),
      data.supportsSnippets ? t("SearchIndex.CapSnippets") : null,
      data.supportsSuggestions ? t("SearchIndex.CapSuggestions") : null,
      data.supportsTypoTolerance ? t("SearchIndex.CapTypo") : null,
    ].filter(Boolean);
    for (const label of badges) {
      capsRow.appendChild(createEl("span", "np-badge", label));
    }

    if (data.message) {
      healthMessage.hidden = false;
      healthMessage.textContent = data.message;
    } else {
      healthMessage.hidden = true;
    }
  };

  const setBusy = (busy) => {
    btnRebuild.disabled = busy;
    btnQueue.disabled = busy;
    btnRefresh.disabled = busy;
  };

  const loadStatus = async (clearNotice = false) => {
    if (clearNotice) setStatus("", "");
    try {
      const data = await apiFetch(ctx, "/api/v1/admin/search/status", { signal });
      renderStatus(data);
    } catch (err) {
      if (!isAbortError(err)) {
        setStatus("danger", err?.message || t("SearchIndex.LoadFailed"));
      }
    }
  };

  const runRebuild = async (asyncMode) => {
    setBusy(true);
    setStatus("", "");
    if (!asyncMode) btnRebuild.textContent = t("SearchIndex.Rebuilding");
    try {
      const url = asyncMode ? "/api/v1/admin/search/rebuild?async=true" : "/api/v1/admin/search/rebuild";
      const data = await apiFetch(ctx, url, { method: "POST", signal });
      if (data.queued) {
        setStatus("info", t("SearchIndex.QueuedOk", data.provider));
      } else {
        setStatus("success", t("SearchIndex.RebuiltOk", data.provider, data.indexed, data.skipped, data.elapsedMs));
      }
      await loadStatus(false);
    } catch (err) {
      if (!isAbortError(err)) {
        setStatus("danger", err?.message || t("SearchIndex.ActionFailed"));
      }
    } finally {
      btnRebuild.textContent = t("SearchIndex.RebuildNow");
      setBusy(false);
    }
  };

  btnRebuild.addEventListener("click", () => runRebuild(false));
  btnQueue.addEventListener("click", () => runRebuild(true));
  btnRefresh.addEventListener("click", () => loadStatus(true));

  sandboxForm.addEventListener("submit", async (e) => {
    e.preventDefault();
    const q = queryInput.value.trim();
    if (!q) return;
    btnSearch.disabled = true;
    btnSearch.textContent = t("SearchIndex.Searching");
    hitsContainer.textContent = "";
    summaryLine.hidden = true;
    setStatus("", "");
    try {
      const data = await apiFetch(ctx, "/api/v1/admin/search/test", {
        method: "POST",
        body: { query: q, pageSize: 10 },
        signal,
      });
      summaryLine.hidden = false;
      summaryLine.textContent = t("SearchIndex.SummaryHits", data.provider, data.total, data.elapsedMs);
      if (!data.hits || data.hits.length === 0) {
        hitsContainer.appendChild(createEl("p", "np-muted", t("SearchIndex.EmptyHits")));
      } else {
        for (const hit of data.hits) {
          const card = createEl("article", "np-search-index__hit");
          const head = createEl("div", "np-search-index__hit-head");
          if (hit.url) {
            const link = createEl("a", "np-search-index__hit-title", hit.title);
            link.href = hit.url;
            link.target = "_blank";
            link.rel = "noopener";
            head.appendChild(link);
          } else {
            head.appendChild(createEl("span", "np-search-index__hit-title", hit.title));
          }
          const meta = createEl("div", "np-search-index__caps");
          meta.appendChild(createEl("span", "np-badge", hit.type));
          meta.appendChild(createEl("span", "np-badge", t("SearchIndex.ScoreLabel", hit.score)));
          head.appendChild(meta);
          card.appendChild(head);
          if (hit.snippet) {
            card.appendChild(createEl("p", "np-search-index__hit-snippet", hit.snippet));
          }
          hitsContainer.appendChild(card);
        }
      }
    } catch (err) {
      if (!isAbortError(err)) {
        setStatus("danger", err?.message || t("SearchIndex.ActionFailed"));
      }
    } finally {
      btnSearch.disabled = false;
      btnSearch.textContent = t("SearchIndex.RunSearch");
    }
  });

  loadStatus(false);

  return () => {
    controller.abort();
    root.textContent = "";
  };
}
