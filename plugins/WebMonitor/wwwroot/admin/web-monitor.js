import { apiFetch, createLocalizer, pluginApi } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress.web-monitor");
const t = (message, ...args) => localizer.sprintf(localizer.__(message), ...args);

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

function badge(text, tone = "") {
  return node("span", tone ? `np-badge np-badge--${tone}` : "np-badge", text);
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

function switchRow(labelText, id, checked, helpText = "") {
  const row = node("div", "np-settings__row");
  const label = node("label", "np-settings__label", labelText);
  label.htmlFor = id;
  const ctrl = node("div", "np-settings__control");
  const wrap = node("label", "np-switch");
  const input = node("input", "np-switch__input");
  input.type = "checkbox";
  input.id = id;
  input.checked = Boolean(checked);
  wrap.append(input, node("span", "np-switch__track"));
  ctrl.append(wrap);
  if (helpText) ctrl.append(node("p", "np-help", helpText));
  row.append(label, ctrl);
  return { row, input };
}

function numberRow(labelText, id, value, min, max, helpText = "") {
  const row = node("div", "np-settings__row");
  const label = node("label", "np-settings__label", labelText);
  label.htmlFor = id;
  const ctrl = node("div", "np-settings__control");
  const input = node("input", "np-input wm-number");
  input.type = "number";
  input.id = id;
  input.min = String(min);
  input.max = String(max);
  input.value = String(value);
  ctrl.append(input);
  if (helpText) ctrl.append(node("p", "np-help", helpText));
  row.append(label, ctrl);
  return { row, input };
}

function card(title, bodyNodes, badges = []) {
  const section = node("section", "np-card");
  const head = node("div", "np-card__head");
  head.append(node("h2", "np-card__title", title));
  if (badges.length > 0) {
    const wrap = node("div", "wm-head-badges");
    wrap.append(...badges);
    head.append(wrap);
  }
  const body = node("div", "np-card__body");
  body.append(...bodyNodes);
  section.append(head, body);
  return section;
}

export default function mount(el, ctx) {
  const apiBase = pluginApi(ctx, ctx.page) || "/api/netpress.web-monitor/v1";
  const root = node("div", "np-admin-page wm-admin");
  const noticeHost = node("div", "np-admin-status wm-status");
  const tabBar = node("nav", "np-tabs np-tabs--line wm-tabs");
  tabBar.setAttribute("role", "tablist");
  tabBar.setAttribute("aria-label", t("Web Monitor sections"));
  const panelHost = node("div", "np-admin-stack");
  panelHost.setAttribute("role", "tabpanel");

  root.append(tabBar, noticeHost, panelHost);
  el.replaceChildren(root);

  let activeTab = "settings";
  let data = null;
  let lastSavedText = "";

  async function request(path, method = "GET", body = undefined) {
    return apiFetch(ctx, `${apiBase}${path}`, {
      method,
      body,
    });
  }

  function renderTabs() {
    tabBar.replaceChildren();
    const defs = [
      ["settings", t("Monitor Settings")],
      ["sandbox", t("Live Sandbox")],
    ];
    for (const [key, label] of defs) {
      const btn = node("button", `np-tabs__item${activeTab === key ? " is-current" : ""}`, label);
      btn.type = "button";
      btn.id = `wm-tab-${key}`;
      btn.dataset.tab = key;
      btn.setAttribute("role", "tab");
      btn.setAttribute("aria-controls", "wm-tabpanel");
      btn.setAttribute("aria-selected", activeTab === key ? "true" : "false");
      btn.tabIndex = activeTab === key ? 0 : -1;
      btn.addEventListener("click", () => {
        activeTab = key;
        noticeHost.replaceChildren();
        renderTabs();
        renderActivePanel();
      });
      tabBar.append(btn);
    }
    panelHost.id = "wm-tabpanel";
    panelHost.setAttribute("aria-labelledby", `wm-tab-${activeTab}`);
  }

  tabBar.addEventListener("keydown", (event) => {
    const tabs = [...tabBar.querySelectorAll('[role="tab"]')];
    const idx = tabs.indexOf(event.target);
    if (idx < 0 || tabs.length === 0) return;
    let next = idx;
    if (event.key === "ArrowRight") next = (idx + 1) % tabs.length;
    else if (event.key === "ArrowLeft") next = (idx - 1 + tabs.length) % tabs.length;
    else if (event.key === "Home") next = 0;
    else if (event.key === "End") next = tabs.length - 1;
    else return;
    event.preventDefault();
    const target = tabs[next];
    activeTab = target.dataset.tab || "settings";
    noticeHost.replaceChildren();
    renderTabs();
    renderActivePanel();
    tabBar.querySelector(`[data-tab="${activeTab}"]`)?.focus();
  });

  function renderSettings() {
    if (!data) return;
    const s = data.settings;
    const stack = node("div", "np-admin-stack");

    if (!data.isDevelopment) {
      const envAlert = node("div", "np-inline-alert np-inline-alert--info");
      envAlert.setAttribute("role", "status");
      envAlert.textContent = t(
        "Current host environment is {0}. Web Monitor only targets authenticated administrators with web-monitor:use and never injects for anonymous visitors.",
        data.environmentName || "Production",
      );
      stack.append(envAlert);
    }

    const form = node("form", "np-admin-stack");
    const enabled = switchRow(t("Enable Web Monitor"), "wm-enabled", s.enabled, t("Master toggle for runtime browser diagnostics."));
    const admin = switchRow(t("Monitor Admin Pages"), "wm-admin", s.enableAdmin, t("Inspect Blazor admin pages, plugin modules, and dialogs."));
    const front = switchRow(t("Monitor Frontend Pages"), "wm-front", s.enableFrontend, t("Inspect theme pages for signed-in admins only (bypasses page cache for monitored requests)."));
    const badgeToggle = switchRow(t("Show Floating Capsule"), "wm-badge", s.showFloatingBadge, t("When hidden, diagnostics remain available via window.__npWebMonitor for Playwright and DevTools."));
    const allowProd = switchRow(
      t("Allow Outside Development"),
      "wm-allow-prod",
      s.allowInProduction,
      data.configAllowsProduction
        ? t("Forced enabled via host configuration WebMonitor:AllowInProduction=true.")
        : t("Disabled by default outside Development environments. Recommended to keep off in production."),
    );

    const statusBadges = [
      badge(data.effectiveActive ? t("Active") : t("Paused"), data.effectiveActive ? "success" : "warning"),
      badge(data.environmentName || "Production"),
    ];
    const scopeFs = node("fieldset", "np-fieldset np-settings");
    scopeFs.append(enabled.row, admin.row, front.row, badgeToggle.row, allowProd.row);

    const interactions = switchRow(t("Interaction & Responsiveness"), "wm-interactions", s.monitorInteractions, t("Detect slow clicks/INP, long tasks, text selection on controls, dead clicks, and not-allowed disabled cursors."));
    const npui = switchRow(t("NPUI Component Contract"), "wm-npui", s.monitorNpuiContract, t("Detect unstyled native checkboxes/buttons/inputs, duplicate DOM IDs, dangling labels, and dialogs without dismiss actions."));
    const layout = switchRow(t("Layout & Media Health"), "wm-layout", s.monitorLayout, t("Detect horizontal overflow, broken images, distorted aspect ratios, and overly wrapped settings labels."));
    const runtime = switchRow(t("Runtime Errors & APIs"), "wm-runtime", s.monitorRuntime, t("Capture uncaught JS errors, unhandled rejections, console.error, HTTP 4xx/5xx, and slow fetch calls."));
    const intMs = numberRow(t("Slow Interaction Threshold (ms)"), "wm-int-ms", s.interactionWarnMs, 30, 2000, t("Warn when click/input handling exceeds this duration (30–2000 ms)."));
    const slowMs = numberRow(
      t("Slow Request Threshold (ms)"),
      "wm-slow-ms",
      s.slowRequestMs,
      100,
      10000,
      t("Warn when ordinary fetch requests exceed this duration (100–10000 ms); long-running maintenance operations are excluded."),
    );

    const ruleFs = node("fieldset", "np-fieldset np-settings");
    ruleFs.append(interactions.row, npui.row, layout.row, runtime.row, intMs.row, slowMs.row);

    const saveBar = node("div", "np-savebar");
    const saveStatus = node("span", "np-savebar__status", lastSavedText);
    const actions = node("div", "np-savebar__actions");
    const saveBtn = button(t("Save Settings"), "primary", "submit");
    const scanBtn = button(t("Scan Page Now"));
    scanBtn.addEventListener("click", () => {
      if (window.__npWebMonitor) {
        const summary = window.__npWebMonitor.scanNow();
        window.__npWebMonitor.open();
        feedback(noticeHost, t("Scan complete: {0} issue(s) on this page.", summary.total), summary.error > 0 ? "danger" : summary.warn > 0 ? "warning" : "success");
      } else {
        feedback(noticeHost, t("Web Monitor runtime is currently paused. Enable and save settings, then reload the page."), "info");
      }
    });
    actions.append(saveBtn, scanBtn);
    saveBar.append(saveStatus, actions);

    form.append(
      card(t("Scope & Activation"), [scopeFs], statusBadges),
      card(t("Monitor Rules & Thresholds"), [ruleFs]),
      saveBar,
    );

    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      setButtonLoading(saveBtn, true, t("Saving…"));
      saveStatus.textContent = "";
      try {
        const payload = {
          expectedVersion: data.settings.version,
          enabled: enabled.input.checked,
          allowInProduction: allowProd.input.checked,
          enableAdmin: admin.input.checked,
          enableFrontend: front.input.checked,
          monitorInteractions: interactions.input.checked,
          monitorNpuiContract: npui.input.checked,
          monitorLayout: layout.input.checked,
          monitorRuntime: runtime.input.checked,
          showFloatingBadge: badgeToggle.input.checked,
          interactionWarnMs: Number(intMs.input.value) || 100,
          slowRequestMs: Number(slowMs.input.value) || 800,
        };
        data = await request("/settings", "PUT", payload);
        window.__npWebMonitor?.applyConfig?.(data.settings);
        const nowStr = new Date().toLocaleTimeString(ctx.locale || undefined, { hour: "2-digit", minute: "2-digit", second: "2-digit" });
        lastSavedText = t("Saved at {0}", nowStr);
        feedback(noticeHost, t("Web Monitor settings saved. Reload page if you changed activation state."), "success");
        renderSettings();
      } catch (err) {
        feedback(noticeHost, t("Failed to save Web Monitor settings."), "danger", err?.message || "");
      } finally {
        if (saveBtn.isConnected) setButtonLoading(saveBtn, false);
      }
    });

    stack.append(form);
    panelHost.replaceChildren(stack);
  }

  function renderSandbox() {
    const stack = node("div", "np-admin-stack");
    const intro = node("div", "np-inline-alert np-inline-alert--info");
    intro.textContent = t("These intentional fixtures let you verify real-time Web Monitor detection and element highlighting. Click items below and check the bottom-right capsule.");
    stack.append(intro);

    const grid = node("div", "wm-sandbox-grid");

    // 1. 裸原生 checkbox
    const item1 = node("div", "wm-sandbox-item");
    item1.append(node("div", "wm-sandbox-item__title", t("1. Unstyled Native Checkbox")));
    const rawLbl = node("label", "wm-sandbox-sticky-label");
    const rawChk = node("input");
    rawChk.type = "checkbox";
    rawLbl.append(rawChk, node("span", "", t("Raw checkbox without .np-check")));
    item1.append(rawLbl, node("div", "np-help", t("Triggers npui.bare-checkbox-radio and interaction.missing-pointer / text-select on rapid click.")));

    // 2. 慢点击与长帧阻塞（含强制回流与 >=600 ms 交互）
    const item2 = node("div", "wm-sandbox-item");
    item2.append(node("div", "wm-sandbox-item__title", t("2. Simulated Slow Click & Long Frame")));
    const slowActions = node("div", "wm-sandbox-actions");
    const slowBtn = button(t("Trigger 160 ms Block"));
    slowBtn.dataset.wmSandbox = "block-160";
    const reflowBtn = button(t("300 ms Forced Layout"));
    reflowBtn.dataset.wmSandbox = "reflow-300";
    const block800Btn = button(t("800 ms Heavy Block"));
    block800Btn.dataset.wmSandbox = "block-800";
    const reflowProbe = node("div", "wm-sandbox-probe");
    reflowProbe.setAttribute("aria-hidden", "true");
    const slowOut = node("span", "np-help");

    function simulateSlowClick160() {
      const end = performance.now() + 160;
      while (performance.now() < end) {
        // 故意阻塞主线程以触发慢交互与长任务监控
      }
      slowOut.textContent = t("Blocked main thread for ~160 ms.");
    }

    function simulateForcedLayoutLongTask() {
      const end = performance.now() + 300;
      let tick = 0;
      while (performance.now() < end) {
        reflowProbe.style.width = `${36 + (tick % 24)}px`;
        reflowProbe.style.paddingLeft = `${tick % 8}px`;
        void reflowProbe.offsetHeight;
        tick += 1;
      }
      slowOut.textContent = t("Simulated ~300 ms script + forced layout block.");
    }

    function simulateHeavyMainThreadBlock() {
      const end = performance.now() + 800;
      while (performance.now() < end) {
        // 故意阻塞主线程 800 ms 以验证 >=600 ms 交互仍归因为 nearInput
      }
      slowOut.textContent = t("Blocked main thread for ~800 ms.");
    }

    slowBtn.addEventListener("click", simulateSlowClick160);
    reflowBtn.addEventListener("click", simulateForcedLayoutLongTask);
    block800Btn.addEventListener("click", simulateHeavyMainThreadBlock);
    slowActions.append(slowBtn, reflowBtn, block800Btn);
    item2.append(slowActions, reflowProbe, slowOut);

    // 3. 疑似死点击
    const item3 = node("div", "wm-sandbox-item");
    item3.append(node("div", "wm-sandbox-item__title", t("3. Dead Click Button")));
    const deadBtn = button(t("Click (No Effect)"));
    deadBtn.dataset.wmSandbox = "dead-click";
    item3.append(deadBtn, node("div", "np-help", t("Has no handler or DOM/network effect; triggers interaction.dead-click after 350 ms.")));

    // 4. 禁用态 not-allowed 光标
    const item4 = node("div", "wm-sandbox-item");
    item4.append(node("div", "wm-sandbox-item__title", t("4. Disabled not-allowed Cursor")));
    const badDisabled = button(t("Disabled with not-allowed"));
    badDisabled.dataset.wmSandbox = "disabled-bad";
    badDisabled.classList.add("wm-sandbox-disabled-bad");
    badDisabled.disabled = true;
    item4.append(badDisabled, node("div", "np-help", t("Triggers interaction.disabled-not-allowed.")));

    // 5. 触发 404 接口异常
    const item5 = node("div", "wm-sandbox-item");
    item5.append(node("div", "wm-sandbox-item__title", t("5. HTTP 404 Fetch Error")));
    const errBtn = button(t("Request Missing Endpoint"));
    errBtn.dataset.wmSandbox = "fetch-404";
    const errOut = node("span", "np-help");
    errBtn.addEventListener("click", async () => {
      try {
        const res = await fetch("/api/v1/__web_monitor_missing_endpoint__", { credentials: "same-origin" });
        errOut.textContent = t("Received HTTP {0}.", res.status);
      } catch {
        errOut.textContent = t("Request failed.");
      }
    });
    item5.append(errBtn, errOut);

    // 6. 打开监控抽屉
    const item6 = node("div", "wm-sandbox-item");
    item6.append(node("div", "wm-sandbox-item__title", t("6. Inspect & Copy Report")));
    const openBtn = button(t("Scan & Open Monitor Drawer"), "primary");
    openBtn.dataset.wmSandbox = "open-drawer";
    openBtn.addEventListener("click", () => {
      window.__npWebMonitor?.scanNow?.();
      window.__npWebMonitor?.open?.();
    });
    item6.append(openBtn, node("div", "np-help", t("Hover items inside the drawer to highlight offending elements live.")));

    // 7. 运行时异常与调用栈捕获
    const item7 = node("div", "wm-sandbox-item");
    item7.append(node("div", "wm-sandbox-item__title", t("7. Runtime Errors & Stack Capture")));
    const errActions = node("div", "wm-sandbox-actions");
    const jsErrBtn = button(t("Uncaught JS Error"));
    jsErrBtn.dataset.wmSandbox = "js-error";
    const rejBtn = button(t("Unhandled Rejection"));
    rejBtn.dataset.wmSandbox = "promise-rejection";
    const conBtn = button(t("Console Error"));
    conBtn.dataset.wmSandbox = "console-error";
    const errStackOut = node("span", "np-help");

    function triggerSandboxJsError() {
      window.setTimeout(function throwSandboxUncaughtError() {
        throw new Error("Sandbox uncaught JS error");
      }, 0);
      errStackOut.textContent = t("Scheduled uncaught JS error.");
    }

    function triggerSandboxPromiseRejection() {
      Promise.reject(new Error("Sandbox unhandled promise rejection"));
      errStackOut.textContent = t("Triggered unhandled promise rejection.");
    }

    function triggerSandboxConsoleError() {
      console.error(new Error("Sandbox console.error"));
      errStackOut.textContent = t("Emitted console.error with Error stack.");
    }

    jsErrBtn.addEventListener("click", triggerSandboxJsError);
    rejBtn.addEventListener("click", triggerSandboxPromiseRejection);
    conBtn.addEventListener("click", triggerSandboxConsoleError);
    errActions.append(jsErrBtn, rejBtn, conBtn);
    item7.append(errActions, errStackOut);

    grid.append(item1, item2, item3, item4, item5, item6, item7);
    stack.append(card(t("Interactive Monitor Verification"), [grid]));
    panelHost.replaceChildren(stack);
    window.__npWebMonitor?.scanNow?.();
  }

  function renderActivePanel() {
    if (activeTab === "sandbox") renderSandbox();
    else renderSettings();
  }

  renderTabs();
  request("/settings")
    .then((res) => {
      data = res;
      renderActivePanel();
    })
    .catch((err) => {
      feedback(noticeHost, t("Failed to load Web Monitor settings."), "danger", err?.message || "");
    });

  return () => {};
}
