import { ApiError, apiFetch, createLocalizer, isAbortError, pluginApi } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress.antispam");
const t = (message, ...args) => localizer.sprintf(localizer.__(message), ...args);

const BASE_PATH = "/admin/antispam";

function node(tag, className, text) {
  const el = document.createElement(tag);
  if (className) el.className = className;
  if (text !== undefined) el.textContent = text;
  return el;
}

function button(label, variant = "", type = "button") {
  const cls = variant ? `np-btn np-btn--${variant}` : "np-btn";
  const btn = node("button", cls, label);
  btn.type = type;
  btn.dataset.npLabel = label;
  return btn;
}

/** 统一按钮加载态：保持语义色与稳定宽度、内嵌原生 np-spinner 并禁止重复提交。 */
function setButtonLoading(btn, loading, loadingLabel = "", disabledAfter = false) {
  if (!btn) return;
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
    btn.disabled = Boolean(disabledAfter);
  }
}

/** 构造与 NpSaveBar 一致的保存条（左侧状态文字，右侧提交/辅助按钮）。 */
function createSaveBar(saveLabel, canSave, { staticBar = false, extraButtons = [] } = {}) {
  const bar = node("div", staticBar ? "np-savebar np-savebar--static" : "np-savebar");
  const status = node("span", "np-savebar__status");
  const actions = node("div", "np-savebar__actions");
  const saveBtn = button(saveLabel, "primary", "submit");
  saveBtn.disabled = !canSave;
  actions.append(saveBtn, ...extraButtons);
  bar.append(status, actions);

  return {
    bar,
    saveBtn,
    setSaving(label) {
      setButtonLoading(saveBtn, true, label || t("Saving…"));
      status.className = "np-savebar__status";
      status.replaceChildren();
    },
    setSaved(timeText, stillCanSave = true) {
      setButtonLoading(saveBtn, false, "", !stillCanSave);
      status.className = "np-savebar__status";
      status.textContent = timeText ? t("Saved at {0}", timeText) : t("Saved");
    },
    setIdle(stillCanSave = true) {
      setButtonLoading(saveBtn, false, "", !stillCanSave);
    },
    setError(stillCanSave = true) {
      setButtonLoading(saveBtn, false, "", !stillCanSave);
      status.className = "np-savebar__status np-danger-text";
      status.textContent = t("Save failed");
    },
  };
}

function feedback(host, message, tone = "info", detail = "") {
  const alert = node("div", `np-inline-alert np-inline-alert--${tone}`);
  alert.setAttribute("role", tone === "danger" ? "alert" : "status");
  const body = node("div");
  body.append(node("div", "", message));
  if (detail) body.append(node("div", "np-help", detail));
  alert.append(body);
  host.replaceChildren(alert);
}

