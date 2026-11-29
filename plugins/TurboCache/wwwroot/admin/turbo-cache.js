import { ApiError, apiFetch, createLocalizer, pluginApi } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress.turbo-cache");
const t = (message, ...args) => localizer.sprintf(localizer.__(message), ...args);

const BASE_PATH = "/admin/turbo-cache";
const PLUGIN_MENU_ID = "netpress.turbo-cache";

function node(tag, className, text) {
  const el = document.createElement(tag);
  if (className) el.className = className;
  if (text !== undefined) el.textContent = text;
  return el;
}

function button(label, primary = false, type = "button") {
  const btn = node("button", primary ? "np-btn np-btn--primary" : "np-btn", label);
  btn.type = type;
  return btn;
}

function feedback(host, message, tone = "info", detail = "") {
  const alert = node("div", `np-inline-alert np-inline-alert--${tone}`);
  if (tone === "danger") alert.setAttribute("role", "alert");
  alert.append(node("div", "", message));
  if (detail) alert.append(node("div", "np-help", detail));
  host.replaceChildren(alert);
}

function formatBytes(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return "0 B";
  const units = ["B", "KB", "MB", "GB"];
  let idx = 0;
  let val = bytes;
  while (val >= 1024 && idx < units.length - 1) {
    val /= 1024;
    idx++;
  }
  return `${val >= 10 || idx === 0 ? val.toFixed(0) : val.toFixed(1)} ${units[idx]}`;
}

function checkInput(id, checked) {
  const input = node("input");
  input.type = "checkbox";
  input.id = id;
  input.checked = Boolean(checked);
  return input;
}

function numberInput(id, value, min, max) {
  const input = node("input", "np-input turbo-cache-number");
  input.type = "number";
  input.id = id;
  input.min = String(min);
  input.max = String(max);
  input.value = String(value);
  return input;
}

function linesValue(textarea) {
  return textarea.value.split("\n").map((s) => s.trim()).filter(Boolean);
}

function switchRow(labelText, input, helpText) {
  const row = node("div", "np-settings__row");
  const label = node("label", "np-settings__label", labelText);
  label.htmlFor = input.id;
  const ctrl = node("div", "np-settings__control");
  const wrap = node("label", "np-switch");
  input.className = "np-switch__input";
  wrap.append(input, node("span", "np-switch__track"));
  ctrl.append(wrap);
  if (helpText !== undefined) ctrl.append(node("p", "np-help", helpText));
  row.append(label, ctrl);
  return row;
}

function controlRow(labelText, control, helpText) {
  const row = node("div", "np-settings__row");
  const label = node("label", "np-settings__label", labelText);
  label.htmlFor = control.id;
  const ctrl = node("div", "np-settings__control");
  ctrl.append(control);
  if (helpText !== undefined) ctrl.append(node("p", "np-help", helpText));
  row.append(label, ctrl);
  return row;
}

function settingsCard(title, disabled, rows) {
  const card = node("section", "np-card");
  const head = node("div", "np-card__head");
  head.append(node("h2", "np-card__title", title));
  const cardBody = node("div", "np-card__body");
  const fs = node("fieldset", "np-fieldset np-settings");
  fs.disabled = disabled;
  fs.append(...rows);
  cardBody.append(fs);
  card.append(head, cardBody);
  return { card, fs };
}

