import { ApiError, apiFetch, createLocalizer, isAbortError, pluginApi } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress.mailer");
const t = (message, ...args) => localizer.sprintf(localizer.__(message), ...args);

const BASE_PATH = "/admin/mailer";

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

function badge(text, tone = "") {
  return node("span", tone ? `np-badge np-badge--${tone}` : "np-badge", text);
}

function checkInput(id, checked) {
  const el = node("input");
  el.type = "checkbox";
  el.id = id;
  el.checked = Boolean(checked);
  return el;
}

function numberInput(id, value, min, max, className = "np-input mailer-number") {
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
    const wrap = node("div", "mailer-head-badges");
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
      const wrap = node("div", "mailer-head-badges");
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

function tabFromPath(pathname) {
  const normalized = (pathname || BASE_PATH).split(/[?#]/)[0].replace(/\/+$/, "");
  if (normalized === `${BASE_PATH}/connections`) return "connections";
  if (normalized === `${BASE_PATH}/logs`) return "logs";
  if (normalized === `${BASE_PATH}/test`) return "test";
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

function providerLabel(provider) {
  switch (provider) {
    case "smtp": return t("SMTP");
    case "resend": return "Resend";
    case "postmark": return "Postmark";
    case "brevo": return "Brevo";
    case "sendgrid": return "SendGrid";
    case "mailgun": return "Mailgun";
    case "aliyun_dm": return t("Aliyun DirectMail");
    case "host": return t("Server Default");
    default: return provider || "—";
  }
}

function statusLabel(status) {
  switch (status) {
    case "sent": return t("Sent");
    case "test_sent": return t("Test Sent");
    case "failed": return t("Failed");
    case "test_failed": return t("Test Failed");
    case "queued": return t("Queued");
    case "retrying": return t("Retrying");
    default: return status || "—";
  }
}

function statusTone(status) {
  switch (status) {
    case "sent":
    case "test_sent":
      return "success";
    case "failed":
    case "test_failed":
      return "danger";
    case "queued":
    case "retrying":
      return "warning";
    default:
      return "";
  }
}

function connectionEndpointSummary(conn) {
  switch (conn.provider) {
    case "smtp":
      return `${conn.smtpHost}:${conn.smtpPort}`;
    case "mailgun":
      return `${conn.apiDomain} (${(conn.apiRegion || "us").toUpperCase()})`;
    case "aliyun_dm":
      return `${conn.apiRegion || "cn-hangzhou"}`;
    case "postmark":
      return conn.apiAccountId || "outbound";
    default:
      return conn.fromEmail || t("Default sender");
  }
}

function confirmDialog(mountRoot, title, description, confirmLabel, loadingLabel, onConfirm) {
  const previous = document.activeElement;
  const dialog = node("dialog", "np-dialog np-dialog--sm");
  const titleId = `mailer-dialog-${Date.now()}`;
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
      setButtonLoading(okBtn, false);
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
    if (!apiBase) throw new ApiError(t("Service unavailable. Reload the page and try again."), 0);
    if (method !== "GET" && (!ctx.csrf?.header || !ctx.csrf.token)) {
      throw new ApiError(t("Security token expired. Reload the page and try again."), 0);
    }
    const opts = { method, signal };
    if (body !== undefined) opts.body = body;
    return apiFetch(ctx, `${apiBase}${path}`, opts);
  }

  const root = node("div", "np-admin-page mailer-admin");
  const tabs = node("nav", "np-tabs np-tabs--line mailer-tabs");
  tabs.setAttribute("role", "tablist");
  tabs.setAttribute("aria-label", t("Mailer sections"));

  const tabSpecs = [
    ["overview", "", t("Overview")],
    ["connections", "/connections", t("Connections")],
    ["logs", "/logs", t("Logs")],
    ["test", "/test", t("Test Email")],
  ];

  const tabDefs = [];
  const panels = {};
  const panelHost = node("div", "mailer-panels");

  for (const [key, suffix, label] of tabSpecs) {
    const link = node("a", "np-tabs__item", label);
    link.id = `mailer-tab-${key}`;
    link.href = BASE_PATH + suffix;
    link.dataset.tab = key;
    link.dataset.enhanceNav = "false";
    link.setAttribute("role", "tab");
    link.setAttribute("aria-controls", `mailer-panel-${key}`);
    link.addEventListener("click", (e) => {
      if (e.defaultPrevented || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey || e.button !== 0) return;
      e.preventDefault();
      setTab(key, true);
    }, { signal });
    tabs.append(link);

    const panel = node("div", "mailer-panel");
    panel.id = `mailer-panel-${key}`;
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

  const noticeHost = node("div", "np-admin-status mailer-status");
  noticeHost.setAttribute("aria-live", "polite");
  root.append(tabs, noticeHost, panelHost);
  el.replaceChildren(root);

  let activeTab = tabFromPath(window.location.pathname || ctx.page?.url);
  const state = {
    overview: null,
    settings: null,
    logs: null,
    logFilter: { status: "", provider: "", search: "", page: 1 },
  };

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
        window.history.pushState({ npMailerTab: next }, "", target);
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

  async function loadOverview(silent = false) {
    if (!silent && !state.overview) showLoading(panels.overview);
    try {
      const [overview, settings] = await Promise.all([request("/overview"), request("/settings")]);
      state.overview = overview;
      state.settings = settings;
      renderOverview();
    } catch (err) {
      if (!signal.aborted && !isAbortError(err)) {
        feedback(noticeHost, t("Failed to load overview."), "danger", err?.message || "");
      }
    }
  }

  async function loadConnections(savedAt = "") {
    if (!state.settings) showLoading(panels.connections);
    try {
      state.settings = await request("/settings");
      renderConnections(savedAt);
    } catch (err) {
      if (!signal.aborted && !isAbortError(err)) {
        feedback(noticeHost, t("Failed to load connections."), "danger", err?.message || "");
      }
    }
  }

  async function loadLogs() {
    if (!state.logs) showLoading(panels.logs);
    try {
      if (!state.settings) state.settings = await request("/settings");
      const params = new URLSearchParams();
      if (state.logFilter.status) params.set("status", state.logFilter.status);
      if (state.logFilter.provider) params.set("provider", state.logFilter.provider);
      if (state.logFilter.search) params.set("search", state.logFilter.search);
      params.set("page", String(state.logFilter.page));
      params.set("pageSize", "20");
      state.logs = await request(`/logs?${params.toString()}`);
      renderLogs();
    } catch (err) {
      if (!signal.aborted && !isAbortError(err)) {
        feedback(noticeHost, t("Failed to load logs."), "danger", err?.message || "");
      }
    }
  }

  async function loadTestTab() {
    if (!state.settings) showLoading(panels.test);
    try {
      state.settings = await request("/settings");
      renderTestTab();
    } catch (err) {
      if (!signal.aborted && !isAbortError(err)) {
        feedback(noticeHost, t("Failed to load connections."), "danger", err?.message || "");
      }
    }
  }

  function loadActiveTab() {
    if (activeTab === "overview") return loadOverview();
    if (activeTab === "connections") return loadConnections();
    if (activeTab === "logs") return loadLogs();
    return loadTestTab();
  }

  function renderOverview() {
    const o = state.overview;
    const s = state.settings;
    if (!o || !s) return;

    const total30 = o.sentLast30Days + o.failedLast30Days;
    const rate = total30 > 0 ? `${Math.round((o.sentLast30Days / total30) * 100)}%` : "—";
    const statsGrid = node("div", "np-kpi-grid");
    const items = [
      [t("Sent (30 Days)"), String(o.sentLast30Days), t("Delivery rate {0}", rate)],
      [t("Sent (7 Days)"), String(o.sentLast7Days), t("Today {0} · Fallback {1}", o.sentToday, o.fallbackDeliveries30Days)],
      [t("Failed (30 Days)"), String(o.failedLast30Days), t("In queue: {0}", o.queuedCount)],
      [
        t("Primary Connection"),
        o.primaryConnectionName || (o.isConfigured ? t("Server Default") : t("Not configured")),
        o.fallbackConnectionName
          ? t("Fallback: {0}", o.fallbackConnectionName)
          : t("{0} connections", o.connectionsCount),
      ],
    ];

    for (const [label, val, sub] of items) {
      const box = node("div", "np-kpi");
      box.append(
        node("div", "np-kpi__label", label),
        node("div", "np-kpi__value", val),
        node("div", "np-kpi__sub", sub),
      );
      statsGrid.append(box);
    }

    const actions = node("div", "np-card-actions");
    const addOrConfigBtn = button(o.connectionsCount > 0 ? t("Manage Connections") : t("Add Connection"), "primary");
    addOrConfigBtn.addEventListener("click", () => setTab("connections", true));
    const testBtn = button(t("Send Test Email"));
    testBtn.addEventListener("click", () => setTab("test", true));
    const refreshBtn = button(t("Refresh"));
    refreshBtn.addEventListener("click", async () => {
      setButtonLoading(refreshBtn, true, t("Refreshing…"));
      await loadOverview(true);
      if (refreshBtn.isConnected) setButtonLoading(refreshBtn, false);
    });
    actions.append(addOrConfigBtn, testBtn, refreshBtn);

    const statusBadge = badge(
      o.isConfigured ? t("Ready") : t("Not configured"),
      o.isConfigured ? "success" : "warning",
    );
    const overviewCard = contentCard(
      t("Delivery Overview"),
      [statsGrid, actions],
      { headerBadges: [statusBadge] },
    );

    const entries = Object.entries(o.byProvider30Days || {});
    let providerNode;
    if (entries.length === 0) {
      const empty = node("div", "np-empty np-empty--compact");
      empty.append(node("p", "np-empty__text", t("No emails sent in the last 30 days.")));
      providerNode = empty;
    } else {
      const list = node("ul", "np-list np-list--striped");
      for (const [prov, count] of entries.sort((a, b) => b[1] - a[1])) {
        const li = node("li", "np-list__item");
        li.append(
          node("span", "np-list__main", providerLabel(prov)),
          node("span", "np-count", String(count)),
        );
        list.append(li);
      }
      providerNode = list;
    }

    const providerCard = contentCard(
      t("30-Day Deliveries by Provider"),
      [providerNode],
      { flush: entries.length > 0 },
    );

    const cards = [overviewCard, providerCard];
    if (o.recentFailures && o.recentFailures.length > 0) {
      const failList = node("ul", "np-list np-list--striped");
      for (const item of o.recentFailures) {
        const li = node("li", "np-list__item");
        const main = node("div", "np-list__main");
        main.append(
          node("strong", "", item.subject || t("(No subject)")),
          node("span", "np-cell-sub", `${item.toSummary} · ${formatDateTime(item.occurredAt, locale)}`),
        );
        if (item.errorMessage) {
          main.append(node("div", "mailer-error-text", item.errorMessage));
        }
        li.append(main, badge(providerLabel(item.provider), "danger"));
        failList.append(li);
      }
      cards.push(contentCard(t("Recent Failures"), [failList], { flush: true }));
    }

    panels.overview.replaceChildren(...cards);
  }

  function openConnectionModal(existing) {
    const isEdit = Boolean(existing);
    const previous = document.activeElement;
    const dialog = node("dialog", "np-dialog np-dialog--md");
    const titleId = `mailer-conn-dialog-${Date.now()}`;
    dialog.setAttribute("aria-labelledby", titleId);

    const head = node("div", "np-dialog__head");
    const titles = node("div", "np-dialog__titles");
    const heading = node("h2", "np-dialog__title", isEdit ? t("Edit Connection") : t("Add Connection"));
    heading.id = titleId;
    titles.append(heading);
    head.append(titles);

    const modalNotice = node("div", "mailer-status");
    const form = node("form", "mailer-dialog-form");

    const field = (labelText, control, helpText = "") => {
      const wrap = node("div", "np-field");
      const lbl = node("label", "np-label", labelText);
      if (control.id) lbl.htmlFor = control.id;
      wrap.append(lbl, control);
      if (helpText) wrap.append(node("p", "np-help", helpText));
      return wrap;
    };

    const providerSel = selectControl("ml-conn-provider", existing?.provider || "smtp", [
      ["smtp", t("SMTP")],
      ["resend", "Resend"],
      ["postmark", "Postmark"],
      ["brevo", "Brevo"],
      ["sendgrid", "SendGrid"],
      ["mailgun", "Mailgun"],
      ["aliyun_dm", t("Aliyun DirectMail")],
    ]);
    const nameIn = node("input", "np-input");
    nameIn.id = "ml-conn-name";
    nameIn.required = true;
    nameIn.placeholder = t("e.g. Primary SMTP");
    nameIn.value = existing?.name || "";

    const fromEmailIn = node("input", "np-input");
    fromEmailIn.id = "ml-conn-from-email";
    fromEmailIn.type = "email";
    fromEmailIn.placeholder = "noreply@example.com";
    fromEmailIn.value = existing?.fromEmail || "";

    const fromNameIn = node("input", "np-input");
    fromNameIn.id = "ml-conn-from-name";
    fromNameIn.placeholder = t("Optional display name");
    fromNameIn.value = existing?.fromName || "";

    const senderMatchIn = node("input", "np-input");
    senderMatchIn.id = "ml-conn-match";
    senderMatchIn.placeholder = t("Optional, e.g. @alerts.example.com");
    senderMatchIn.value = existing?.senderMatch || "";

    const timeoutIn = numberInput("ml-conn-timeout", existing?.timeoutSeconds || 20, 3, 60, "np-input");

    // SMTP 字段
    const smtpHostIn = node("input", "np-input");
    smtpHostIn.id = "ml-smtp-host";
    smtpHostIn.placeholder = "smtp.example.com";
    smtpHostIn.value = existing?.smtpHost || "";

    const smtpPortIn = numberInput("ml-smtp-port", existing?.smtpPort || 587, 1, 65535, "np-input");
    const smtpSecSel = selectControl("ml-smtp-sec", existing?.smtpSecurity || "auto", [
      ["auto", t("Auto")],
      ["starttls", "STARTTLS (587)"],
      ["ssl", "SSL / TLS (465)"],
      ["none", t("None")],
    ]);
    const smtpAuthChk = checkInput("ml-smtp-auth", existing ? existing.smtpAuth : true);
    const smtpUserIn = node("input", "np-input");
    smtpUserIn.id = "ml-smtp-user";
    smtpUserIn.autocomplete = "username";
    smtpUserIn.value = existing?.smtpUserName || "";

    // HTTP 服务商字段
    const domainIn = node("input", "np-input");
    domainIn.id = "ml-api-domain";
    domainIn.placeholder = "mg.example.com";
    domainIn.value = existing?.apiDomain || "";

    const regionSel = selectControl("ml-api-region", existing?.apiRegion || "us", [
      ["us", t("US (api.mailgun.net)")],
      ["eu", t("EU (api.eu.mailgun.net)")],
    ]);

    const aliyunRegionSel = selectControl("ml-aliyun-region", existing?.apiRegion || "cn-hangzhou", [
      ["cn-hangzhou", t("China Hangzhou (cn-hangzhou)")],
      ["ap-southeast-1", t("Singapore (ap-southeast-1)")],
      ["ap-southeast-2", t("Sydney (ap-southeast-2)")],
    ]);

    const accountIn = node("input", "np-input");
    accountIn.id = "ml-api-account";
    accountIn.value = existing?.apiAccountId || "";

    const secretIn = node("input", "np-input");
    secretIn.id = "ml-conn-secret";
    secretIn.type = "password";
    secretIn.autocomplete = "new-password";
    const isBoundaryChanged = () => {
      if (!existing) return false;
      const p = providerSel.value;
      if (p !== existing.provider) return true;
      if (p === "smtp") {
        return smtpHostIn.value.trim().toLowerCase() !== (existing.smtpHost || "").toLowerCase()
          || Number(smtpPortIn.value) !== Number(existing.smtpPort || 587);
      }
      if (p === "mailgun") return regionSel.value !== (existing.apiRegion || "us");
      if (p === "aliyun_dm") return aliyunRegionSel.value !== (existing.apiRegion || "cn-hangzhou");
      return false;
    };
    const updateSecretPlaceholder = () => {
      if (existing?.hasDeploymentSecret) {
        secretIn.placeholder = t("Managed by server configuration.");
      } else if (existing?.hasSecret && isBoundaryChanged()) {
        secretIn.placeholder = t("Required after changing provider or endpoint");
      } else if (existing?.hasSecret) {
        secretIn.placeholder = t("Configured (leave blank to keep)");
      } else {
        secretIn.placeholder = t("Enter key or password");
      }
    };
    if (existing?.hasDeploymentSecret) {
      secretIn.disabled = true;
      providerSel.disabled = true;
      smtpHostIn.disabled = true;
      smtpPortIn.disabled = true;
      regionSel.disabled = true;
      aliyunRegionSel.disabled = true;
    }
    updateSecretPlaceholder();
    smtpHostIn.addEventListener("input", updateSecretPlaceholder);
    smtpPortIn.addEventListener("input", updateSecretPlaceholder);
    regionSel.addEventListener("change", updateSecretPlaceholder);
    aliyunRegionSel.addEventListener("change", updateSecretPlaceholder);

    const enabledChk = checkInput("ml-conn-enabled", existing ? existing.enabled : true);
    const setPrimaryChk = checkInput("ml-conn-primary", existing ? existing.isPrimary : (state.settings?.connections.length === 0));

    const makeDialogCheck = (input, labelText) => {
      const wrap = node("label", "np-check mailer-dialog-check");
      wrap.append(input, node("span", "np-check__text", labelText));
      return wrap;
    };

    const syncSmtpAuthFields = () => {
      const isSmtp = providerSel.value === "smtp";
      const authOn = !isSmtp || smtpAuthChk.checked;
      smtpUserIn.disabled = isSmtp && !authOn;
      secretIn.disabled = Boolean(existing?.hasDeploymentSecret) || (isSmtp && !authOn);
    };

    const syncPrimaryFlag = () => {
      if (!enabledChk.checked) {
        setPrimaryChk.checked = false;
        setPrimaryChk.disabled = true;
      } else {
        setPrimaryChk.disabled = false;
      }
      priLabel.classList.toggle("is-disabled", setPrimaryChk.disabled);
    };

    const dynamicHost = node("div", "mailer-dialog-form");

    const renderProviderFields = () => {
      const p = providerSel.value;
      dynamicHost.replaceChildren();
      if (p === "smtp") {
        const g1 = node("div", "mailer-dialog-grid");
        g1.append(field(t("SMTP Host"), smtpHostIn), field(t("Port"), smtpPortIn));
        const g2 = node("div", "mailer-dialog-grid");
        g2.append(field(t("Encryption"), smtpSecSel), field(t("Username"), smtpUserIn));
        const authWrap = makeDialogCheck(smtpAuthChk, t("Require SMTP authentication"));
        dynamicHost.append(
          g1,
          g2,
          field(t("Password"), secretIn, existing?.hasDeploymentSecret ? t("Managed by server configuration.") : ""),
          authWrap,
        );
      } else if (p === "mailgun") {
        const g = node("div", "mailer-dialog-grid");
        g.append(field(t("Sending Domain"), domainIn), field(t("Region"), regionSel));
        dynamicHost.append(
          g,
          field(t("API Key"), secretIn, existing?.hasDeploymentSecret ? t("Managed by server configuration.") : ""),
        );
      } else if (p === "aliyun_dm") {
        accountIn.placeholder = "LTAI...";
        const g = node("div", "mailer-dialog-grid");
        g.append(field(t("AccessKey ID"), accountIn), field(t("Region"), aliyunRegionSel));
        dynamicHost.append(
          g,
          field(t("AccessKey Secret"), secretIn, existing?.hasDeploymentSecret ? t("Managed by server configuration.") : ""),
        );
      } else if (p === "postmark") {
        accountIn.placeholder = "outbound";
        if (!accountIn.value) accountIn.value = "outbound";
        const g = node("div", "mailer-dialog-grid");
        g.append(
          field(t("Server Token"), secretIn, existing?.hasDeploymentSecret ? t("Managed by server configuration.") : ""),
          field(t("Message Stream"), accountIn),
        );
        dynamicHost.append(g);
      } else {
        dynamicHost.append(
          field(t("API Key"), secretIn, existing?.hasDeploymentSecret ? t("Managed by server configuration.") : ""),
        );
      }
      syncSmtpAuthFields();
    };

    smtpAuthChk.addEventListener("change", syncSmtpAuthFields);
    providerSel.addEventListener("change", () => {
      renderProviderFields();
      updateSecretPlaceholder();
    });

    const topGrid = node("div", "mailer-dialog-grid");
    topGrid.append(field(t("Provider"), providerSel), field(t("Connection Name"), nameIn));

    const fromGrid = node("div", "mailer-dialog-grid");
    fromGrid.append(field(t("From Email"), fromEmailIn), field(t("From Name"), fromNameIn));

    const routeGrid = node("div", "mailer-dialog-grid");
    routeGrid.append(
      field(t("Sender Route"), senderMatchIn, t("Optional: match sender email or @domain to use this connection.")),
      field(t("Timeout (seconds)"), timeoutIn),
    );

    const flagsRow = node("div", "mailer-dialog-flags");
    const enLabel = makeDialogCheck(enabledChk, t("Enabled"));
    const priLabel = makeDialogCheck(setPrimaryChk, t("Set as primary"));
    flagsRow.append(enLabel, priLabel);
    enabledChk.addEventListener("change", syncPrimaryFlag);
    syncPrimaryFlag();
    renderProviderFields();

    form.append(modalNotice, topGrid, dynamicHost, fromGrid, routeGrid, flagsRow);

    const body = node("div", "np-dialog__body");
    body.append(form);

    const foot = node("div", "np-dialog__foot");
    const cancelBtn = button(t("Cancel"));
    const saveBtn = button(isEdit ? t("Save Changes") : t("Add Connection"), "primary", "submit");
    saveBtn.setAttribute("form", "mailer-conn-form");
    form.id = "mailer-conn-form";

    const close = () => {
      if (dialog.open) dialog.close();
    };
    cancelBtn.addEventListener("click", close);

    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      setButtonLoading(saveBtn, true, t("Saving…"));
      cancelBtn.disabled = true;
      modalNotice.replaceChildren();
      const p = providerSel.value;
      const payload = {
        expectedVersion: state.settings?.version || 0,
        name: nameIn.value.trim(),
        provider: p,
        enabled: enabledChk.checked,
        setAsPrimary: setPrimaryChk.checked,
        fromEmail: fromEmailIn.value.trim(),
        fromName: fromNameIn.value.trim(),
        senderMatch: senderMatchIn.value.trim(),
        smtpHost: p === "smtp" ? smtpHostIn.value.trim() : "",
        smtpPort: p === "smtp" ? Number(smtpPortIn.value) : 587,
        smtpSecurity: p === "smtp" ? smtpSecSel.value : "auto",
        smtpAuth: p === "smtp" ? smtpAuthChk.checked : false,
        smtpUserName: p === "smtp" ? smtpUserIn.value.trim() : "",
        apiDomain: p === "mailgun" ? domainIn.value.trim() : "",
        apiRegion: p === "mailgun" ? regionSel.value : (p === "aliyun_dm" ? aliyunRegionSel.value : ""),
        apiAccountId: p === "aliyun_dm" || p === "postmark" ? accountIn.value.trim() : "",
        secret: secretIn.value.trim() || null,
        timeoutSeconds: Number(timeoutIn.value) || 20,
      };

      try {
        state.settings = isEdit
          ? await request(`/connections/${encodeURIComponent(existing.id)}`, "PUT", payload)
          : await request("/connections", "POST", payload);
        close();
        feedback(noticeHost, isEdit ? t("Connection updated.") : t("Connection added."), "success");
        renderConnections();
      } catch (err) {
        feedback(modalNotice, t("Failed to save connection."), "danger", err?.message || "");
      } finally {
        if (saveBtn.isConnected) setButtonLoading(saveBtn, false);
        cancelBtn.disabled = false;
      }
    });

    dialog.addEventListener("close", () => {
      dialog.remove();
      if (previous?.isConnected) previous.focus();
    }, { once: true });

    foot.append(cancelBtn, saveBtn);
    dialog.append(head, body, foot);
    root.append(dialog);
    dialog.showModal();
  }

  function renderConnections(savedAt = "") {
    const s = state.settings;
    if (!s) return;

    const addBtn = button(t("Add Connection"), "primary sm");
    addBtn.disabled = !s.canManage;
    addBtn.addEventListener("click", () => openConnectionModal(null));

    const tableWrap = node("div", "np-table-wrap");
    const table = node("table", "np-table");
    const thead = node("thead");
    const hr = node("tr");
    for (const h of [t("Connection"), t("Provider"), t("Endpoint / Sender"), t("Role"), t("Actions")]) {
      hr.append(node("th", "", h));
    }
    thead.append(hr);
    table.append(thead);

    const tbody = node("tbody");
    if (s.connections.length === 0) {
      const tr = node("tr", "np-table__empty");
      const td = node(
        "td",
        "",
        s.hostTransportConfigured
          ? t("No custom connections yet. Currently using server default ({0}).", s.hostTransportName)
          : t("No connections configured yet. Add SMTP or an API provider to start sending."),
      );
      td.colSpan = 5;
      tr.append(td);
      tbody.append(tr);
    } else {
      for (const conn of s.connections) {
        const tr = node("tr");
        const nameTd = node("td");
        nameTd.append(node("strong", "", conn.name));
        if (conn.senderMatch) {
          nameTd.append(node("span", "np-cell-sub", t("Route: {0}", conn.senderMatch)));
        }
        tr.append(nameTd);

        const provTd = node("td");
        provTd.append(badge(providerLabel(conn.provider), "info"));
        tr.append(provTd);

        const epTd = node("td");
        epTd.append(node("div", "", connectionEndpointSummary(conn)));
        if (conn.fromEmail) {
          epTd.append(node("span", "np-cell-sub", conn.fromEmail));
        }
        tr.append(epTd);

        const roleTd = node("td");
        const roleWrap = node("div", "mailer-badges");
        if (!conn.enabled) roleWrap.append(badge(t("Disabled")));
        if (conn.isPrimary) roleWrap.append(badge(t("Primary"), "success"));
        if (conn.isFallback) roleWrap.append(badge(t("Fallback"), "warning"));
        if (conn.enabled && !conn.isPrimary && !conn.isFallback) roleWrap.append(badge(t("Standby")));
        roleTd.append(roleWrap);
        tr.append(roleTd);

        const actTd = node("td", "np-col-actions");
        if (s.canManage) {
          const rowActs = node("div", "np-row-actions is-visible");
          const editBtn = node("button", "", t("Edit"));
          editBtn.type = "button";
          editBtn.addEventListener("click", () => openConnectionModal(conn));
          rowActs.append(editBtn);

          if (conn.enabled && !conn.isPrimary) {
            const priBtn = node("button", "is-success", t("Set Primary"));
            priBtn.type = "button";
            priBtn.addEventListener("click", async () => {
              priBtn.disabled = true;
              priBtn.textContent = t("Processing…");
              try {
                state.settings = await request(`/connections/${encodeURIComponent(conn.id)}/primary`, "POST", {});
                feedback(noticeHost, t("Primary connection updated."), "success");
                renderConnections();
              } catch (err) {
                feedback(noticeHost, t("Operation failed."), "danger", err?.message || "");
                priBtn.disabled = false;
                priBtn.textContent = t("Set Primary");
              }
            });
            rowActs.append(priBtn);
          }

          if (conn.enabled && !conn.isPrimary) {
            const fbBtn = node("button", "", conn.isFallback ? t("Clear Fallback") : t("Set Fallback"));
            fbBtn.type = "button";
            fbBtn.addEventListener("click", async () => {
              fbBtn.disabled = true;
              fbBtn.textContent = t("Processing…");
              try {
                const suffix = conn.isFallback ? "?clear=true" : "";
                state.settings = await request(`/connections/${encodeURIComponent(conn.id)}/fallback${suffix}`, "POST", {});
                feedback(noticeHost, conn.isFallback ? t("Fallback cleared.") : t("Fallback connection updated."), "success");
                renderConnections();
              } catch (err) {
                feedback(noticeHost, t("Operation failed."), "danger", err?.message || "");
                fbBtn.disabled = false;
                fbBtn.textContent = conn.isFallback ? t("Clear Fallback") : t("Set Fallback");
              }
            });
            rowActs.append(fbBtn);
          }

          const delBtn = node("button", "is-danger", t("Delete"));
          delBtn.type = "button";
          delBtn.addEventListener("click", () => {
            confirmDialog(
              root,
              t("Delete Connection"),
              t("Delete connection \"{0}\"? This cannot be undone.", conn.name),
              t("Delete"),
              t("Deleting…"),
              async () => {
                try {
                  state.settings = await request(`/connections/${encodeURIComponent(conn.id)}`, "DELETE");
                  feedback(noticeHost, t("Connection deleted."), "success");
                  renderConnections();
                } catch (err) {
                  feedback(noticeHost, t("Failed to delete connection."), "danger", err?.message || "");
                }
              },
            );
          });
          rowActs.append(delBtn);
          actTd.append(rowActs);
        }
        tr.append(actTd);
        tbody.append(tr);
      }
    }
    table.append(tbody);
    tableWrap.append(table);

    const connCard = contentCard(
      t("Mail Connections"),
      [tableWrap],
      {
        headerBadges: [badge(t("{0} items", s.connections.length)), addBtn],
        desc: t("Configure SMTP or API providers. If the primary connection fails, delivery automatically switches to the fallback."),
        flush: true,
      },
    );

    // 全局发件策略与日志设置
    const defEmailIn = node("input", "np-input");
    defEmailIn.id = "ml-default-from-email";
    defEmailIn.type = "email";
    defEmailIn.placeholder = "noreply@example.com";
    defEmailIn.value = s.defaultFromEmail || "";

    const defNameIn = node("input", "np-input");
    defNameIn.id = "ml-default-from-name";
    defNameIn.placeholder = t("Defaults to site title");
    defNameIn.value = s.defaultFromName || "";

    const forceEmailChk = checkInput("ml-force-email", s.forceFromEmail);
    const forceNameChk = checkInput("ml-force-name", s.forceFromName);

    const replyToIn = node("input", "np-input");
    replyToIn.id = "ml-default-reply-to";
    replyToIn.type = "email";
    replyToIn.placeholder = "support@example.com";
    replyToIn.value = s.defaultReplyTo || "";

    const enableLogChk = checkInput("ml-enable-log", s.enableLogging);
    const storeBodyChk = checkInput("ml-store-body", s.storeBodyInLogs);
    const logDaysIn = numberInput("ml-log-days", s.logRetentionDays, 0, 3650);

    const policyCard = settingsCard(t("Sender & Logging"), !s.canManage, [
      controlRow(t("Default From Email"), defEmailIn, t("Used when an email does not specify a sender address.")),
      controlRow(t("Default From Name"), defNameIn),
      switchRow(t("Force From Email"), forceEmailChk, t("Override sender address across all outgoing site emails.")),
      switchRow(t("Force From Name"), forceNameChk, t("Override sender display name across all outgoing site emails.")),
      controlRow(t("Default Reply-To"), replyToIn),
      switchRow(t("Enable Email Logs"), enableLogChk),
      switchRow(t("Save Email Content"), storeBodyChk, t("Required for previewing and resending emails from logs.")),
      controlRow(t("Log Retention (days)"), logDaysIn, t("Set to 0 to keep logs indefinitely.")),
    ]);

    const settingsForm = node("form", "mailer-form");
    const saveBar = createSaveBar(t("Save Settings"), s.canManage);
    if (savedAt) saveBar.setSaved(savedAt, s.canManage);
    settingsForm.append(policyCard, saveBar.bar);

    settingsForm.addEventListener("submit", async (e) => {
      e.preventDefault();
      saveBar.setSaving(t("Saving…"));
      try {
        state.settings = await request("/settings", "PUT", {
          version: state.settings.version,
          defaultFromEmail: defEmailIn.value.trim(),
          defaultFromName: defNameIn.value.trim(),
          forceFromEmail: forceEmailChk.checked,
          forceFromName: forceNameChk.checked,
          defaultReplyTo: replyToIn.value.trim(),
          enableLogging: enableLogChk.checked,
          storeBodyInLogs: storeBodyChk.checked,
          logRetentionDays: Number(logDaysIn.value),
        });
        const nextSavedAt = formatTimeOnly(new Date(), locale);
        feedback(noticeHost, t("Settings saved."), "success");
        renderConnections(nextSavedAt);
      } catch (err) {
        saveBar.setError(state.settings?.canManage);
        feedback(noticeHost, t("Failed to save settings."), "danger", err?.message || "");
      }
    });

    panels.connections.replaceChildren(connCard, settingsForm);
  }

  async function openLogDetailModal(logId) {
    try {
      const detail = await request(`/logs/${logId}`);
      const m = detail.meta;
      const previous = document.activeElement;
      const dialog = node("dialog", "np-dialog np-dialog--md");
      const titleId = `mailer-log-dialog-${Date.now()}`;
      dialog.setAttribute("aria-labelledby", titleId);

      const head = node("div", "np-dialog__head");
      const titles = node("div", "np-dialog__titles");
      const heading = node("h2", "np-dialog__title", m.subject || t("(No subject)"));
      heading.id = titleId;
      titles.append(heading);
      head.append(titles);

      const body = node("div", "np-dialog__body mailer-stack");
      const detailNotice = node("div", "mailer-notice-host");
      body.append(detailNotice);
      const metaBox = node("div", "mailer-preview-meta");
      const addMeta = (k, v) => {
        if (!v) return;
        const r = node("div", "mailer-preview-meta-row");
        r.append(node("span", "mailer-preview-meta-key", k), node("span", "", v));
        metaBox.append(r);
      };
      addMeta(t("Status"), `${statusLabel(m.status)}${m.fallbackUsed ? ` (${t("Fallback")})` : ""}`);
      addMeta(t("Provider"), `${providerLabel(m.provider)}${m.connectionName ? ` · ${m.connectionName}` : ""}`);
      addMeta(t("From"), m.fromName ? `${m.fromName} <${m.fromAddress}>` : m.fromAddress);
      addMeta(t("To"), m.toSummary);
      if (detail.recipients?.cc?.length) {
        addMeta("CC", detail.recipients.cc.map((a) => a.address).join(", "));
      }
      if (detail.replyToAddress) {
        const replyLabel = detail.recipients?.replyToName
          ? `${detail.recipients.replyToName} <${detail.replyToAddress}>`
          : detail.replyToAddress;
        addMeta("Reply-To", replyLabel);
      }
      addMeta(t("Time"), formatDateTime(m.occurredAt, locale));
      if (m.providerMessageId) addMeta(t("Message ID"), m.providerMessageId);
      body.append(metaBox);

      if (m.errorMessage) {
        body.append(node("div", "np-inline-alert np-inline-alert--danger", m.errorMessage));
      }

      const isSensitive = m.kind === "password-reset" || m.kind === "new-user";
      if (detail.htmlBody) {
        const frame = document.createElement("iframe");
        frame.className = "mailer-preview-frame";
        frame.setAttribute("sandbox", "");
        frame.referrerPolicy = "no-referrer";
        frame.setAttribute("title", t("Email preview"));
        const cspHead =
          '<meta charset="utf-8">' +
          '<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; style-src \'unsafe-inline\'; img-src data:; font-src data:;">' +
          '<meta name="referrer" content="no-referrer">';
        frame.srcdoc = /<head[\s>]/i.test(detail.htmlBody)
          ? detail.htmlBody.replace(/<head([^>]*)>/i, `<head$1>${cspHead}`)
          : `<!doctype html><html><head>${cspHead}</head><body>${detail.htmlBody}</body></html>`;
        body.append(frame);
      } else if (detail.textBody) {
        body.append(node("pre", "mailer-preview-text", detail.textBody));
      } else if (isSensitive) {
        body.append(node("p", "np-help", t("Body is omitted for account security emails.")));
      } else {
        body.append(node("p", "np-help", t("Email body was not saved for this log entry.")));
      }

      const foot = node("div", "np-dialog__foot");
      const closeBtn = button(t("Close"));
      closeBtn.addEventListener("click", () => { if (dialog.open) dialog.close(); });
      foot.append(closeBtn);

      if (state.settings?.canManage && m.canResend) {
        const resendBtn = button(t("Resend"), "primary");
        resendBtn.addEventListener("click", async () => {
          setButtonLoading(resendBtn, true, t("Resending…"));
          detailNotice.replaceChildren();
          try {
            await request(`/logs/${m.id}/resend`, "POST", {});
            if (dialog.open) dialog.close();
            feedback(noticeHost, t("Email queued for resend."), "success");
            await loadLogs();
          } catch (err) {
            feedback(detailNotice, t("Failed to resend email."), "danger", err?.message || "");
            if (resendBtn.isConnected) setButtonLoading(resendBtn, false);
          }
        });
        foot.append(resendBtn);
      }

      dialog.addEventListener("close", () => {
        dialog.remove();
        if (previous?.isConnected) previous.focus();
      }, { once: true });

      dialog.append(head, body, foot);
      root.append(dialog);
      dialog.showModal();
    } catch (err) {
      feedback(noticeHost, t("Failed to load log detail."), "danger", err?.message || "");
    }
  }

  function renderLogs() {
    const data = state.logs;
    const s = state.settings;
    if (!data || !s) return;

    const dataview = node("div", "np-dataview");
    const toolbar = node("form", "np-toolbar");

    const statusSel = selectControl(
      "mailer-filter-status",
      state.logFilter.status,
      [
        ["", t("All statuses")],
        ["sent", t("Sent")],
        ["failed", t("Failed")],
        ["queued", t("Queued")],
      ],
      "np-select np-select--auto",
    );
    statusSel.setAttribute("aria-label", t("Filter by status"));

    const provSel = selectControl(
      "mailer-filter-provider",
      state.logFilter.provider,
      [
        ["", t("All providers")],
        ["smtp", t("SMTP")],
        ["resend", "Resend"],
        ["postmark", "Postmark"],
        ["brevo", "Brevo"],
        ["sendgrid", "SendGrid"],
        ["mailgun", "Mailgun"],
        ["aliyun_dm", t("Aliyun DirectMail")],
        ["host", t("Server Default")],
      ],
      "np-select np-select--auto",
    );
    provSel.setAttribute("aria-label", t("Filter by provider"));

    const searchIn = node("input", "np-input np-toolbar__search");
    searchIn.type = "search";
    searchIn.placeholder = t("Search recipient, subject, or error…");
    searchIn.setAttribute("aria-label", t("Search logs"));
    searchIn.value = state.logFilter.search;

    const filterBtn = button(t("Filter"), "", "submit");
    toolbar.addEventListener("submit", async (e) => {
      e.preventDefault();
      state.logFilter = {
        status: statusSel.value,
        provider: provSel.value,
        search: searchIn.value.trim(),
        page: 1,
      };
      setButtonLoading(filterBtn, true, t("Filtering…"));
      await loadLogs();
      if (filterBtn.isConnected) setButtonLoading(filterBtn, false);
    });
    toolbar.append(statusSel, provSel, searchIn, filterBtn);

    const toolbarEnd = node("div", "np-toolbar__end");
    if (s.canManage) {
      const clearBtn = button(t("Clear Logs"), "danger-quiet");
      clearBtn.addEventListener("click", () => {
        confirmDialog(
          root,
          t("Clear Logs"),
          t("Clear all email delivery logs?"),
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
    const hr = node("tr");
    for (const h of [t("Time"), t("Status"), t("Provider"), t("Email")]) {
      hr.append(node("th", "", h));
    }
    thead.append(hr);
    table.append(thead);

    const tbody = node("tbody");
    if (data.items.length === 0) {
      const tr = node("tr", "np-table__empty");
      const td = node("td", "", t("No logs yet."));
      td.colSpan = 4;
      tr.append(td);
      tbody.append(tr);
    } else {
      for (const item of data.items) {
        const tr = node("tr");
        tr.append(node("td", "np-col-time", formatDateTime(item.occurredAt, locale)));

        const stTd = node("td");
        stTd.append(badge(statusLabel(item.status), statusTone(item.status)));
        if (item.fallbackUsed) {
          stTd.append(node("span", "np-cell-sub", t("Fallback")));
        }
        tr.append(stTd);

        const provTd = node("td");
        provTd.append(node("div", "", providerLabel(item.provider)));
        if (item.connectionName) {
          provTd.append(node("span", "np-cell-sub", item.connectionName));
        }
        tr.append(provTd);

        const mailTd = node("td", "mailer-cell-main");
        mailTd.append(node("strong", "", item.subject || t("(No subject)")));
        mailTd.append(node("span", "np-cell-sub", `${t("To")}: ${item.toSummary}`));
        if (item.errorMessage) {
          mailTd.append(node("div", "mailer-error-text", item.errorMessage));
        }

        const acts = node("div", "np-row-actions is-visible");
        const viewBtn = node("button", "", t("View"));
        viewBtn.type = "button";
        viewBtn.addEventListener("click", () => openLogDetailModal(item.id));
        acts.append(viewBtn);

        if (s.canManage && item.canResend) {
          const resendBtn = node("button", "is-success", t("Resend"));
          resendBtn.type = "button";
          resendBtn.addEventListener("click", async () => {
            resendBtn.disabled = true;
            resendBtn.textContent = t("Resending…");
            try {
              await request(`/logs/${item.id}/resend`, "POST", {});
              feedback(noticeHost, t("Email queued for resend."), "success");
              await loadLogs();
            } catch (err) {
              feedback(noticeHost, t("Failed to resend email."), "danger", err?.message || "");
              resendBtn.disabled = false;
              resendBtn.textContent = t("Resend");
            }
          });
          acts.append(resendBtn);
        }
        mailTd.append(acts);
        tr.append(mailTd);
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

    const pageInfo = node("span", "mailer-pager-label", t("Page {0} of {1}", data.page, totalPages));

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

  function renderTestTab() {
    const s = state.settings;
    if (!s) return;

    const toIn = node("input", "np-input");
    toIn.id = "ml-test-to";
    toIn.type = "email";
    toIn.required = true;
    toIn.placeholder = "you@example.com";

    const connOptions = [["", t("Primary connection (default)")]];
    for (const c of s.connections) {
      connOptions.push([c.id, `${c.name} (${providerLabel(c.provider)})`]);
    }
    const connSel = selectControl("ml-test-conn", "", connOptions);

    const subjectIn = node("input", "np-input");
    subjectIn.id = "ml-test-subject";
    subjectIn.placeholder = t("Leave blank for default subject");

    const htmlChk = checkInput("ml-test-html", true);
    const resultHost = node("div", "mailer-test-result");

    const form = node("form", "mailer-form");
    const fields = node("fieldset", "np-fieldset np-settings");
    fields.disabled = !s.canManage;
    fields.append(
      controlRow(t("Send To"), toIn),
      controlRow(t("Connection"), connSel),
      controlRow(t("Subject"), subjectIn),
      switchRow(t("HTML Format"), htmlChk),
    );

    const saveBar = createSaveBar(t("Send Test Email"), s.canManage, { staticBar: true });
    form.append(fields, saveBar.bar, resultHost);

    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      setButtonLoading(saveBar.saveBtn, true, t("Sending…"));
      resultHost.replaceChildren();
      try {
        const res = await request("/test", "POST", {
          toEmail: toIn.value.trim(),
          connectionId: connSel.value || null,
          isHtml: htmlChk.checked,
          subject: subjectIn.value.trim() || null,
        });
        const box = node("div", "mailer-test-box");
        const top = node("div", "mailer-row");
        top.append(
          badge(res.ok ? t("Sent") : t("Failed"), res.ok ? "success" : "danger"),
          badge(providerLabel(res.provider), "info"),
          node("span", "np-help", `${res.elapsedMs} ms`),
        );
        box.append(top);
        if (res.ok) {
          box.append(node("div", "", res.providerMessageId ? t("Delivered successfully. Receipt: {0}", res.providerMessageId) : t("Test email sent successfully.")));
        } else {
          box.append(node("div", "mailer-error-text", res.error || t("Delivery failed.")));
        }
        resultHost.replaceChildren(box);
      } catch (err) {
        feedback(resultHost, t("Test failed."), "danger", err?.message || "");
      } finally {
        setButtonLoading(saveBar.saveBtn, false, "", !s.canManage);
      }
    });

    const card = contentCard(
      t("Send Test Email"),
      [form],
      { desc: t("Send a direct test email immediately and inspect delivery diagnostics.") },
    );

    panels.test.replaceChildren(card);
  }

  syncTabs();
  loadActiveTab();
  return () => {
    controller.abort();
  };
}