function checkInput(id, checked) {
  const el = node("input");
  el.type = "checkbox";
  el.id = id;
  el.checked = Boolean(checked);
  return el;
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

function controlRow(labelText, control, helpText, extraNodes = []) {
  const row = node("div", "np-settings__row");
  const label = node("label", "np-settings__label", labelText);
  const forId = control.id || control.querySelector?.("input,select,textarea")?.id;
  if (forId) label.htmlFor = forId;
  const ctrl = node("div", "np-settings__control");
  ctrl.append(control);
  if (helpText) ctrl.append(node("p", "np-help", helpText));
  for (const extra of extraNodes) {
    if (extra) ctrl.append(extra);
  }
  row.append(label, ctrl);
  return row;
}

function settingsCard(title, disabled, rows, headerBadges = []) {
  const section = node("section", "np-card");
  const head = node("div", "np-card__head");
  head.append(node("h2", "np-card__title", title));
  if (headerBadges.length > 0) {
    const wrap = node("div", "antispam-head-badges");
    wrap.append(...headerBadges);
    head.append(wrap);
  }
  const body = node("div", "np-card__body");
  const fs = node("fieldset", "np-fieldset np-settings");
  fs.disabled = Boolean(disabled);
  fs.append(...rows);
  body.append(fs);
  section.append(head, body);
  return section;
}

function contentCard(title, bodyNodes, { headerBadges = [], desc = "", flush = false } = {}) {
  const section = node("section", "np-card");
  if (title) {
    const head = node("div", "np-card__head");
    head.append(node("h2", "np-card__title", title));
    if (headerBadges.length > 0) {
      const wrap = node("div", "antispam-head-badges");
      wrap.append(...headerBadges);
      head.append(wrap);
    }
    if (desc) head.append(node("p", "np-card__desc", desc));
    section.append(head);
  }
  const body = node("div", flush ? "np-card__body np-card__body--flush" : "np-card__body");
  body.append(...bodyNodes);
  section.append(body);
  return section;
}

function numberInput(id, value, min, max, className = "np-input antispam-number") {
  const el = node("input", className);
  el.type = "number";
  el.id = id;
  el.min = String(min);
  el.max = String(max);
  el.value = String(value);
  return el;
}

function selectControl(id, value, options, className = "np-select") {
  const sel = node("select", className);
  if (id) sel.id = id;
  for (const [val, label] of options) {
    const opt = node("option", "", label);
    opt.value = val;
    if (String(value) === String(val)) opt.selected = true;
    sel.append(opt);
  }
  return sel;
}

function linesToArray(textarea) {
  return textarea.value.split(/\r?\n/).map((s) => s.trim()).filter(Boolean);
}

function tabFromPath(pathname) {
  const normalized = (pathname || BASE_PATH).split(/[?#]/)[0].replace(/\/+$/, "");
  if (normalized === `${BASE_PATH}/logs`) return "logs";
  if (normalized === `${BASE_PATH}/lists`) return "lists";
  if (normalized === `${BASE_PATH}/reputation`) return "reputation";
  if (normalized === `${BASE_PATH}/settings`) return "settings";
  if (normalized === `${BASE_PATH}/akismet`) return "akismet";
  if (normalized === `${BASE_PATH}/sandbox`) return "sandbox";
  return "overview";
}

function formatTimeOnly(date, locale) {
  return date.toLocaleTimeString(locale || undefined, { hour: "2-digit", minute: "2-digit", second: "2-digit" });
}

function formatDateTime(iso, locale) {
  if (!iso) return "—";
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? String(iso) : d.toLocaleString(locale || undefined);
}

function badge(text, tone = "") {
  return node("span", tone ? `np-badge np-badge--${tone}` : "np-badge", text);
}

function verdictTone(verdict) {
  switch (verdict) {
    case "spam":
    case "discarded":
      return "danger";
    case "suspect":
      return "warning";
    case "ham":
      return "success";
    default:
      return "";
  }
}

function verdictLabel(verdict) {
  switch (verdict) {
    case "spam": return t("Spam");
    case "discarded": return t("Discarded");
    case "suspect": return t("Suspect");
    case "ham": return t("Ham");
    default: return verdict || "—";
  }
}

function commentStatusLabel(status) {
  switch (status) {
    case "approved": return t("Approved");
    case "pending": return t("Pending");
    case "spam": return t("Spam");
    case "trashed": return t("Trashed");
    case "discarded": return t("Discarded");
    default: return status || "—";
  }
}

function engineLabel(engine) {
  switch (engine) {
    case "local": return t("Local Scoring");
    case "akismet": return t("Akismet");
    case "hybrid": return t("Hybrid");
    case "blocklist": return t("Blocklist");
    case "allowlist": return t("Allowlist");
    case "fallback": return t("Fallback");
    default: return engine || "—";
  }
}

function sourceLabel(source) {
  switch (source) {
    case "live": return t("Live submission");
    case "scan": return t("Batch scan");
    case "recheck": return t("Delayed recheck");
    default: return source || "—";
  }
}

function modeLabel(mode) {
  switch (mode) {
    case "local_only": return t("Local Only");
    case "akismet_only": return t("Akismet Only");
    case "hybrid": return t("Hybrid (Local + Akismet)");
    case "disabled": return t("Paused");
    default: return mode || "—";
  }
}

function presetLabel(preset) {
  switch (preset) {
    case "relaxed": return t("Relaxed");
    case "balanced": return t("Balanced");
    case "strict": return t("Strict");
    case "custom": return t("Custom");
    default: return preset || "—";
  }
}

function akismetStatusLabel(status) {
  switch (status) {
    case "valid": return t("Verified");
    case "invalid": return t("Invalid");
    case "unconfigured": return t("Not configured");
    case "error": return t("Connection error");
    default: return status || t("Not configured");
  }
}

function reputationKindLabel(kind) {
  switch (kind) {
    case "ip": return t("IP Address");
    case "email_domain": return t("Email Domain");
    case "url_domain": return t("Link Domain");
    default: return kind || "—";
  }
}

function dimensionLabel(dim) {
  switch (dim) {
    case "links": return t("Links");
    case "obfuscation": return t("Obfuscation");
    case "semantics": return t("Promo & Spam Words");
    case "metadata": return t("Metadata");
    case "behavior": return t("Duplicates & Reputation");
    case "trust": return t("Trust Credit");
    default: return dim;
  }
}

function signalDetailText(sig) {
  const detail = sig.detail || "";
  const afterColon = (prefix) => (detail.startsWith(prefix) ? detail.slice(prefix.length).trim() : detail);
  switch (sig.code) {
    case "manual_allowlist": return t("Matched allowlist");
    case "manual_blocklist": return t("Matched blocklist");
    case "links_many_domains":
    case "links_multiple_domains":
    case "links_two_domains": {
      const m = detail.match(/^(\d+)/);
      return m ? t("{0} external link domains", m[1]) : t("Multiple external link domains");
    }
    case "link_only_body": return t("Mostly external links");
    case "url_shortener": return t("Contains URL shortener");
    case "high_risk_tld_or_ip": return t("High-risk TLD or IP link");
    case "anchor_domain_mismatch": return t("Link text differs from destination");
    case "author_url_promo": return t("Author name or URL looks promotional");
    case "bbcode_markup": return t("Contains BBCode link");
    case "hidden_or_dangerous_html": return t("Hidden styles or unsafe HTML");
    case "unicode_obfuscation": return t("Invisible characters or homoglyph obfuscation");
    case "repetition_or_shouting": return t("Excessive repetition or all-caps");
    case "spam_phrase_strong": return t("Matched high-risk phrase: {0}", afterColon("Matched phrase:"));
    case "spam_phrase_weak": return t("Matched promotional phrase: {0}", afterColon("Matched promotional phrase:"));
    case "contact_solicitation_pair": return t("Promotional intent with contact info");
    case "contact_short_body": return t("Short comment with contact info");
    case "script_mismatch": return t("Non-Chinese comment with link on Chinese post");
    case "disposable_email": return t("Disposable email domain: {0}", afterColon("Disposable email domain:"));
    case "missing_user_agent": return t("Missing User-Agent");
    case "scripted_user_agent": return t("Automated client User-Agent");
    case "suspicious_author_name": return t("Suspicious author name");
    case "cross_post_duplicate": return t("Repeated across multiple posts");
    case "same_author_duplicate": return t("Repeated within 24 hours");
    case "ip_burst_high":
    case "ip_burst_moderate": return t("High submission rate from same IP");
    case "human_reputation": return t("Prior spam history from this source");
    case "authenticated_user": return t("Signed-in user");
    case "approved_user_history": return t("Previously approved author");
    case "akismet_spam": return t("Flagged as spam by Akismet");
    case "akismet_ham": return t("Cleared by Akismet");
    case "akismet_fallback": return t("Akismet unavailable; fallback applied");
    case "akismet_recheck_spam": return t("Flagged on Akismet recheck");
    default: return detail || sig.code;
  }
}

function confirmDialog(mountRoot, title, description, confirmLabel, loadingLabel, onConfirm) {
  const previous = document.activeElement;
  const dialog = node("dialog", "np-dialog np-dialog--sm");
  const titleId = `antispam-dialog-${Date.now()}`;
  dialog.setAttribute("aria-labelledby", titleId);

  const head = node("div", "np-dialog__head");
  const titles = node("div", "np-dialog__titles");
  const heading = node("h2", "np-dialog__title", title);
  heading.id = titleId;
  titles.append(heading);
  head.append(titles);

  const body = node("div", "np-dialog__body");
  body.append(node("p", "", description));

  const foot = node("div", "np-dialog__foot");
  const cancelBtn = button(t("Cancel"));
  const okBtn = button(confirmLabel, "danger");

  const close = () => {
    if (dialog.open) dialog.close();
  };
  cancelBtn.addEventListener("click", close);
  okBtn.addEventListener("click", async () => {
    setButtonLoading(okBtn, true, loadingLabel || t("Processing…"));
    cancelBtn.disabled = true;
    try {
      await onConfirm();
      close();
    } finally {
      setButtonLoading(okBtn, false, "", false);
      cancelBtn.disabled = false;
    }
  });
  dialog.addEventListener("close", () => {
    dialog.remove();
    if (previous?.isConnected) previous.focus();
  }, { once: true });

  foot.append(cancelBtn, okBtn);
  dialog.append(head, body, foot);
  mountRoot.append(dialog);
  dialog.showModal();
}

export default function mount(el, ctx) {
  const controller = new AbortController();
  const { signal } = controller;
  const apiBase = pluginApi(ctx, ctx.page);
  const locale = ctx.locale || undefined;

  async function request(path, method = "GET", body = undefined) {
    if (!apiBase) throw new ApiError(t("The Anti-Spam API is unavailable."), 0);
    if (method !== "GET" && (!ctx.csrf?.header || !ctx.csrf.token)) {
      throw new ApiError(t("Security token is missing. Reload the page and try again."), 0);
    }
    const opts = { method, signal };
    if (body !== undefined) opts.body = body;
    return apiFetch(ctx, `${apiBase}${path}`, opts);
  }

  const root = node("div", "np-admin-page antispam-admin");
  const tabs = node("nav", "np-tabs np-tabs--line antispam-tabs");
  tabs.setAttribute("role", "tablist");
  tabs.setAttribute("aria-label", t("Anti-Spam sections"));

  const tabSpecs = [
    ["overview", "", t("Overview")],
    ["logs", "/logs", t("Logs")],
    ["lists", "/lists", t("Lists")],
    ["reputation", "/reputation", t("Reputation")],
    ["settings", "/settings", t("Settings")],
    ["akismet", "/akismet", t("Akismet")],
    ["sandbox", "/sandbox", t("Sandbox")],
  ];

  const tabDefs = [];
  const panels = {};
  const panelHost = node("div", "antispam-panels");

  for (const [key, suffix, label] of tabSpecs) {
    const link = node("a", "np-tabs__item", label);
    link.id = `antispam-tab-${key}`;
    link.href = BASE_PATH + suffix;
    link.dataset.tab = key;
    link.dataset.enhanceNav = "false";
    link.setAttribute("role", "tab");
    link.setAttribute("aria-controls", `antispam-panel-${key}`);
    link.addEventListener("click", (e) => {
      if (e.defaultPrevented || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey || e.button !== 0) return;
      e.preventDefault();
      setTab(key, true);
    }, { signal });
    tabs.append(link);

    const panel = node("div", "antispam-panel");
    panel.id = `antispam-panel-${key}`;
    panel.setAttribute("role", "tabpanel");
    panel.setAttribute("aria-labelledby", link.id);
    panel.hidden = true;
    panels[key] = panel;
    panelHost.append(panel);
    tabDefs.push({ key, suffix, el: link });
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
    setTab(target.key, true);
    target.el.focus();
  }, { signal });

  const noticeHost = node("div", "np-admin-status antispam-status");
  noticeHost.setAttribute("aria-live", "polite");
  root.append(tabs, noticeHost, panelHost);
  el.replaceChildren(root);

  let activeTab = tabFromPath(window.location.pathname || ctx.page?.url);
  let state = {
    overview: null,
    settings: null,
    logs: null,
    reputation: null,
    logFilter: { verdict: "", engine: "", search: "", page: 1 },
  };
  let scanTimer = null;

  function stopScanPoll() {
    if (scanTimer) {
      window.clearInterval(scanTimer);
      scanTimer = null;
    }
  }

  function ensureScanPoll() {
    if (state.overview?.scan?.status === "running" && !scanTimer) {
      scanTimer = window.setInterval(() => {
        if (!signal.aborted && activeTab === "overview") loadOverview(true);
      }, 2500);
    } else if (state.overview?.scan?.status !== "running") {
      stopScanPoll();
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
      panels[key].hidden = !selected;
    }
  }

  function setTab(next, pushHistory) {
    const def = tabDefs.find((d) => d.key === next);
    if (!def) return;
    activeTab = next;
    noticeHost.replaceChildren();
    if (pushHistory) {
      const target = BASE_PATH + def.suffix;
      if (window.location.pathname.replace(/\/+$/, "") !== target) {
        window.history.pushState({ npAntiSpamTab: next }, "", target);
      }
    }
    syncTabs();
    loadActiveTab();
  }

  window.addEventListener("np:app-popstate", (event) => {
    if (signal.aborted || !root.isConnected) return;
    const normalized = window.location.pathname.replace(/\/+$/, "");
    const matched = tabDefs.find((d) => (BASE_PATH + d.suffix) === normalized);
    if (!matched) return;
    event.preventDefault();
    setTab(matched.key, false);
  }, { signal });

  function showLoading(panel) {
    panel.replaceChildren(node("div", "np-inline-alert np-inline-alert--info", t("Loading…")));
  }

  async function loadSettings() {
    state.settings = await request("/settings");
  }

  async function loadOverview(silent = false) {
    if (!silent && !state.overview) showLoading(panels.overview);
    try {
      const [overview, settings] = await Promise.all([request("/overview"), request("/settings")]);
      state.overview = overview;
      state.settings = settings;
      renderOverview();
      ensureScanPoll();
    } catch (err) {
      if (!signal.aborted && !isAbortError(err)) {
        feedback(noticeHost, t("Failed to load overview."), "danger", err?.message || "");
      }
    }
  }

  async function loadLogs() {
    if (!state.logs) showLoading(panels.logs);
    try {
      if (!state.settings) await loadSettings();
      const params = new URLSearchParams();
      if (state.logFilter.verdict) params.set("verdict", state.logFilter.verdict);
      if (state.logFilter.engine) params.set("engine", state.logFilter.engine);
      if (state.logFilter.search) params.set("search", state.logFilter.search);
      params.set("page", String(state.logFilter.page));
      params.set("pageSize", "20");
      state.logs = await request(`/logs?${params.toString()}`);
      renderLogs();
    } catch (err) {
      if (!signal.aborted && !isAbortError(err)) {
        feedback(noticeHost, t("Failed to load detection logs."), "danger", err?.message || "");
      }
    }
  }

  async function loadLists() {
    if (!state.settings) showLoading(panels.lists);
    try {
      await loadSettings();
      renderLists();
    } catch (err) {
      if (!signal.aborted && !isAbortError(err)) {
        feedback(noticeHost, t("Failed to load lists."), "danger", err?.message || "");
      }
    }
  }

  async function loadReputation(silent = false) {
    if (!silent && !state.reputation) showLoading(panels.reputation);
    try {
      const [settings, reputation] = await Promise.all([
        state.settings ? Promise.resolve(state.settings) : request("/settings"),
        request("/reputation"),
      ]);
      state.settings = settings;
      state.reputation = reputation;
      renderReputation();
    } catch (err) {
      if (!signal.aborted && !isAbortError(err)) {
        feedback(noticeHost, t("Failed to load source reputation."), "danger", err?.message || "");
      }
    }
  }

  async function loadSettingsTab() {
    if (!state.settings) showLoading(panels.settings);
    try {
      await loadSettings();
      renderSettings();
    } catch (err) {
      if (!signal.aborted && !isAbortError(err)) {
        feedback(noticeHost, t("Failed to load settings."), "danger", err?.message || "");
      }
    }
  }

  async function loadAkismetTab() {
    if (!state.settings) showLoading(panels.akismet);
    try {
      await loadSettings();
      renderAkismet();
    } catch (err) {
      if (!signal.aborted && !isAbortError(err)) {
        feedback(noticeHost, t("Failed to load Akismet settings."), "danger", err?.message || "");
      }
    }
  }

  function loadSandboxTab() {
    if (!panels.sandbox.firstElementChild) {
      renderSandbox();
    }
  }

  function loadActiveTab() {
    if (activeTab === "overview") return loadOverview();
    if (activeTab === "logs") return loadLogs();
    if (activeTab === "lists") return loadLists();
    if (activeTab === "reputation") return loadReputation();
    if (activeTab === "settings") return loadSettingsTab();
    if (activeTab === "akismet") return loadAkismetTab();
    return loadSandboxTab();
  }

  function renderOverview() {
    const o = state.overview;
    const s = state.settings;
    if (!o || !s) return;

    const rate30 = o.totalLast30Days > 0 ? `${Math.round((o.blockedLast30Days / o.totalLast30Days) * 100)}%` : "0%";
    const statsGrid = node("div", "np-kpi-grid");

    const statItems = [
      [t("Blocked (30 Days)"), String(o.blockedLast30Days), t("Block rate {0} ({1} checked)", rate30, o.totalLast30Days)],
      [t("Blocked (7 Days)"), String(o.blockedLast7Days), t("Today {0} · Discarded {1}", o.blockedToday, o.discardedLast30Days)],
      [t("Suspect (30 Days)"), String(o.suspectLast30Days), t("False positives {0} · Missed {1}", o.falsePositivesLast30Days, o.missedSpamLast30Days)],
      [t("Pending Comments"), String(o.pendingCommentsCount), t("Pending · {0} in Spam", o.spamCommentsCount)],
    ];

    for (const [label, val, sub] of statItems) {
      const box = node("div", "np-kpi");
      box.append(
        node("div", "np-kpi__label", label),
        node("div", "np-kpi__value", val),
        node("div", "np-kpi__sub", sub),
      );
      statsGrid.append(box);
    }

    const sc = o.scan || { status: "idle", checked: 0, markedSpam: 0, skipped: 0 };
    const scanBtn = button(t("Scan Pending"), "primary");
    if (sc.status === "running") {
      setButtonLoading(scanBtn, true, t("Scanning…"));
    } else {
      scanBtn.disabled = !s.canManage || !s.canModerateComments;
    }
    scanBtn.addEventListener("click", async () => {
      setButtonLoading(scanBtn, true, t("Starting…"));
      try {
        await request("/scan", "POST", {});
        feedback(noticeHost, t("Started scanning pending comments."), "success");
        await loadOverview(true);
      } catch (err) {
        feedback(noticeHost, t("Failed to start scan."), "danger", err?.message || "");
        setButtonLoading(scanBtn, false, "", !s.canManage || !s.canModerateComments);
      }
    });

    const openComments = node("a", "np-btn", t("Comments"));
    openComments.href = "/admin/comments?status=spam";
    const refreshBtn = button(t("Refresh"));
    refreshBtn.addEventListener("click", async () => {
      setButtonLoading(refreshBtn, true, t("Refreshing…"));
      await loadOverview(true);
      if (refreshBtn.isConnected) setButtonLoading(refreshBtn, false);
    });

    const actionsBar = node("div", "np-card-actions");
    actionsBar.append(scanBtn, openComments, refreshBtn);

    const telemetryBody = [statsGrid, actionsBar];
    if (sc.status === "running") {
      telemetryBody.push(
        node(
          "div",
          "np-inline-alert np-inline-alert--info",
          t("Scanning: {0} checked, {1} spam, {2} skipped.", sc.checked, sc.markedSpam, sc.skipped),
        ),
      );
    } else if (sc.status === "completed") {
      telemetryBody.push(
        node(
          "div",
          "np-inline-alert np-inline-alert--success",
          t("Last scan ({0}): {1} checked, {2} spam, {3} skipped.", formatDateTime(sc.completedAt, locale), sc.checked, sc.markedSpam, sc.skipped),
        ),
      );
    }

    const activeBadge = badge(modeLabel(o.mode), o.mode === "disabled" ? "" : "success");
    const telemetryCard = contentCard(
      t("Protection Overview"),
      telemetryBody,
      { headerBadges: [activeBadge] },
    );

    const statusBadges = [
      badge(t("Sensitivity: {0}", presetLabel(o.preset)), "info"),
      badge(
        o.hasAkismetKey
          ? t("Akismet: {0}", akismetStatusLabel(o.akismetKeyStatus))
          : t("Akismet: Not configured"),
        o.akismetKeyStatus === "valid" ? "success" : "",
      ),
    ];

    const engineEntries = Object.entries(o.byEngine30Days || {});
    let breakdownNode;
    if (engineEntries.length === 0) {
      const empty = node("div", "np-empty np-empty--compact");
      empty.append(node("p", "np-empty__text", t("No blocks recorded in the last 30 days.")));
      breakdownNode = empty;
    } else {
      const list = node("ul", "np-list np-list--striped");
      for (const [eng, count] of engineEntries.sort((a, b) => b[1] - a[1])) {
        const li = node("li", "np-list__item");
        li.append(
          node("span", "np-list__main", engineLabel(eng)),
          node("span", "np-count", String(count)),
        );
        list.append(li);
      }
      breakdownNode = list;
    }

    const breakdownCard = contentCard(
      t("30-Day Blocks by Source"),
      [breakdownNode],
      { headerBadges: statusBadges, flush: engineEntries.length > 0 },
    );

    panels.overview.replaceChildren(telemetryCard, breakdownCard);
  }

  function renderLogs() {
    const data = state.logs;
    const s = state.settings;
    if (!data || !s) return;

    const dataview = node("div", "np-dataview");
    const toolbar = node("form", "np-toolbar");

    const verdictSel = selectControl(
      "antispam-filter-verdict",
      state.logFilter.verdict,
      [
        ["", t("All verdicts")],
        ["spam", t("Spam")],
        ["discarded", t("Discarded")],
        ["suspect", t("Suspect")],
        ["ham", t("Ham")],
      ],
      "np-select np-select--auto",
    );
    verdictSel.setAttribute("aria-label", t("Filter by verdict"));

    const engineSel = selectControl(
      "antispam-filter-engine",
      state.logFilter.engine,
      [
        ["", t("All engines")],
        ["local", t("Local Scoring")],
        ["akismet", t("Akismet")],
        ["hybrid", t("Hybrid")],
        ["blocklist", t("Blocklist")],
        ["allowlist", t("Allowlist")],
        ["fallback", t("Fallback")],
      ],
      "np-select np-select--auto",
    );
    engineSel.setAttribute("aria-label", t("Filter by engine"));

    const searchInput = node("input", "np-input np-toolbar__search");
    searchInput.type = "search";
    searchInput.placeholder = t("Search author, content, domain or IP…");
    searchInput.setAttribute("aria-label", t("Search logs"));
    searchInput.value = state.logFilter.search;

    const filterBtn = button(t("Filter"), "", "submit");
    toolbar.addEventListener("submit", async (e) => {
      e.preventDefault();
      state.logFilter = {
        verdict: verdictSel.value,
        engine: engineSel.value,
        search: searchInput.value.trim(),
        page: 1,
      };
      setButtonLoading(filterBtn, true, t("Filtering…"));
      await loadLogs();
      if (filterBtn.isConnected) setButtonLoading(filterBtn, false);
    });

    toolbar.append(verdictSel, engineSel, searchInput, filterBtn);

    const toolbarEnd = node("div", "np-toolbar__end");
    if (s.canManage) {
      const clearBtn = button(t("Clear Logs"), "danger-quiet");
      clearBtn.addEventListener("click", () => {
        confirmDialog(
          root,
          t("Clear Logs"),
          t("Clear all logs? Comments themselves will not be deleted."),
          t("Clear Logs"),
          t("Clearing…"),
          async () => {
            try {
              await request("/logs", "DELETE");
              feedback(noticeHost, t("Logs cleared."), "success");
              state.logFilter.page = 1;
              await loadLogs();
            } catch (err) {
              feedback(noticeHost, t("Failed to clear logs."), "danger", err?.message || "");
            }
          },
        );
      });
      toolbarEnd.append(clearBtn);
    }
    toolbar.append(toolbarEnd);

    const tableWrap = node("div", "np-table-wrap");
    const table = node("table", "np-table");
    const thead = node("thead");
    const headRow = node("tr");
    for (const h of [t("Time"), t("Verdict"), t("Engine"), t("Comment")]) {
      headRow.append(node("th", "", h));
    }
    thead.append(headRow);
    table.append(thead);

    const tbody = node("tbody");
    if (data.items.length === 0) {
      const emptyRow = node("tr", "np-table__empty");
      const td = node("td", "", t("No logs yet."));
      td.colSpan = 4;
      emptyRow.append(td);
      tbody.append(emptyRow);
    } else {
      for (const item of data.items) {
        const tr = node("tr");
        tr.append(node("td", "np-col-time", formatDateTime(item.occurredAt, locale)));

        const verdictCell = node("td");
        verdictCell.append(
          badge(`${verdictLabel(item.suggestedVerdict)} · ${item.score}`, verdictTone(item.suggestedVerdict)),
        );
        if (item.finalStatus && item.finalStatus !== item.suggestedVerdict) {
          verdictCell.append(
            node("span", "np-cell-sub", t("Status: {0}", commentStatusLabel(item.finalStatus))),
          );
        }
        tr.append(verdictCell);

        const engCell = node("td");
        engCell.append(node("div", "", engineLabel(item.engine)));
        if (item.source && item.source !== "live") {
          engCell.append(node("span", "np-cell-sub", sourceLabel(item.source)));
        }
        tr.append(engCell);

        const detailCell = node("td", "antispam-table-cell-body");
        detailCell.append(node("strong", "", item.authorName || t("Anonymous")));
        const metaParts = [item.ipDisplay, item.emailDomain, item.urlDomain].filter(Boolean);
        if (metaParts.length > 0) {
          detailCell.append(node("span", "np-cell-sub", metaParts.join(" · ")));
        }
        detailCell.append(node("div", "antispam-excerpt", item.bodyExcerpt || "—"));

        if (item.signals && item.signals.length > 0) {
          const details = node("details", "antispam-details");
          details.append(node("summary", "", t("Matched signals ({0})", item.signals.length)));
          const sigList = node("ul", "np-list np-list--striped");
          for (const sig of item.signals) {
            const li = node("li", "np-list__item");
            li.append(node("span", "np-list__main", `[${dimensionLabel(sig.dimension)}] ${signalDetailText(sig)}`));
            const deltaText = sig.delta > 0 ? `+${sig.delta}` : String(sig.delta);
            li.append(node("span", sig.delta < 0 ? "antispam-delta--neg" : "antispam-delta--pos", deltaText));
            sigList.append(li);
          }
          details.append(sigList);
          detailCell.append(details);
        }

        const rowActions = node("div", "np-row-actions is-visible");
        if (item.commentId) {
          const editLink = node("a", "", t("Edit"));
          editLink.href = `/admin/comments/${item.commentId}`;
          rowActions.append(editLink);
          if (s.canManage && s.canModerateComments) {
            const targetStatus = item.finalStatus === "spam" ? "approved" : "spam";
            const modOrigLabel = targetStatus === "approved" ? t("Approve") : t("Mark Spam");
            const modBtn = node(
              "button",
              targetStatus === "approved" ? "is-success" : "is-danger",
              modOrigLabel,
            );
            modBtn.type = "button";
            modBtn.addEventListener("click", async () => {
              modBtn.disabled = true;
              modBtn.setAttribute("aria-busy", "true");
              modBtn.textContent = t("Processing…");
              try {
                await request(`/comments/${item.commentId}/status?status=${targetStatus}`, "POST", {});
                feedback(noticeHost, t("Comment status updated."), "success");
                await loadLogs();
              } catch (err) {
                feedback(noticeHost, t("Failed to update comment status."), "danger", err?.message || "");
                modBtn.removeAttribute("aria-busy");
                modBtn.textContent = modOrigLabel;
                modBtn.disabled = false;
              }
            });
            rowActions.append(modBtn);
          }
        }
        if (s.canManage && item.urlDomain) {
          const blockDomOrig = t("Block Domain");
          const blockDomBtn = node("button", "is-warning", blockDomOrig);
          blockDomBtn.type = "button";
          blockDomBtn.addEventListener("click", async () => {
            blockDomBtn.disabled = true;
            blockDomBtn.setAttribute("aria-busy", "true");
            blockDomBtn.textContent = t("Processing…");
            try {
              await request("/lists", "POST", { listType: "block_domain", value: item.urlDomain });
              feedback(noticeHost, t("Added {0} to blocked domains.", item.urlDomain), "success");
            } catch (err) {
              feedback(noticeHost, t("Failed to update list."), "danger", err?.message || "");
            } finally {
              if (blockDomBtn.isConnected) {
                blockDomBtn.removeAttribute("aria-busy");
                blockDomBtn.textContent = blockDomOrig;
                blockDomBtn.disabled = false;
              }
            }
          });
          rowActions.append(blockDomBtn);
        }
        if (rowActions.childElementCount > 0) {
          detailCell.append(rowActions);
        }

        tr.append(detailCell);
        tbody.append(tr);
      }
    }
    table.append(tbody);
    tableWrap.append(table);

    const totalPages = Math.max(1, Math.ceil(data.total / data.pageSize));
    const bottomBar = node("div", "np-toolbar");
    const pagerEnd = node("div", "np-toolbar__end");
    const pager = node("div", totalPages <= 1 ? "np-pager np-pager--one" : "np-pager");
    pager.append(node("span", "np-pager__total", t("{0} items", data.total)));

    const nav = node("div", "np-pager__nav");
    const prevBtn = node("button", "np-pager__btn", "‹");
    prevBtn.type = "button";
    prevBtn.setAttribute("aria-label", t("Previous"));
    if (data.page <= 1) {
      prevBtn.disabled = true;
      prevBtn.setAttribute("aria-disabled", "true");
    } else {
      prevBtn.addEventListener("click", () => {
        state.logFilter.page = Math.max(1, data.page - 1);
        loadLogs();
      });
    }

    const pageInfo = node("span", "antispam-pager-label", t("Page {0} of {1}", data.page, totalPages));

    const nextBtn = node("button", "np-pager__btn", "›");
    nextBtn.type = "button";
    nextBtn.setAttribute("aria-label", t("Next"));
    if (data.page >= totalPages) {
      nextBtn.disabled = true;
      nextBtn.setAttribute("aria-disabled", "true");
    } else {
      nextBtn.addEventListener("click", () => {
        state.logFilter.page = data.page + 1;
        loadLogs();
      });
    }

    nav.append(prevBtn, pageInfo, nextBtn);
    pager.append(nav);
    pagerEnd.append(pager);
    bottomBar.append(pagerEnd);

    dataview.append(toolbar, tableWrap, bottomBar);
    panels.logs.replaceChildren(dataview);
  }

  function renderLists() {
    const s = state.settings;
    if (!s) return;

    const makeTextArea = (id, arr) => {
      const ta = node("textarea", "np-textarea np-textarea--mono");
      ta.id = id;
      ta.rows = 4;
      ta.value = (arr || []).join("\n");
      return ta;
    };

    const allowIps = makeTextArea("as-allow-ips", s.allowIps);
    const allowEmails = makeTextArea("as-allow-emails", s.allowEmails);
    const blockIps = makeTextArea("as-block-ips", s.blockIps);
    const blockEmails = makeTextArea("as-block-emails", s.blockEmails);
    const blockDomains = makeTextArea("as-block-domains", s.blockDomains);
    const customPhrases = makeTextArea("as-custom-phrases", s.customSpamPhrases);
    const customDisposable = makeTextArea("as-custom-disposable", s.customDisposableDomains);

    const listsCard = settingsCard(t("Lists & Custom Rules"), !s.canManage, [
      controlRow(t("IP Allowlist"), allowIps, t("One IP or CIDR per line (e.g. 10.0.0.0/24). Skips anti-spam checks.")),
      controlRow(t("Email & Domain Allowlist"), allowEmails, t("One per line, e.g. trusted@example.com or @example.org.")),
      controlRow(t("IP Blocklist"), blockIps, t("One per line. Immediately marked as spam.")),
      controlRow(t("Email & Domain Blocklist"), blockEmails, t("One per line. Immediately marked as spam.")),
      controlRow(t("Blocked Link Domains"), blockDomains, t("One domain per line; includes subdomains.")),
      controlRow(t("Custom Spam Words"), customPhrases, t("One word or phrase per line; strongly increases spam score.")),
      controlRow(t("Disposable Email Domains"), customDisposable, t("One domain per line, appended to the built-in list.")),
    ]);

    const form = node("form", "antispam-form");
    const saveBar = createSaveBar(t("Save Changes"), s.canManage);
    form.append(listsCard, saveBar.bar);

    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      saveBar.setSaving(t("Saving…"));
      try {
        state.settings = await request("/settings", "PUT", {
          version: state.settings.version,
          allowIps: linesToArray(allowIps),
          allowEmails: linesToArray(allowEmails),
          blockIps: linesToArray(blockIps),
          blockEmails: linesToArray(blockEmails),
          blockDomains: linesToArray(blockDomains),
          customSpamPhrases: linesToArray(customPhrases),
          customDisposableDomains: linesToArray(customDisposable),
        });
        saveBar.setSaved(formatTimeOnly(new Date(), locale), state.settings.canManage);
        feedback(noticeHost, t("Lists and rules saved."), "success");
      } catch (err) {
        saveBar.setError(state.settings?.canManage);
        feedback(noticeHost, t("Failed to save lists."), "danger", err?.message || "");
      }
    });

    panels.lists.replaceChildren(form);
  }

  function renderReputation() {
    const s = state.settings;
    const rep = state.reputation;
    if (!s || !rep) return;

    const repWrap = node("div", "np-table-wrap");
    const repTable = node("table", "np-table");
    const thead = node("thead");
    const hr = node("tr");
    for (const h of [t("Kind"), t("Source"), t("Weight (Spam / Ham)"), t("History"), t("Updated"), t("Action")]) {
      hr.append(node("th", "", h));
    }
    thead.append(hr);
    repTable.append(thead);

    const tbody = node("tbody");
    if (rep.items.length === 0) {
      const tr = node("tr", "np-table__empty");
      const td = node("td", "", t("No reputation entries yet."));
      td.colSpan = 6;
      tr.append(td);
      tbody.append(tr);
    } else {
      for (const item of rep.items) {
        const tr = node("tr");
        const kindTd = node("td");
        kindTd.append(badge(reputationKindLabel(item.kind)));
        tr.append(
          kindTd,
          node("td", "", item.displayKey),
          node("td", "np-num", `${item.effectiveSpamWeight} / ${item.effectiveHamWeight}`),
          node("td", "", t("{0} spam · {1} ham", item.spamEvents, item.hamEvents)),
          node("td", "np-col-time", formatDateTime(item.updatedAt, locale)),
        );
        const td = node("td", "np-col-actions");
        if (s.canManage) {
          const resetBtn = button(t("Reset"), "sm");
          resetBtn.addEventListener("click", async () => {
            setButtonLoading(resetBtn, true, t("Resetting…"));
            try {
              await request(`/reputation/${item.id}`, "DELETE");
              feedback(noticeHost, t("Reputation entry removed."), "success");
              await loadReputation(true);
            } catch (err) {
              feedback(noticeHost, t("Failed to remove reputation entry."), "danger", err?.message || "");
              if (resetBtn.isConnected) setButtonLoading(resetBtn, false);
            }
          });
          td.append(resetBtn);
        }
        tr.append(td);
        tbody.append(tr);
      }
    }
    repTable.append(tbody);
    repWrap.append(repTable);

    const refreshRepBtn = button(t("Refresh"), "sm");
    refreshRepBtn.addEventListener("click", async () => {
      setButtonLoading(refreshRepBtn, true, t("Refreshing…"));
      await loadReputation(true);
      if (refreshRepBtn.isConnected) setButtonLoading(refreshRepBtn, false);
    });

    const repCard = contentCard(
      t("Source Reputation"),
      [repWrap],
      {
        headerBadges: [badge(t("{0} items", rep.items.length)), refreshRepBtn],
        desc: t("Learned automatically from moderator decisions and decays over time. Public email and major platform domains are excluded."),
        flush: true,
      },
    );

    panels.reputation.replaceChildren(repCard);
  }

  function renderSettings(savedAt = "") {
    const s = state.settings;
    if (!s) return;

    const modeSel = selectControl("as-mode", s.mode, [
      ["local_only", t("Local Only")],
      ["hybrid", t("Hybrid (Local + Akismet)")],
      ["akismet_only", t("Akismet Only")],
      ["disabled", t("Paused")],
    ]);

    const presetSel = selectControl("as-preset", s.preset, [
      ["relaxed", t("Relaxed (40 / 68 / 88)")],
      ["balanced", t("Balanced (30 / 55 / 82)")],
      ["strict", t("Strict (22 / 48 / 75)")],
      ["custom", t("Custom")],
    ]);

    const suspectIn = numberInput("as-suspect", s.suspectThreshold, 1, 97, "np-input");
    const spamIn = numberInput("as-spam", s.spamThreshold, 2, 98, "np-input");
    const discardIn = numberInput("as-discard", s.discardThreshold, 3, 100, "np-input");

    presetSel.addEventListener("change", () => {
      if (presetSel.value === "relaxed") { suspectIn.value = "40"; spamIn.value = "68"; discardIn.value = "88"; }
      else if (presetSel.value === "balanced") { suspectIn.value = "30"; spamIn.value = "55"; discardIn.value = "82"; }
      else if (presetSel.value === "strict") { suspectIn.value = "22"; spamIn.value = "48"; discardIn.value = "75"; }
    });
    for (const numEl of [suspectIn, spamIn, discardIn]) {
      numEl.addEventListener("input", () => {
        presetSel.value = "custom";
      });
    }

    const thresholdWrap = node("div", "antispam-thresholds");
    const fieldBox = (lbl, inp) => {
      const f = node("div", "np-field");
      const l = node("label", "np-label", lbl);
      l.htmlFor = inp.id;
      f.append(l, inp);
      return f;
    };
    thresholdWrap.append(
      fieldBox(t("Suspect"), suspectIn),
      fieldBox(t("Spam"), spamIn),
      fieldBox(t("Discard"), discardIn),
    );

    const discardHighChk = checkInput("as-discard-high", s.discardHighConfidence);
    const enableLinksChk = checkInput("as-enable-links", s.enableLinks);
    const enableObfChk = checkInput("as-enable-obf", s.enableObfuscation);
    const enableSemChk = checkInput("as-enable-sem", s.enableSemantics);
    const enableMetaChk = checkInput("as-enable-meta", s.enableMetadata);
    const enableBehChk = checkInput("as-enable-beh", s.enableBehavior);
    const enableScriptChk = checkInput("as-enable-script", s.enableScriptMismatch);
    const spamDaysIn = numberInput("as-spam-days", s.spamRetentionDays, 0, 3650);
    const logDaysIn = numberInput("as-log-days", s.logRetentionDays, 1, 3650);

    const engineCard = settingsCard(t("Detection Engine"), !s.canManage, [
      controlRow(t("Operating Mode"), modeSel, t("Choose local detection, Akismet cloud, or both.")),
      controlRow(t("Sensitivity"), presetSel, t("Multiple matching signals are required before marking a comment as spam.")),
      controlRow(t("Score Thresholds"), thresholdWrap, t("Must satisfy 0 < Suspect < Spam < Discard ≤ 100.")),
      switchRow(t("Discard high-risk spam"), discardHighChk, t("Drop extreme spam directly without saving it to the database.")),
      switchRow(t("External links"), enableLinksChk),
      switchRow(t("Text obfuscation & bots"), enableObfChk),
      switchRow(t("Promotional phrases"), enableSemChk),
      switchRow(t("Sender metadata"), enableMetaChk),
      switchRow(t("Duplicates & reputation"), enableBehChk),
      switchRow(t("Non-Chinese link boost"), enableScriptChk, t("Adds light risk weight to non-Chinese comments with links on Chinese posts.")),
    ]);

    const retentionCard = settingsCard(t("Cleanup & Retention"), !s.canManage, [
      controlRow(t("Auto-delete spam (days)"), spamDaysIn, t("Set to 0 to disable. Comments with replies are preserved.")),
      controlRow(t("Log retention (days)"), logDaysIn),
    ]);

    const settingsForm = node("form", "antispam-form");
    const saveBar = createSaveBar(t("Save Settings"), s.canManage);
    if (savedAt) saveBar.setSaved(savedAt, s.canManage);
    settingsForm.append(engineCard, retentionCard, saveBar.bar);

    settingsForm.addEventListener("submit", async (e) => {
      e.preventDefault();
      const suspect = Number(suspectIn.value);
      const spam = Number(spamIn.value);
      const discard = Number(discardIn.value);
      if (!(suspect > 0 && suspect < spam && spam < discard && discard <= 100)) {
        feedback(noticeHost, t("Thresholds must satisfy 0 < Suspect < Spam < Discard ≤ 100."), "danger");
        return;
      }
      saveBar.setSaving(t("Saving…"));
      try {
        state.settings = await request("/settings", "PUT", {
          version: state.settings.version,
          mode: modeSel.value,
          preset: presetSel.value,
          suspectThreshold: suspect,
          spamThreshold: spam,
          discardThreshold: discard,
          discardHighConfidence: discardHighChk.checked,
          enableLinks: enableLinksChk.checked,
          enableObfuscation: enableObfChk.checked,
          enableSemantics: enableSemChk.checked,
          enableMetadata: enableMetaChk.checked,
          enableBehavior: enableBehChk.checked,
          enableScriptMismatch: enableScriptChk.checked,
          spamRetentionDays: Number(spamDaysIn.value),
          logRetentionDays: Number(logDaysIn.value),
        });
        const nextSavedAt = formatTimeOnly(new Date(), locale);
        feedback(noticeHost, t("Settings saved."), "success");
        renderSettings(nextSavedAt);
      } catch (err) {
        saveBar.setError(state.settings?.canManage);
        feedback(noticeHost, t("Failed to save settings."), "danger", err?.message || "");
      }
    });

    panels.settings.replaceChildren(settingsForm);
  }

  function renderAkismet(savedAt = "") {
    const s = state.settings;
    if (!s) return;

    const hybridSuspectChk = checkInput("as-hybrid-suspect", s.hybridCheckSuspectOnly);
    const skipPrivateChk = checkInput("as-skip-private", s.skipCloudOnPrivateContent);
    const akismetTestChk = checkInput("as-akismet-test", s.akismetTestMode);

    const fallbackSel = selectControl("as-fallback", s.akismetFallback, [
      ["hold_pending", t("Hold for moderation")],
      ["fallback_local", t("Use local scoring")],
    ]);

    const apiKeyInput = node("input", "np-input");
    apiKeyInput.id = "as-akismet-key";
    apiKeyInput.type = "password";
    apiKeyInput.autocomplete = "new-password";
    apiKeyInput.placeholder = s.hasAkismetKey ? t("Configured (leave blank to keep)") : t("Enter API key");
    apiKeyInput.disabled = !s.canManage || s.hasDeploymentAkismetKey;

    const statusBadge = badge(
      s.hasAkismetKey ? akismetStatusLabel(s.akismetKeyStatus) : t("Not configured"),
      s.akismetKeyStatus === "valid" ? "success" : s.akismetKeyStatus === "invalid" || s.akismetKeyStatus === "error" ? "danger" : "",
    );

    const verifyOut = node("div", "antispam-status");
    const verifyBtn = button(t("Verify Key"));
    verifyBtn.disabled = !s.canManage;
    verifyBtn.addEventListener("click", async () => {
      setButtonLoading(verifyBtn, true, t("Verifying…"));
      const enteredKey = apiKeyInput.value.trim();
      try {
        const res = await request("/akismet/verify", "POST", { apiKey: enteredKey || null });
        if (!enteredKey) {
          await loadSettings();
          statusBadge.className = res.status === "valid"
            ? "np-badge np-badge--success"
            : res.status === "invalid" || res.status === "error"
              ? "np-badge np-badge--danger"
              : "np-badge";
          statusBadge.textContent = akismetStatusLabel(res.status);
        }
        feedback(verifyOut, res.message || akismetStatusLabel(res.status), res.valid ? "success" : "danger");
      } catch (err) {
        feedback(verifyOut, t("Verification failed."), "danger", err?.message || "");
      } finally {
        if (verifyBtn.isConnected) setButtonLoading(verifyBtn, false, "", !s.canManage);
      }
    });

    const keyGroup = node("div", "np-input-group");
    keyGroup.append(apiKeyInput, verifyBtn);

    const clearKeyChk = checkInput("as-clear-key", false);
    clearKeyChk.disabled = !s.canManage || !s.hasAkismetKey || s.hasDeploymentAkismetKey;

    const akismetCard = settingsCard(
      t("Akismet Cloud Service"),
      !s.canManage,
      [
        controlRow(
          t("API Key"),
          keyGroup,
          s.hasDeploymentAkismetKey
            ? t("Managed by server configuration (AntiSpam:Akismet:ApiKey).")
            : t("Stored encrypted. Status: {0}", akismetStatusLabel(s.akismetKeyStatus)),
          [verifyOut],
        ),
        switchRow(t("Clear stored key"), clearKeyChk),
        controlRow(t("Fallback Policy"), fallbackSel, t("Used if Akismet times out or is unreachable, without blocking submissions.")),
        switchRow(t("Check suspect only"), hybridSuspectChk, t("Skip Akismet when local scoring clears a comment to save quota.")),
        switchRow(t("Keep private posts local"), skipPrivateChk, t("Keep comments on private or password-protected posts local.")),
        switchRow(t("Test mode"), akismetTestChk, t("For testing only; does not affect Akismet training.")),
      ],
      [statusBadge],
    );

    const akismetForm = node("form", "antispam-form");
    const saveBar = createSaveBar(t("Save Settings"), s.canManage);
    if (savedAt) saveBar.setSaved(savedAt, s.canManage);
    akismetForm.append(akismetCard, saveBar.bar);

    akismetForm.addEventListener("submit", async (e) => {
      e.preventDefault();
      saveBar.setSaving(t("Saving…"));
      try {
        state.settings = await request("/settings", "PUT", {
          version: state.settings.version,
          hybridCheckSuspectOnly: hybridSuspectChk.checked,
          akismetFallback: fallbackSel.value,
          akismetTestMode: akismetTestChk.checked,
          skipCloudOnPrivateContent: skipPrivateChk.checked,
          akismetApiKey: apiKeyInput.value.trim() || null,
          clearAkismetApiKey: clearKeyChk.checked,
        });
        const nextSavedAt = formatTimeOnly(new Date(), locale);
        feedback(noticeHost, t("Akismet settings saved."), "success");
        renderAkismet(nextSavedAt);
      } catch (err) {
        saveBar.setError(state.settings?.canManage);
        feedback(noticeHost, t("Failed to save Akismet settings."), "danger", err?.message || "");
      }
    });

    panels.akismet.replaceChildren(akismetForm);
  }

  function renderSandbox() {
    // 本地评分测试沙盒（独立表单，只读不写库）
    const sbAuthor = node("input", "np-input");
    sbAuthor.id = "as-sb-author";
    sbAuthor.placeholder = t("Author name");
    sbAuthor.value = "Visitor";

    const sbEmail = node("input", "np-input");
    sbEmail.id = "as-sb-email";
    sbEmail.placeholder = "visitor@example.com";

    const sbUrl = node("input", "np-input");
    sbUrl.id = "as-sb-url";
    sbUrl.placeholder = "https://...";

    const sbIp = node("input", "np-input");
    sbIp.id = "as-sb-ip";
    sbIp.placeholder = "203.0.113.50";
    sbIp.value = "203.0.113.50";

    const sbUa = node("input", "np-input");
    sbUa.id = "as-sb-ua";
    sbUa.value = "Mozilla/5.0";

    const sbAuthChk = checkInput("as-sb-auth", false);
    const sbHistChk = checkInput("as-sb-hist", false);

    const sbBody = node("textarea", "np-textarea");
    sbBody.id = "as-sb-body";
    sbBody.rows = 4;
    sbBody.placeholder = t("Enter sample comment text…");

    const sbResult = node("div", "antispam-sandbox-result");
    const fillSampleBtn = button(t("Fill Example"));
    fillSampleBtn.addEventListener("click", () => {
      sbAuthor.value = "PromoBot";
      sbEmail.value = "promo@yopmail.com";
      sbUrl.value = "https://bet888.xyz";
      sbIp.value = "192.0.2.50";
      sbUa.value = "python-requests/2.31";
      sbAuthChk.checked = false;
      sbHistChk.checked = false;
      sbBody.value = "[url=https://bet888.xyz]澳门新葡京 online casino bonus[/url] 加微咨询 vx: promo888";
    });

    const sandboxForm = node("form", "antispam-form");
    const sbFields = node("fieldset", "np-fieldset np-settings");
    sbFields.append(
      controlRow(t("Author"), sbAuthor),
      controlRow(t("Email"), sbEmail),
      controlRow(t("Website"), sbUrl),
      controlRow(t("IP Address"), sbIp),
      controlRow(t("User-Agent"), sbUa),
      switchRow(t("Signed-in user"), sbAuthChk),
      switchRow(t("Has approved history"), sbHistChk),
      controlRow(t("Comment"), sbBody),
    );

    const sbBar = createSaveBar(t("Run Test"), true, { staticBar: true, extraButtons: [fillSampleBtn] });
    sandboxForm.append(sbFields, sbBar.bar, sbResult);

    sandboxForm.addEventListener("submit", async (e) => {
      e.preventDefault();
      setButtonLoading(sbBar.saveBtn, true, t("Testing…"));
      try {
        const res = await request("/sandbox", "POST", {
          authorName: sbAuthor.value,
          authorEmail: sbEmail.value,
          authorUrl: sbUrl.value,
          ipAddress: sbIp.value,
          userAgent: sbUa.value,
          body: sbBody.value,
          isAuthenticated: sbAuthChk.checked,
          hasApprovedHistory: sbHistChk.checked,
        });
        const box = node("div", "antispam-sandbox-box");
        const top = node("div", "antispam-row");
        top.append(
          badge(`${verdictLabel(res.verdict)} · ${res.score}/100`, verdictTone(res.verdict)),
          badge(engineLabel(res.engine), "info"),
          node("span", "np-help", t("Dimensions hit: {0}", res.positiveDimensionsHit)),
        );
        box.append(top);

        const meters = node("div", "antispam-meters");
        for (const dim of res.dimensions || []) {
          const meter = node("div", "np-meter");
          meter.append(node("span", "", dimensionLabel(dim.dimension)));
          const track = node("div", "np-meter__track");
          const barCls = dim.dimension === "trust"
            ? "np-meter__bar antispam-meter-bar--trust"
            : dim.capped >= dim.cap && dim.cap > 0
              ? "np-meter__bar antispam-meter-bar--danger"
              : "np-meter__bar";
          const bar = node("div", barCls);
          const pct = dim.cap > 0 ? Math.min(100, Math.round((Math.abs(dim.capped) / dim.cap) * 100)) : 0;
          bar.style.width = `${pct}%`;
          track.append(bar);
          const capText = dim.dimension === "trust" ? -dim.cap : dim.cap;
          meter.append(track, node("span", "np-meter__val", `${dim.capped} / ${capText}`));
          meters.append(meter);
        }
        box.append(meters);

        if (res.signals && res.signals.length > 0) {
          const sigList = node("ul", "np-list np-list--striped");
          for (const sig of res.signals) {
            const li = node("li", "np-list__item");
            li.append(node("span", "np-list__main", `[${dimensionLabel(sig.dimension)}] ${signalDetailText(sig)}`));
            li.append(
              node(
                "span",
                sig.delta < 0 ? "antispam-delta--neg" : "antispam-delta--pos",
                sig.delta > 0 ? `+${sig.delta}` : String(sig.delta),
              ),
            );
            sigList.append(li);
          }
          box.append(sigList);
        }
        sbResult.replaceChildren(box);
      } catch (err) {
        feedback(sbResult, t("Test failed."), "danger", err?.message || "");
      } finally {
        setButtonLoading(sbBar.saveBtn, false);
      }
    });

    const sandboxCard = contentCard(
      t("Local Scoring Test"),
      [sandboxForm],
      { desc: t("Preview local scoring results without saving data or calling Akismet.") },
    );

    panels.sandbox.replaceChildren(sandboxCard);
  }

  syncTabs();
  loadActiveTab();
  return () => {
    stopScanPoll();
    controller.abort();
  };
}