function tabFromPath(pathname) {
  const normalized = (pathname || BASE_PATH).split(/[?#]/)[0].replace(/\/+$/, "");
  if (normalized === `${BASE_PATH}/page-cache`) return "page-cache";
  if (normalized === `${BASE_PATH}/object-cache`) return "object-cache";
  if (normalized === `${BASE_PATH}/frontend`) return "frontend";
  if (normalized === `${BASE_PATH}/media`) return "media";
  if (normalized === `${BASE_PATH}/cdn`) return "cdn";
  return "overview";
}

export default function mount(el, ctx) {
  const controller = new AbortController();
  const { signal } = controller;
  const apiBase = pluginApi(ctx, ctx.page);
  const root = node("div", "np-admin-page turbo-cache-admin");

  const tabs = node("nav", "np-tabs np-tabs--line turbo-cache-tabs");
  tabs.setAttribute("role", "tablist");
  tabs.setAttribute("aria-label", t("TurboCache sections"));

  const tabSpecs = [
    ["overview", "", t("Overview & Presets")],
    ["page-cache", "/page-cache", t("Page Cache")],
    ["object-cache", "/object-cache", t("Object & Query")],
    ["frontend", "/frontend", t("Frontend & CWV")],
    ["media", "/media", t("Media & Images")],
    ["cdn", "/cdn", t("CDN Acceleration")],
  ];

  const tabDefs = [];
  const panelMap = {};
  const body = node("div", "turbo-cache-panels");

  for (const [key, suffix, label] of tabSpecs) {
    const link = node("a", "np-tabs__item", label);
    link.id = `tc-tab-${key}`;
    link.href = BASE_PATH + suffix;
    link.dataset.tab = key;
    link.dataset.enhanceNav = "false";
    link.setAttribute("role", "tab");
    link.setAttribute("aria-controls", `tc-panel-${key}`);
    tabs.append(link);

    const panel = node("div", "turbo-cache-panel");
    panel.id = `tc-panel-${key}`;
    panel.setAttribute("role", "tabpanel");
    panel.setAttribute("aria-labelledby", link.id);
    panelMap[key] = panel;
    body.append(panel);
    tabDefs.push({ key, suffix, el: link });
  }

  const statusBanner = node("div", "np-admin-status");
  statusBanner.setAttribute("aria-live", "polite");
  root.append(tabs, statusBanner, body);
  el.replaceChildren(root);

  let activeTab = tabFromPath(window.location.pathname || ctx.page?.url);
  let state = { overview: null, settingsView: null };

  function syncSidebar(key) {
    const parent = document.querySelector(`#np-menu li[data-np-nav="${PLUGIN_MENU_ID}"]`);
    if (!parent) return;
    const items = parent.querySelectorAll(":scope > .np-menu__sub > li[data-np-nav]");
    const targetNav = `${PLUGIN_MENU_ID}:${key}`;
    for (const item of items) {
      const current = item.getAttribute("data-np-nav") === targetNav;
      item.classList.toggle("is-current", current);
      const anchor = item.querySelector(":scope > a");
      if (anchor) {
        if (current) anchor.setAttribute("aria-current", "page");
        else anchor.removeAttribute("aria-current");
      }
    }
  }

  function syncTabs() {
    for (const { key, el: tabEl } of tabDefs) {
      const selected = key === activeTab;
      tabEl.classList.toggle("is-current", selected);
      tabEl.setAttribute("aria-selected", selected ? "true" : "false");
      tabEl.tabIndex = selected ? 0 : -1;
      if (selected) tabEl.setAttribute("aria-current", "page");
      else tabEl.removeAttribute("aria-current");
      panelMap[key].hidden = !selected;
    }
    syncSidebar(activeTab);
  }

  function setTab(next, { pushHistory = true } = {}) {
    const def = tabDefs.find((d) => d.key === next);
    if (!def) return;
    if (next === activeTab) {
      syncTabs();
      return;
    }
    activeTab = next;
    if (pushHistory) {
      const targetUrl = BASE_PATH + def.suffix;
      if (window.location.pathname.replace(/\/+$/, "") !== targetUrl) {
        window.history.pushState({ npTurboTab: next }, "", targetUrl);
      }
    }
    syncTabs();
  }

  for (const { key, el: tabEl } of tabDefs) {
    tabEl.addEventListener("click", (event) => {
      if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
      event.preventDefault();
      setTab(key, { pushHistory: true });
    }, { signal });
  }

  tabs.addEventListener("keydown", (event) => {
    const idx = tabDefs.findIndex((d) => d.el === event.target);
    if (idx < 0) return;
    let next = idx;
    if (event.key === "ArrowRight") next = (idx + 1) % tabDefs.length;
    else if (event.key === "ArrowLeft") next = (idx - 1 + tabDefs.length) % tabDefs.length;
    else if (event.key === "Home") next = 0;
    else if (event.key === "End") next = tabDefs.length - 1;
    else return;
    event.preventDefault();
    const target = tabDefs[next];
    setTab(target.key, { pushHistory: true });
    target.el.focus();
  }, { signal });

  window.addEventListener("np:app-popstate", (event) => {
    if (signal.aborted || !root.isConnected) return;
    const normalized = window.location.pathname.replace(/\/+$/, "");
    const matched = tabDefs.find((d) => (BASE_PATH + d.suffix) === normalized);
    if (!matched) return;
    event.preventDefault();
    setTab(matched.key, { pushHistory: false });
  }, { signal });

  async function request(path, method = "GET", payload = undefined) {
    if (!apiBase) throw new ApiError(t("The TurboCache API is unavailable."), 0);
    if (method !== "GET" && (!ctx.csrf?.header || !ctx.csrf.token)) {
      throw new ApiError(t("Security token is missing. Reload the page and try again."), 0);
    }
    return apiFetch(ctx, apiBase + path, { method, body: payload, signal });
  }

  async function loadAll(preserveBanner = false) {
    if (!state.overview && !state.settingsView) {
      panelMap[activeTab].replaceChildren(node("div", "np-inline-alert np-inline-alert--info", t("Loading TurboCache telemetry…")));
    }
    try {
      const [overview, settingsView] = await Promise.all([
        request("/overview"),
        request("/settings"),
      ]);
      state = { overview, settingsView };
      if (!preserveBanner) statusBanner.replaceChildren();
      render();
    } catch (error) {
      if (signal.aborted) return;
      feedback(statusBanner, t("Could not load TurboCache telemetry."), "danger", error?.message ?? "");
    }
  }

  function render() {
    if (!state.overview || !state.settingsView) return;
    renderOverview(panelMap.overview);
    renderPageCache(panelMap["page-cache"]);
    renderObjectCache(panelMap["object-cache"]);
    renderFrontend(panelMap.frontend);
    renderMedia(panelMap.media);
    renderCdn(panelMap.cdn);
    syncTabs();
  }

  function wireSettingsForm(target, cards, saveLabel, buildPayload, successMsg, failMsg) {
    const form = node("form", "turbo-cache-form");
    const bar = node("div", "np-savebar");
    const saveBtn = button(saveLabel, true, "submit");
    saveBtn.disabled = !state.settingsView.canConfigure;
    bar.append(saveBtn);
    form.append(...cards, bar);
    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      const payload = buildPayload();
      if (!payload) return;
      saveBtn.disabled = true;
      try {
        const updated = await request("/settings", "PUT", payload);
        state.settingsView = updated;
        feedback(statusBanner, successMsg, "success");
        await loadAll(true);
      } catch (err) {
        feedback(statusBanner, failMsg, "danger", err?.message ?? "");
      } finally {
        saveBtn.disabled = !state.settingsView.canConfigure;
      }
    });
    target.replaceChildren(form);
  }

  function renderOverview(target) {
    const { overview, settingsView } = state;
    const { canConfigure, canPurge } = settingsView;
    const panels = [];

    const statsCard = node("section", "np-card");
    const statsHead = node("div", "np-card__head");
    statsHead.append(
      node("h2", "np-card__title", t("Edge Engine Telemetry")),
      node("span", overview.enabled ? "np-badge np-badge--success" : "np-badge", overview.enabled ? t("Active") : t("Paused")),
    );
    const statsBody = node("div", "np-card__body");
    const statsGrid = node("div", "np-kpi-grid");
    const cards = [
      [t("Hit Rate"), `${overview.hitRatePercent}%`, t("{0} L0 hits · {1} 304", overview.l0Hits, overview.notModified304)],
      [t("L0 Latency"), `${overview.p50Micros} µs`, t("P95 {0} µs · P99 {1} µs", overview.p95Micros, overview.p99Micros)],
      [t("Memory Slabs"), `${overview.slots}`, `${formatBytes(overview.memoryUsedBytes)} / ${formatBytes(overview.memoryBudgetBytes)}`],
      [t("Bandwidth Saved"), formatBytes(overview.bandwidthSavedBytes), t("SWR {0} · Coalesced {1}", overview.swrHits, overview.coalescedFlights)],
    ];
    for (const [label, value, sub] of cards) {
      const item = node("div", "np-kpi");
      item.append(
        node("div", "np-kpi__label", label),
        node("div", "np-kpi__value", String(value)),
        node("div", "np-kpi__sub", String(sub)),
      );
      statsGrid.append(item);
    }
    const actionsBar = node("div", "np-card-actions");
    const warmBtn = button(t("Warm Site Now"), true);
    const purgeBtn = button(t("Purge All Caches"));
    const refreshBtn = button(t("Refresh Metrics"));
    warmBtn.disabled = !canConfigure;
    purgeBtn.disabled = !canPurge;

    warmBtn.addEventListener("click", async () => {
      warmBtn.disabled = true;
      try {
        const res = await request("/warm", "POST", {});
        feedback(statusBanner, t("Pre-warmed {0} pages in {1} ms ({2} failed).", res.warmed, res.elapsedMs, res.failed), "success");
        await loadAll(true);
      } catch (err) {
        feedback(statusBanner, t("Warmup failed."), "danger", err?.message ?? "");
      } finally {
        warmBtn.disabled = !canConfigure;
      }
    });

    purgeBtn.addEventListener("click", async () => {
      purgeBtn.disabled = true;
      try {
        await request("/purge", "POST", {});
        feedback(statusBanner, t("Purged all TurboCache page, object, and edge entries."), "success");
        await loadAll(true);
      } catch (err) {
        feedback(statusBanner, t("Purge failed."), "danger", err?.message ?? "");
      } finally {
        purgeBtn.disabled = !canPurge;
      }
    });

    refreshBtn.addEventListener("click", () => loadAll(false));
    actionsBar.append(warmBtn, purgeBtn, refreshBtn);
    statsBody.append(statsGrid, actionsBar);
    statsCard.append(statsHead, statsBody);
    panels.push(statsCard);

    const presetCard = node("section", "np-card");
    const presetHead = node("div", "np-card__head");
    presetHead.append(node("h2", "np-card__title", t("One-Click Optimization Presets")));
    const presetBody = node("div", "np-card__body");
    const presetGrid = node("div", "np-option-cards");
    const presetDefs = [
      ["safe", t("Safe Compatibility"), t("Pre-shell Brotli/Gzip page cache, SWR, and Auto-LCP without CSS/JS minification or speculation.")],
      ["balanced", t("Balanced Turbo (Default)"), t("Zero-risk full acceleration: L0 pre-compressed cache, SWR, Auto-LCP, Early Hints, Prefetch Speculation, AVIF/WebP, CSS/JS minification.")],
      ["extreme", t("Extreme Squeeze"), t("Maximum Core Web Vitals: Prerender Speculation, HTML/Inline minification, deferred background images, aggressive SWR.")],
    ];
    for (const [id, title, desc] of presetDefs) {
      const active = overview.preset === id;
      const btn = node("button", active ? "np-option-card is-active" : "np-option-card");
      btn.type = "button";
      btn.disabled = !canConfigure;
      btn.setAttribute("aria-pressed", active ? "true" : "false");
      const head = node("div", "np-option-card__head", title);
      if (active) head.append(node("span", "np-badge np-badge--info", t("Current")));
      btn.append(head, node("p", "np-option-card__desc", desc));
      btn.addEventListener("click", async () => {
        try {
          const updated = await request(`/preset/${id}`, "POST", {});
          state.settingsView = updated;
          feedback(statusBanner, t("Applied preset: {0}.", title), "success");
          await loadAll(true);
        } catch (err) {
          feedback(statusBanner, t("Failed to apply preset."), "danger", err?.message ?? "");
        }
      });
      presetGrid.append(btn);
    }
    presetBody.append(presetGrid);
    presetCard.append(presetHead, presetBody);
    panels.push(presetCard);

    const inspectCard = node("section", "np-card");
    const inspectHead = node("div", "np-card__head");
    inspectHead.append(node("h2", "np-card__title", t("Live URL Cache Inspector")));
    const inspectBody = node("div", "np-card__body");
    const inspectRow = node("form", "turbo-cache-inspect");
    const pathInput = node("input", "np-input");
    pathInput.type = "text";
    pathInput.value = "/";
    pathInput.placeholder = "/my-post";
    pathInput.setAttribute("aria-label", t("Site relative URL path"));
    const inspectBtn = button(t("Inspect"), true, "submit");
    const inspectOut = node("div");
    inspectRow.append(pathInput, inspectBtn);
    inspectRow.addEventListener("submit", async (e) => {
      e.preventDefault();
      try {
        const info = await request(`/inspect?path=${encodeURIComponent(pathInput.value.trim() || "/")}`);
        if (!info.cachedInL0) {
          feedback(inspectOut, t("Not currently cached in L0 memory for {0}.", info.path), "info");
          return;
        }
        const dl = node("dl", "turbo-cache-summary");
        const add = (k, v) => {
          const row = node("div", "turbo-cache-summary__row");
          row.append(node("dt", "", k), node("dd", "", v));
          dl.append(row);
        };
        add(t("Status"), info.stale ? t("Stale (SWR eligible)") : t("Fresh in L0"));
        add(t("Pre-compressed"), t("Raw {0} · Br {1} · Gzip {2}", formatBytes(info.rawBytes), info.brotliReady ? formatBytes(info.brotliBytes) : "-", info.gzipReady ? formatBytes(info.gzipBytes) : "-"));
        add(t("Revision"), `#${info.revision}`);
        add(t("Tags"), info.tags.join(", ") || "-");
        add(t("Early Hints"), info.earlyHints.join(" | ") || "-");
        inspectOut.replaceChildren(dl);
      } catch (err) {
        feedback(inspectOut, t("Inspect failed."), "danger", err?.message ?? "");
      }
    });
    inspectBody.append(inspectRow, inspectOut);
    inspectCard.append(inspectHead, inspectBody);
    panels.push(inspectCard);

    if (overview.recentInvalidations.length > 0) {
      const logCard = node("section", "np-card");
      const logHead = node("div", "np-card__head");
      logHead.append(node("h2", "np-card__title", t("Recent Invalidations")));
      const logBody = node("div", "np-card__body");
      const ul = node("ul", "turbo-cache-log");
      for (const ev of overview.recentInvalidations.slice(0, 10)) {
        const li = node("li", "turbo-cache-log__item");
        li.append(node("span", "", t("{0} ({1}) · {2} slots", ev.tag, ev.reason, ev.evictedSlots)), node("span", "np-help", new Date(ev.at).toLocaleTimeString()));
        ul.append(li);
      }
      logBody.append(ul);
      logCard.append(logHead, logBody);
      panels.push(logCard);
    }

    target.replaceChildren(...panels);
  }

  function renderPageCache(target) {
    const { settings, availableStorage, canConfigure } = state.settingsView;
    const enabled = checkInput("tc-enabled", settings.enabled);
    const storage = node("select", "np-select");
    storage.id = "tc-storage";
    for (const s of new Set(["memory", "disk", "redis", "memcached", ...availableStorage])) {
      const opt = node("option", "", availableStorage.includes(s) ? s : t("{0} (unavailable)", s));
      opt.value = s;
      opt.disabled = !availableStorage.includes(s);
      storage.append(opt);
    }
    storage.value = settings.storage;

    const lifetime = numberInput("tc-life", settings.lifetimeSeconds, 1, 86400);
    const swr = numberInput("tc-swr", settings.swrGraceSeconds, 0, 86400);
    const maxMem = numberInput("tc-mem", settings.maxMemoryMb, 8, 1024);
    const archives = checkInput("tc-archives", settings.cacheArchives);
    const excluded = node("textarea", "np-textarea");
    excluded.id = "tc-excluded";
    excluded.rows = 3;
    excluded.value = (settings.excludedPaths || []).join("\n");

    const autoWarm = checkInput("tc-autowarm", settings.autoWarmOnSave);
    const schedWarm = checkInput("tc-schedwarm", settings.scheduledWarmEnabled);
    const br = checkInput("tc-br", settings.precompressBrotli);
    const gz = checkInput("tc-gz", settings.precompressGzip);
    const browserMaxAge = numberInput("tc-browser-age", settings.browserMaxAgeSeconds, 0, 86400);
    const assetMaxAge = numberInput("tc-asset-age", settings.assetMaxAgeSeconds, 0, 31536000);

    const engineCard = settingsCard(t("Page Cache & Storage Engine"), !canConfigure, [
      switchRow(t("Enable TurboCache"), enabled),
      controlRow(t("Backing Storage (L1)"), storage, t("L0 memory is always active on this node; L1 enables cross-node persistence.")),
      controlRow(t("Fresh Lifetime (seconds)"), lifetime),
      controlRow(t("SWR Grace Window (seconds)"), swr, t("Serve stale immediately while refreshing in background (0 disables SWR).")),
      controlRow(t("L0 Memory Budget (MB)"), maxMem),
      switchRow(t("Cache Archive Pages"), archives),
      controlRow(t("Excluded Paths"), excluded, t("One per line, supports /exact and /prefix/*.")),
    ]).card;

    const deliveryCard = settingsCard(t("Warmup, Pre-compression & Browser Headers"), !canConfigure, [
      switchRow(t("Auto-Warm After Save"), autoWarm),
      switchRow(t("Hourly Full-Site Warmup"), schedWarm),
      switchRow(t("Pre-compress Brotli"), br),
      switchRow(t("Pre-compress Gzip"), gz),
      controlRow(t("Browser Document Max-Age (seconds)"), browserMaxAge, t("Cache-Control max-age for cached HTML documents (0 disables browser caching).")),
      controlRow(t("Browser Asset Max-Age (seconds)"), assetMaxAge, t("Cache-Control max-age for immutable theme, plugin, and media responses.")),
    ]).card;

    wireSettingsForm(
      target,
      [engineCard, deliveryCard],
      t("Save Page Cache Settings"),
      () => ({
        enabled: enabled.checked,
        storage: storage.value,
        lifetimeSeconds: Number(lifetime.value),
        swrGraceSeconds: Number(swr.value),
        maxMemoryMb: Number(maxMem.value),
        cacheArchives: archives.checked,
        excludedPaths: linesValue(excluded),
        autoWarmOnSave: autoWarm.checked,
        scheduledWarmEnabled: schedWarm.checked,
        precompressBrotli: br.checked,
        precompressGzip: gz.checked,
        browserMaxAgeSeconds: Number(browserMaxAge.value),
        assetMaxAgeSeconds: Number(assetMaxAge.value),
      }),
      t("Page cache settings saved."),
      t("Failed to save settings."),
    );
  }

  function renderObjectCache(target) {
    const { settings, objectProvider, canConfigure } = state.settingsView;
    const objEnabled = checkInput("tc-obj", settings.objectCacheEnabled);
    const objLifetime = numberInput("tc-obj-life", settings.objectLifetimeSeconds, 1, 86400);
    const restEnabled = checkInput("tc-rest", settings.restCacheEnabled);
    const queryEnabled = checkInput("tc-query", settings.queryCacheEnabled);
    const fragEnabled = checkInput("tc-frag", settings.fragmentCacheEnabled);
    const readLifetime = numberInput("tc-read-life", settings.readLifetimeSeconds, 1, 86400);
    const excludedQuery = node("textarea", "np-textarea");
    excludedQuery.id = "tc-excluded-query";
    excludedQuery.rows = 3;
    excludedQuery.value = (settings.excludedQueryPaths || []).join("\n");

    const objectCard = settingsCard(t("Shared Object Cache"), !canConfigure, [
      switchRow(t("Shared Object Cache"), objEnabled, objectProvider ? t("Connected provider: {0}", objectProvider) : t("No external Redis/Memcached configured; falls back gracefully.")),
      controlRow(t("Object Cache Lifetime (seconds)"), objLifetime, t("Default TTL for site-shared object cache entries.")),
    ]).card;

    const readCard = settingsCard(t("Public Read & Query Cache"), !canConfigure, [
      switchRow(t("Cache Public REST API"), restEnabled),
      switchRow(t("Cache Public DB Queries"), queryEnabled),
      switchRow(t("Cache Liquid Fragments"), fragEnabled),
      controlRow(t("Read & Query Lifetime (seconds)"), readLifetime, t("TTL for cached REST API, public query, and Liquid fragment responses.")),
      controlRow(t("Excluded Query Paths"), excludedQuery, t("One per line, supports /exact and /prefix/* for public query cache bypass.")),
    ]).card;

    wireSettingsForm(
      target,
      [objectCard, readCard],
      t("Save Object & Query Settings"),
      () => ({
        objectCacheEnabled: objEnabled.checked,
        objectLifetimeSeconds: Number(objLifetime.value),
        restCacheEnabled: restEnabled.checked,
        queryCacheEnabled: queryEnabled.checked,
        fragmentCacheEnabled: fragEnabled.checked,
        readLifetimeSeconds: Number(readLifetime.value),
        excludedQueryPaths: linesValue(excludedQuery),
      }),
      t("Object and query cache settings saved."),
      t("Failed to save settings."),
    );
  }

  function renderFrontend(target) {
    const { settings, canConfigure } = state.settingsView;
    const lcp = checkInput("tc-lcp", settings.autoLcpBoost);
    const hints = checkInput("tc-hints", settings.earlyHints);
    const spec = node("select", "np-select");
    spec.id = "tc-spec";
    for (const [val, label] of [["off", t("Off")], ["prefetch", t("Prefetch on Hover (Balanced)")], ["prerender", t("Prerender Instant Navigation (Extreme)")]]) {
      const opt = node("option", "", label);
      opt.value = val;
      spec.append(opt);
    }
    spec.value = settings.speculationMode;

    const minCss = checkInput("tc-mincss", settings.minifyCss);
    const minJs = checkInput("tc-minjs", settings.minifyJs);
    const minHtml = checkInput("tc-minhtml", settings.minifyHtml);
    const minInlineCss = checkInput("tc-min-icss", settings.minifyInlineCss);
    const minInlineJs = checkInput("tc-min-ijs", settings.minifyInlineJs);

    const cwvCard = settingsCard(t("Core Web Vitals & Navigation"), !canConfigure, [
      switchRow(t("Auto-LCP Hero Boost"), lcp, t("Preload first hero image with fetchpriority=high.")),
      switchRow(t("Emit Link Early Hints"), hints),
      controlRow(t("Speculation Rules Navigation"), spec),
    ]).card;

    const minifyCard = settingsCard(t("Asset & HTML Minification"), !canConfigure, [
      switchRow(t("Minify Local CSS"), minCss),
      switchRow(t("Minify Classic JS"), minJs),
      switchRow(t("Minify HTML Document"), minHtml),
      switchRow(t("Minify Inline CSS"), minInlineCss),
      switchRow(t("Minify Inline JS"), minInlineJs),
    ]).card;

    wireSettingsForm(
      target,
      [cwvCard, minifyCard],
      t("Save Frontend Settings"),
      () => ({
        autoLcpBoost: lcp.checked,
        earlyHints: hints.checked,
        speculationMode: spec.value,
        minifyCss: minCss.checked,
        minifyJs: minJs.checked,
        minifyHtml: minHtml.checked,
        minifyInlineCss: minInlineCss.checked,
        minifyInlineJs: minInlineJs.checked,
      }),
      t("Frontend optimization settings saved."),
      t("Failed to save optimization settings."),
    );
  }

  function renderMedia(target) {
    const { settings, canConfigure } = state.settingsView;
    const lazy = checkInput("tc-lazy", settings.lazyImages);
    const lazyEager = numberInput("tc-lazy-eager", settings.lazyEagerCount, 0, 12);
    const lazyBg = checkInput("tc-lazybg", settings.lazyBackgrounds);
    const lazyExclusions = node("textarea", "np-textarea");
    lazyExclusions.id = "tc-lazy-excl";
    lazyExclusions.rows = 3;
    lazyExclusions.value = (settings.lazyExclusions || []).join("\n");

    const webp = checkInput("tc-webp", settings.webpEnabled);
    const avif = checkInput("tc-avif", settings.avifEnabled);
    const quality = numberInput("tc-quality", settings.imageQuality, 40, 100);

    const lazyCard = settingsCard(t("Image & Background Lazy Loading"), !canConfigure, [
      switchRow(t("Lazy-load Below-the-Fold Images"), lazy),
      controlRow(t("Eager Above-the-Fold Images"), lazyEager, t("Keep the first N images eager (0-12) to protect LCP.")),
      switchRow(t("Defer Inline Background Images"), lazyBg),
      controlRow(t("Lazy-Load Exclusions"), lazyExclusions, t("One keyword per line; matches src, srcset, style, class, or id.")),
    ]).card;

    const formatCard = settingsCard(t("Modern Image Formats"), !canConfigure, [
      switchRow(t("Negotiate WebP Images"), webp),
      switchRow(t("Negotiate AVIF Images"), avif),
      controlRow(t("Image Quality (40-100)"), quality),
    ]).card;

    wireSettingsForm(
      target,
      [lazyCard, formatCard],
      t("Save Media Settings"),
      () => ({
        lazyImages: lazy.checked,
        lazyEagerCount: Number(lazyEager.value),
        lazyBackgrounds: lazyBg.checked,
        lazyExclusions: linesValue(lazyExclusions),
        webpEnabled: webp.checked,
        avifEnabled: avif.checked,
        imageQuality: Number(quality.value),
      }),
      t("Media optimization settings saved."),
      t("Failed to save optimization settings."),
    );
  }

  function renderCdn(target) {
    const { settings, cdnTokenSaved, cdnTokenFromConfig, cdnTokenConfigured, cloudflareTokenConfigured, canConfigure, canPurge } = state.settingsView;
    const savedProvider = settings.cdnProvider || "none";

    const cdnEnabled = checkInput("tc-cdnon", settings.cdnEnabled);
    const cdnOrigin = node("input", "np-input");
    cdnOrigin.type = "url";
    cdnOrigin.id = "tc-cdnorigin";
    cdnOrigin.placeholder = "https://cdn.example.com";
    cdnOrigin.value = settings.cdnOrigin || "";

    const cdnGroup = node("div", cdnEnabled.checked ? "turbo-cache-field-group is-enabled" : "turbo-cache-field-group");
    cdnGroup.append(
      switchRow(t("Enable CDN Domain Rewrite"), cdnEnabled, t("Pull-origin rewrite with ?_tcv= versioning; no API key required.")),
      controlRow(t("CDN Domain"), cdnOrigin, t("Use https:// (e.g. https://cdn.example.com). Leave blank for origin.")),
    );
    cdnEnabled.addEventListener("change", () => {
      cdnGroup.classList.toggle("is-enabled", cdnEnabled.checked);
    });

    const cdnThemes = checkInput("tc-cdn-themes", settings.cdnIncludeThemes);
    const cdnPlugins = checkInput("tc-cdn-plugins", settings.cdnIncludePlugins);
    const cdnMedia = checkInput("tc-cdn-media", settings.cdnIncludeMedia);

    const cdnCard = settingsCard(t("Static Asset CDN"), !canConfigure, [
      cdnGroup,
      switchRow(t("Theme Assets"), cdnThemes, t("/_themes/*")),
      switchRow(t("Plugin & Built-in Assets"), cdnPlugins, t("/_plugins/*, /_content/*")),
      switchRow(t("Media Library Files"), cdnMedia, t("/media/*")),
    ]).card;

    const providerSelect = node("select", "np-select");
    providerSelect.id = "tc-cdn-provider";
    const providerOptions = [
      ["none", t("Disabled")],
      ["cloudflare", t("Cloudflare")],
      ["bunny", t("Bunny.net")],
      ["fastly", t("Fastly")],
      ["webhook", t("Custom Webhook")],
    ];
    for (const [val, label] of providerOptions) {
      const opt = node("option", "", label);
      opt.value = val;
      providerSelect.append(opt);
    }
    providerSelect.value = providerOptions.some(([val]) => val === savedProvider) ? savedProvider : "none";

    const resourceInput = node("input", "np-input");
    resourceInput.type = "text";
    resourceInput.id = "tc-cdn-resource";
    resourceInput.spellcheck = false;
    resourceInput.autocapitalize = "none";
    resourceInput.value = settings.cdnResourceId || (savedProvider === "cloudflare" ? settings.cloudflareZoneId || "" : "");

    const resourceRow = controlRow(t("Provider Resource ID"), resourceInput, "");
    const resourceLabel = resourceRow.querySelector(".np-settings__label");
    const resourceHelp = resourceRow.querySelector(".np-help");

    const webhookInput = node("input", "np-input");
    webhookInput.type = "url";
    webhookInput.id = "tc-cdn-webhook";
    webhookInput.placeholder = "https://hooks.example.com/cdn-purge";
    webhookInput.value = settings.cdnWebhookUrl || "";
    const webhookRow = controlRow(t("Webhook URL"), webhookInput, t("Receives JSON POST purge requests."));

    const tokenInput = node("input", "np-input");
    tokenInput.type = "password";
    tokenInput.id = "tc-cdn-token";
    tokenInput.autocomplete = "new-password";
    tokenInput.spellcheck = false;

    const clearTokenInput = checkInput("tc-cdn-clear-token", false);
    const clearTokenWrap = node("label", "np-check turbo-cache-inline-check");
    clearTokenWrap.append(clearTokenInput, node("span", "np-check__text", t("Clear saved API token")));

    const tokenRow = controlRow(t("CDN API Token / Key"), tokenInput, "");
    const tokenLabel = tokenRow.querySelector(".np-settings__label");
    const tokenHelp = tokenRow.querySelector(".np-help");
    tokenRow.querySelector(".np-settings__control").append(clearTokenWrap);

    const autoPurgeInput = checkInput("tc-cdn-autopurge", settings.cdnAutoPurgeOnClear);
    const autoPurgeRow = switchRow(t("Sync Purge on Clear All"), autoPurgeInput, t("Auto-trigger when clicking Purge All Caches."));

    const providerFields = node("div");
    providerFields.append(resourceRow, webhookRow, tokenRow, autoPurgeRow);

    const toolBox = node("div", "turbo-cache-tool-box");
    toolBox.append(node("h3", "turbo-cache-tool-box__title", t("Manual Purge")));

    const purgeField = node("div", "turbo-cache-tool-box__field");
    const purgeLabel = node("label", "np-label", t("Specific Paths or URLs (Optional)"));
    purgeLabel.htmlFor = "tc-cdn-purge-paths";
    const purgePathsInput = node("textarea", "np-textarea");
    purgePathsInput.id = "tc-cdn-purge-paths";
    purgePathsInput.rows = 3;
    purgePathsInput.placeholder = "/post-1\n/media/hero.jpg";
    const purgeHelp = node("p", "np-help", t("One per line for Purge Selected."));
    purgeField.append(
      purgeLabel,
      purgePathsInput,
      purgeHelp,
    );

    const purgeAllBtn = button(t("Purge All Edge"));
    purgeAllBtn.id = "tc-cdn-purge-all";
    const purgeSelectedBtn = button(t("Purge Selected"));
    purgeSelectedBtn.id = "tc-cdn-purge-selected";
    const purgeActions = node("div", "turbo-cache-actions");
    purgeActions.append(purgeAllBtn, purgeSelectedBtn);
    const purgeResult = node("div");
    purgeResult.id = "tc-cdn-purge-result";
    purgeResult.setAttribute("aria-live", "polite");
    toolBox.append(purgeField, purgeActions, purgeResult);

    const providerMeta = {
      cloudflare: {
        resourceLabel: t("Zone ID"),
        resourcePlaceholder: "023e105f4ecef8ad9ca31a8372d0c353",
        resourceHelp: "",
        tokenLabel: t("Cloudflare API Token"),
        tokenPlaceholder: t("Enter Cloudflare API Token"),
        maxUrls: 30,
      },
      bunny: {
        resourceLabel: t("Pull Zone ID"),
        resourcePlaceholder: "123456",
        resourceHelp: "",
        tokenLabel: t("Bunny API Key"),
        tokenPlaceholder: t("Enter Bunny Account API Key"),
        maxUrls: 10,
      },
      fastly: {
        resourceLabel: t("Service ID"),
        resourcePlaceholder: "SU1Z0isxP7zK3f2k9example",
        resourceHelp: "",
        tokenLabel: t("Fastly API Token"),
        tokenPlaceholder: t("Enter Fastly API Token"),
        maxUrls: 10,
      },
      webhook: {
        tokenLabel: t("Bearer Token (Optional)"),
        tokenPlaceholder: t("Optional Authorization Bearer token"),
        maxUrls: 0,
      },
    };

    let purgePending = false;
    function syncProviderUi() {
      const provider = providerSelect.value;
      const isNone = provider === "none";
      const isWebhook = provider === "webhook";
      providerFields.hidden = isNone;
      toolBox.hidden = isNone;
      if (isNone) return;

      const meta = providerMeta[provider];
      resourceRow.hidden = isWebhook;
      webhookRow.hidden = !isWebhook;
      if (!isWebhook) {
        resourceLabel.textContent = meta.resourceLabel;
        resourceInput.placeholder = meta.resourcePlaceholder;
        resourceHelp.textContent = meta.resourceHelp;
        resourceHelp.hidden = !meta.resourceHelp;
      }

      tokenLabel.textContent = meta.tokenLabel;
      tokenInput.placeholder = meta.tokenPlaceholder;

      const sameAsSaved = provider === savedProvider;
      const hasSavedHere = sameAsSaved && cdnTokenSaved;
      clearTokenWrap.hidden = !hasSavedHere;
      if (!hasSavedHere) clearTokenInput.checked = false;
      tokenInput.disabled = !canConfigure || clearTokenInput.checked;

      const hasConfigHere = (sameAsSaved && cdnTokenFromConfig) || (provider === "cloudflare" && cloudflareTokenConfigured && !cdnTokenSaved);
      if (hasSavedHere && !clearTokenInput.checked) {
        tokenHelp.textContent = t("Saved encrypted; leave blank to keep.");
      } else if (hasConfigHere) {
        tokenHelp.textContent = t("Loaded from host config; enter a value to override.");
      } else {
        tokenHelp.textContent = t("Stored encrypted; never shown again.");
      }

      const hasTarget = isWebhook ? webhookInput.value.trim().length > 0 : resourceInput.value.trim().length > 0;
      const hasEffectiveToken = isWebhook
        || tokenInput.value.trim().length > 0
        || (hasSavedHere && !clearTokenInput.checked)
        || (sameAsSaved && cdnTokenConfigured && !clearTokenInput.checked)
        || (provider === "cloudflare" && cloudflareTokenConfigured);
      const canRun = !purgePending && canPurge && hasTarget && hasEffectiveToken;
      const selectedCount = linesValue(purgePathsInput).length;
      const maxUrls = meta.maxUrls || 0;
      const overLimit = maxUrls > 0 && selectedCount > maxUrls;
      purgeHelp.textContent = maxUrls > 0
        ? t("One per line for Purge Selected (up to %d URLs per request).", maxUrls)
        : t("One per line for Purge Selected.");
      purgeAllBtn.disabled = !canRun;
      purgeSelectedBtn.disabled = !canRun || selectedCount === 0 || overLimit;
    }

    function buildProviderPayload() {
      const provider = providerSelect.value;
      const payload = {
        cdnProvider: provider,
        cdnAutoPurgeOnClear: autoPurgeInput.checked,
      };
      if (provider !== "none") {
        if (provider === "webhook") {
          payload.cdnWebhookUrl = webhookInput.value.trim();
        } else {
          payload.cdnResourceId = resourceInput.value.trim();
        }
        if (provider === savedProvider && clearTokenInput.checked) {
          payload.clearCdnApiToken = true;
        } else if (!clearTokenInput.checked && tokenInput.value.trim()) {
          payload.cdnApiToken = tokenInput.value.trim();
        }
        if (provider === "cloudflare") {
          payload.cloudflareZoneId = resourceInput.value.trim();
        }
      }
      return payload;
    }

    function buildCdnPayload() {
      const origin = cdnOrigin.value.trim();
      if (cdnEnabled.checked && !origin) {
        feedback(statusBanner, t("Please enter a CDN domain before enabling CDN rewrite."), "warning");
        cdnOrigin.focus();
        return null;
      }
      return {
        cdnEnabled: cdnEnabled.checked,
        cdnOrigin: origin,
        cdnIncludeThemes: cdnThemes.checked,
        cdnIncludePlugins: cdnPlugins.checked,
        cdnIncludeMedia: cdnMedia.checked,
        ...buildProviderPayload(),
      };
    }

    function hasUnsavedProviderChanges() {
      const provider = providerSelect.value;
      if (provider !== savedProvider) return true;
      if (provider !== "none" && provider !== "webhook" && resourceInput.value.trim() !== (settings.cdnResourceId || "")) return true;
      if (provider === "webhook" && webhookInput.value.trim() !== (settings.cdnWebhookUrl || "")) return true;
      if (autoPurgeInput.checked !== Boolean(settings.cdnAutoPurgeOnClear)) return true;
      if (clearTokenInput.checked || tokenInput.value.trim().length > 0) return true;
      return false;
    }

    async function runEdgePurge(selectedOnly) {
      const paths = selectedOnly ? linesValue(purgePathsInput) : [];
      if (selectedOnly && paths.length === 0) return;
      purgePending = true;
      syncProviderUi();
      const shouldSave = canConfigure && hasUnsavedProviderChanges();
      try {
        if (shouldSave) {
          state.settingsView = await request("/settings", "PUT", { preset: settings.preset, ...buildProviderPayload() });
        }
        const res = await request("/cdn/purge", "POST", selectedOnly ? { paths } : {});
        const msg = res.message || t("CDN edge purge accepted.");
        if (shouldSave) {
          await loadAll(true);
        }
        const resultHost = document.getElementById("tc-cdn-purge-result");
        if (resultHost) feedback(resultHost, msg, "success");
        feedback(statusBanner, msg, "success");
      } catch (err) {
        const msg = err?.message || "";
        const resultHost = document.getElementById("tc-cdn-purge-result") || purgeResult;
        feedback(resultHost, t("CDN edge purge failed."), "danger", msg);
        feedback(statusBanner, t("CDN edge purge failed."), "danger", msg);
      } finally {
        purgePending = false;
        syncProviderUi();
      }
    }

    providerSelect.addEventListener("change", () => {
      tokenInput.value = "";
      clearTokenInput.checked = false;
      purgeResult.replaceChildren();
      syncProviderUi();
    });
    clearTokenInput.addEventListener("change", () => {
      if (clearTokenInput.checked) tokenInput.value = "";
      syncProviderUi();
    });
    for (const inputEl of [resourceInput, webhookInput, tokenInput, purgePathsInput]) {
      inputEl.addEventListener("input", syncProviderUi);
    }
    purgeAllBtn.addEventListener("click", () => runEdgePurge(false));
    purgeSelectedBtn.addEventListener("click", () => runEdgePurge(true));
    syncProviderUi();

    const toolCard = settingsCard(t("Edge Cache Purge (Optional)"), !canConfigure, [
      controlRow(t("CDN Provider"), providerSelect, t("Independent of static URL rewrite; purges CDN edge nodes.")),
      providerFields,
    ]).card;
    toolCard.querySelector(".np-card__body").append(toolBox);

    wireSettingsForm(
      target,
      [cdnCard, toolCard],
      t("Save CDN Settings"),
      buildCdnPayload,
      t("CDN settings saved."),
      t("Failed to save CDN settings."),
    );
  }

  syncTabs();
  loadAll();
  return () => controller.abort();
}
