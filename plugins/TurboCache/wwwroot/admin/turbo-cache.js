import { ApiError, apiFetch, createLocalizer, pluginApi } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress.turbo-cache");
const t = (message, ...args) => localizer.sprintf(localizer.__(message), ...args);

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

function switchRow(labelText, input, helpText) {
  const row = node("div", "np-settings__row");
  const label = node("label", "np-settings__label", labelText);
  label.htmlFor = input.id;
  const ctrl = node("div", "np-settings__control");
  const wrap = node("label", "np-switch");
  input.className = "np-switch__input";
  wrap.append(input, node("span", "np-switch__track"));
  ctrl.append(wrap);
  if (helpText) ctrl.append(node("p", "np-help", helpText));
  row.append(label, ctrl);
  return row;
}

function controlRow(labelText, control, helpText) {
  const row = node("div", "np-settings__row");
  const label = node("label", "np-settings__label", labelText);
  label.htmlFor = control.id;
  const ctrl = node("div", "np-settings__control");
  ctrl.append(control);
  if (helpText) ctrl.append(node("p", "np-help", helpText));
  row.append(label, ctrl);
  return row;
}

export default function mount(el, ctx) {
  const controller = new AbortController();
  const { signal } = controller;
  const apiBase = pluginApi(ctx, ctx.page);
  const root = node("div", "turbo-cache-admin");

  const tabs = node("nav", "np-tabs");
  tabs.setAttribute("role", "tablist");
  tabs.setAttribute("aria-label", t("TurboCache sections"));
  const tabOverview = node("button", "np-tabs__item", t("Overview & Presets"));
  const tabCache = node("button", "np-tabs__item", t("Cache & Engine"));
  const tabOptimize = node("button", "np-tabs__item", t("Frontend & Media"));
  const tabDefs = [
    ["overview", tabOverview],
    ["cache", tabCache],
    ["optimize", tabOptimize],
  ];
  const panelOverview = node("div", "turbo-cache-panel");
  const panelCache = node("div", "turbo-cache-panel");
  const panelOptimize = node("div", "turbo-cache-panel");
  const panelMap = { overview: panelOverview, cache: panelCache, optimize: panelOptimize };

  for (const [key, btn] of tabDefs) {
    btn.type = "button";
    btn.id = `tc-tab-${key}`;
    btn.dataset.tab = key;
    btn.setAttribute("role", "tab");
    btn.setAttribute("aria-controls", `tc-panel-${key}`);
    tabs.append(btn);

    const panel = panelMap[key];
    panel.id = `tc-panel-${key}`;
    panel.setAttribute("role", "tabpanel");
    panel.setAttribute("aria-labelledby", btn.id);
  }

  const body = node("div", "turbo-cache-panels");
  body.append(panelOverview, panelCache, panelOptimize);
  const statusBanner = node("div");
  statusBanner.setAttribute("aria-live", "polite");
  root.append(tabs, statusBanner, body);
  el.append(root);

  let activeTab = "overview";
  let state = { overview: null, settingsView: null };

  function syncTabs() {
    for (const [key, btn] of tabDefs) {
      const selected = key === activeTab;
      btn.setAttribute("aria-selected", selected ? "true" : "false");
      btn.tabIndex = selected ? 0 : -1;
      if (selected) btn.setAttribute("aria-current", "page");
      else btn.removeAttribute("aria-current");
      panelMap[key].hidden = !selected;
    }
  }

  function setTab(next) {
    if (next === activeTab) return;
    activeTab = next;
    syncTabs();
  }

  for (const [key, btn] of tabDefs) {
    btn.addEventListener("click", () => setTab(key));
  }
  tabs.addEventListener("keydown", (event) => {
    const idx = tabDefs.findIndex(([, b]) => b === event.target);
    if (idx < 0) return;
    let next = idx;
    if (event.key === "ArrowRight") next = (idx + 1) % tabDefs.length;
    else if (event.key === "ArrowLeft") next = (idx - 1 + tabDefs.length) % tabDefs.length;
    else if (event.key === "Home") next = 0;
    else if (event.key === "End") next = tabDefs.length - 1;
    else return;
    event.preventDefault();
    const [key, btn] = tabDefs[next];
    setTab(key);
    btn.focus();
  });

  async function request(path, method = "GET", payload = undefined) {
    if (!apiBase) throw new ApiError(t("The TurboCache API is unavailable."), 0);
    if (method !== "GET" && (!ctx.csrf?.header || !ctx.csrf.token)) {
      throw new ApiError(t("Security token is missing. Reload the page and try again."), 0);
    }
    return apiFetch(ctx, apiBase + path, { method, body: payload, signal });
  }

  async function loadAll(preserveBanner = false) {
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
    renderOverview(panelOverview);
    renderCacheSettings(panelCache);
    renderOptimizeSettings(panelOptimize);
    syncTabs();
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
    const statsGrid = node("div", "turbo-cache-stats");
    const cards = [
      [t("Hit Rate"), `${overview.hitRatePercent}%`, t("{0} L0 hits · {1} 304", overview.l0Hits, overview.notModified304)],
      [t("L0 Latency"), `${overview.p50Micros} µs`, t("P95 {0} µs · P99 {1} µs", overview.p95Micros, overview.p99Micros)],
      [t("Memory Slabs"), `${overview.slots}`, `${formatBytes(overview.memoryUsedBytes)} / ${formatBytes(overview.memoryBudgetBytes)}`],
      [t("Bandwidth Saved"), formatBytes(overview.bandwidthSavedBytes), t("SWR {0} · Coalesced {1}", overview.swrHits, overview.coalescedFlights)],
    ];
    for (const [label, value, sub] of cards) {
      const item = node("div", "turbo-cache-stat");
      item.append(
        node("div", "turbo-cache-stat__label", label),
        node("div", "turbo-cache-stat__value", String(value)),
        node("div", "turbo-cache-stat__sub", String(sub)),
      );
      statsGrid.append(item);
    }
    const actionsBar = node("div", "turbo-cache-actions");
    actionsBar.style.marginTop = "1rem";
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
    const presetGrid = node("div", "turbo-cache-presets");
    const presetDefs = [
      ["safe", t("Safe Compatibility"), t("Pre-shell Brotli/Gzip page cache, SWR, and Auto-LCP without CSS/JS minification or speculation.")],
      ["balanced", t("Balanced Turbo (Default)"), t("Zero-risk full acceleration: L0 pre-compressed cache, SWR, Auto-LCP, Early Hints, Prefetch Speculation, AVIF/WebP, CSS/JS minification.")],
      ["extreme", t("Extreme Squeeze"), t("Maximum Core Web Vitals: Prerender Speculation, HTML/Inline minification, deferred background images, aggressive SWR.")],
    ];
    for (const [id, title, desc] of presetDefs) {
      const btn = node("button", overview.preset === id ? "turbo-cache-preset is-active" : "turbo-cache-preset");
      btn.type = "button";
      btn.disabled = !canConfigure;
      const head = node("div", "turbo-cache-preset__head", title);
      if (overview.preset === id) head.append(node("span", "np-badge np-badge--info", t("Current")));
      btn.append(head, node("p", "turbo-cache-preset__desc", desc));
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

  function renderCacheSettings(target) {
    const { settings, availableStorage, objectProvider, canConfigure } = state.settingsView;
    const card = node("section", "np-card");
    const head = node("div", "np-card__head");
    head.append(node("h2", "np-card__title", t("Page, Object & Storage Settings")));
    const cardBody = node("div", "np-card__body");

    const form = node("form");
    const fs = node("fieldset", "np-fieldset np-settings");
    fs.disabled = !canConfigure;

    const enabled = node("input"); enabled.type = "checkbox"; enabled.id = "tc-enabled"; enabled.checked = settings.enabled;
    const storage = node("select", "np-select"); storage.id = "tc-storage";
    for (const s of new Set(["memory", "disk", "redis", "memcached", ...availableStorage])) {
      const opt = node("option", "", availableStorage.includes(s) ? s : t("{0} (unavailable)", s));
      opt.value = s;
      opt.disabled = !availableStorage.includes(s);
      storage.append(opt);
    }
    storage.value = settings.storage;

    const lifetime = node("input", "np-input turbo-cache-number"); lifetime.type = "number"; lifetime.id = "tc-life"; lifetime.min = "1"; lifetime.max = "86400"; lifetime.value = String(settings.lifetimeSeconds);
    const swr = node("input", "np-input turbo-cache-number"); swr.type = "number"; swr.id = "tc-swr"; swr.min = "0"; swr.max = "86400"; swr.value = String(settings.swrGraceSeconds);
    const maxMem = node("input", "np-input turbo-cache-number"); maxMem.type = "number"; maxMem.id = "tc-mem"; maxMem.min = "8"; maxMem.max = "1024"; maxMem.value = String(settings.maxMemoryMb);
    const archives = node("input"); archives.type = "checkbox"; archives.id = "tc-archives"; archives.checked = Boolean(settings.cacheArchives);
    const autoWarm = node("input"); autoWarm.type = "checkbox"; autoWarm.id = "tc-autowarm"; autoWarm.checked = settings.autoWarmOnSave;
    const schedWarm = node("input"); schedWarm.type = "checkbox"; schedWarm.id = "tc-schedwarm"; schedWarm.checked = settings.scheduledWarmEnabled;
    const excluded = node("textarea", "np-textarea"); excluded.id = "tc-excluded"; excluded.rows = 3; excluded.value = (settings.excludedPaths || []).join("\n");

    const objEnabled = node("input"); objEnabled.type = "checkbox"; objEnabled.id = "tc-obj"; objEnabled.checked = settings.objectCacheEnabled;
    const restEnabled = node("input"); restEnabled.type = "checkbox"; restEnabled.id = "tc-rest"; restEnabled.checked = settings.restCacheEnabled;
    const queryEnabled = node("input"); queryEnabled.type = "checkbox"; queryEnabled.id = "tc-query"; queryEnabled.checked = settings.queryCacheEnabled;
    const fragEnabled = node("input"); fragEnabled.type = "checkbox"; fragEnabled.id = "tc-frag"; fragEnabled.checked = settings.fragmentCacheEnabled;

    fs.append(
      switchRow(t("Enable TurboCache"), enabled),
      controlRow(t("Backing Storage (L1)"), storage, t("L0 memory is always active on this node; L1 enables cross-node persistence.")),
      controlRow(t("Fresh Lifetime (seconds)"), lifetime),
      controlRow(t("SWR Grace Window (seconds)"), swr, t("Serve stale immediately while refreshing in background (0 disables SWR).")),
      controlRow(t("L0 Memory Budget (MB)"), maxMem),
      switchRow(t("Cache Archive Pages"), archives),
      switchRow(t("Auto-Warm After Save"), autoWarm),
      switchRow(t("Hourly Full-Site Warmup"), schedWarm),
      controlRow(t("Excluded Paths"), excluded, t("One per line, supports /exact and /prefix/*.")),
      switchRow(t("Shared Object Cache"), objEnabled, objectProvider ? t("Connected provider: {0}", objectProvider) : t("No external Redis/Memcached configured; falls back gracefully.")),
      switchRow(t("Cache Public REST API"), restEnabled),
      switchRow(t("Cache Public DB Queries"), queryEnabled),
      switchRow(t("Cache Liquid Fragments"), fragEnabled),
    );

    const saveBtn = button(t("Save Cache Settings"), true, "submit");
    const bar = node("div", "np-savebar");
    bar.append(saveBtn);
    form.append(fs, bar);
    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      try {
        const updated = await request("/settings", "PUT", {
          enabled: enabled.checked,
          storage: storage.value,
          lifetimeSeconds: Number(lifetime.value),
          swrGraceSeconds: Number(swr.value),
          maxMemoryMb: Number(maxMem.value),
          cacheArchives: archives.checked,
          autoWarmOnSave: autoWarm.checked,
          scheduledWarmEnabled: schedWarm.checked,
          excludedPaths: excluded.value.split("\n").map((s) => s.trim()).filter(Boolean),
          objectCacheEnabled: objEnabled.checked,
          restCacheEnabled: restEnabled.checked,
          queryCacheEnabled: queryEnabled.checked,
          fragmentCacheEnabled: fragEnabled.checked,
        });
        state.settingsView = updated;
        feedback(statusBanner, t("TurboCache engine settings saved."), "success");
        await loadAll(true);
      } catch (err) {
        feedback(statusBanner, t("Failed to save settings."), "danger", err?.message ?? "");
      }
    });

    cardBody.append(form);
    card.append(head, cardBody);
    target.replaceChildren(card);
  }

  function renderOptimizeSettings(target) {
    const { settings, canConfigure } = state.settingsView;
    const card = node("section", "np-card");
    const head = node("div", "np-card__head");
    head.append(node("h2", "np-card__title", t("Core Web Vitals, Media & Modern CDN")));
    const cardBody = node("div", "np-card__body");

    const form = node("form");
    const fs = node("fieldset", "np-fieldset np-settings");
    fs.disabled = !canConfigure;

    const br = node("input"); br.type = "checkbox"; br.id = "tc-br"; br.checked = settings.precompressBrotli;
    const gz = node("input"); gz.type = "checkbox"; gz.id = "tc-gz"; gz.checked = settings.precompressGzip;
    const lcp = node("input"); lcp.type = "checkbox"; lcp.id = "tc-lcp"; lcp.checked = settings.autoLcpBoost;
    const hints = node("input"); hints.type = "checkbox"; hints.id = "tc-hints"; hints.checked = settings.earlyHints;
    const lazy = node("input"); lazy.type = "checkbox"; lazy.id = "tc-lazy"; lazy.checked = settings.lazyImages;
    const lazyBg = node("input"); lazyBg.type = "checkbox"; lazyBg.id = "tc-lazybg"; lazyBg.checked = settings.lazyBackgrounds;
    const spec = node("select", "np-select"); spec.id = "tc-spec";
    for (const [val, label] of [["off", t("Off")], ["prefetch", t("Prefetch on Hover (Balanced)")], ["prerender", t("Prerender Instant Navigation (Extreme)")]]) {
      const opt = node("option", "", label);
      opt.value = val;
      spec.append(opt);
    }
    spec.value = settings.speculationMode;

    const minCss = node("input"); minCss.type = "checkbox"; minCss.id = "tc-mincss"; minCss.checked = settings.minifyCss;
    const minJs = node("input"); minJs.type = "checkbox"; minJs.id = "tc-minjs"; minJs.checked = settings.minifyJs;
    const minHtml = node("input"); minHtml.type = "checkbox"; minHtml.id = "tc-minhtml"; minHtml.checked = settings.minifyHtml;
    const webp = node("input"); webp.type = "checkbox"; webp.id = "tc-webp"; webp.checked = settings.webpEnabled;
    const avif = node("input"); avif.type = "checkbox"; avif.id = "tc-avif"; avif.checked = settings.avifEnabled;
    const quality = node("input", "np-input turbo-cache-number"); quality.type = "number"; quality.id = "tc-quality"; quality.min = "40"; quality.max = "100"; quality.value = String(settings.imageQuality);
    const cdnEnabled = node("input"); cdnEnabled.type = "checkbox"; cdnEnabled.id = "tc-cdnon"; cdnEnabled.checked = settings.cdnEnabled;
    const cdnOrigin = node("input", "np-input"); cdnOrigin.type = "url"; cdnOrigin.id = "tc-cdnorigin"; cdnOrigin.placeholder = "https://cdn.example.com"; cdnOrigin.value = settings.cdnOrigin || "";

    fs.append(
      switchRow(t("Pre-compress Brotli"), br),
      switchRow(t("Pre-compress Gzip"), gz),
      switchRow(t("Auto-LCP Hero Boost"), lcp, t("Preload first hero image with fetchpriority=high.")),
      switchRow(t("Emit Link Early Hints"), hints),
      switchRow(t("Lazy-load Below-the-Fold Images"), lazy),
      switchRow(t("Defer Inline Background Images"), lazyBg),
      controlRow(t("Speculation Rules Navigation"), spec),
      switchRow(t("Minify Local CSS"), minCss),
      switchRow(t("Minify Classic JS"), minJs),
      switchRow(t("Minify HTML Document"), minHtml),
      switchRow(t("Negotiate WebP Images"), webp),
      switchRow(t("Negotiate AVIF Images"), avif),
      controlRow(t("Image Quality (40-100)"), quality),
      switchRow(t("Rewrite Static Assets to CDN"), cdnEnabled),
      controlRow(t("CDN Origin URL"), cdnOrigin),
    );

    const saveBtn = button(t("Save Optimization Settings"), true, "submit");
    const bar = node("div", "np-savebar");
    bar.append(saveBtn);
    form.append(fs, bar);
    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      try {
        const updated = await request("/settings", "PUT", {
          precompressBrotli: br.checked,
          precompressGzip: gz.checked,
          autoLcpBoost: lcp.checked,
          earlyHints: hints.checked,
          lazyImages: lazy.checked,
          lazyBackgrounds: lazyBg.checked,
          speculationMode: spec.value,
          minifyCss: minCss.checked,
          minifyJs: minJs.checked,
          minifyHtml: minHtml.checked,
          minifyInlineCss: minHtml.checked,
          minifyInlineJs: minHtml.checked,
          webpEnabled: webp.checked,
          avifEnabled: avif.checked,
          imageQuality: Number(quality.value),
          cdnEnabled: cdnEnabled.checked,
          cdnOrigin: cdnOrigin.value.trim(),
        });
        state.settingsView = updated;
        feedback(statusBanner, t("Optimization settings saved."), "success");
        await loadAll(true);
      } catch (err) {
        feedback(statusBanner, t("Failed to save optimization settings."), "danger", err?.message ?? "");
      }
    });

    cardBody.append(form);
    card.append(head, cardBody);
    target.replaceChildren(card);
  }

  syncTabs();
  loadAll();
  return { dispose: () => controller.abort() };
}
