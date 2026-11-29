import { apiFetch, createLocalizer, isAbortError, pluginApi } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress.meilisearch");
const t = (message, ...args) => localizer.sprintf(localizer.__(message), ...args);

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

export default function mount(root, ctx) {
  const apiBase = String(pluginApi(ctx, ctx?.page) || "/api/netpress.meilisearch/v1").replace(/\/$/, "");
  const controller = new AbortController();
  const { signal } = controller;

  root.replaceChildren();
  const outerClass = root.closest(".np-admin-page")
    ? "np-admin-stack ms-admin"
    : "np-admin-page ms-admin";
  const page = node("div", outerClass);

  const statusBar = node("div", "np-admin-status");
  statusBar.setAttribute("aria-live", "polite");

  const loadingBox = node("div", "np-inline-alert np-inline-alert--info", t("Loading settings…"));
  const retryWrap = node("div", "ms-retry");
  retryWrap.hidden = true;
  const btnRetry = makeButton(t("Retry"));
  retryWrap.append(btnRetry);

  const setStatus = (tone, message) => {
    statusBar.replaceChildren();
    if (!message) return;
    const alert = node("div", `np-inline-alert np-inline-alert--${tone}`);
    alert.setAttribute("role", tone === "danger" ? "alert" : "status");
    alert.textContent = message;
    statusBar.append(alert);
  };

  // 主表单与维护卡片（加载完成后显示，避免空白表单跳动）
  const content = node("div", "np-admin-stack");
  content.hidden = true;

  const form = node("form", "ms-form");
  form.autocomplete = "off";

  const connCard = node("section", "np-card");
  const connHead = node("div", "np-card__head");
  const activeBadge = node("span", "np-badge", t("Inactive"));
  connHead.append(
    node("h2", "np-card__title", t("Connection Settings")),
    activeBadge,
  );
  const connBody = node("div", "np-card__body");
  const fields = node("fieldset", "np-fieldset np-settings");

  const makeSettingsRow = (labelText, controlId, controlNodes, helpNode = null) => {
    const row = node("div", "np-settings__row");
    const label = node("label", "np-settings__label", labelText);
    if (controlId) label.htmlFor = controlId;

    const ctrl = node("div", "np-settings__control");
    ctrl.append(...controlNodes);
    if (helpNode) ctrl.append(helpNode);
    const err = node("p", "np-field-error");
    err.hidden = true;
    ctrl.append(err);

    row.append(label, ctrl);
    fields.append(row);
    return err;
  };

  // 1. 启用开关
  const enabledInput = node("input", "np-switch__input");
  enabledInput.type = "checkbox";
  enabledInput.id = "meili-enabled";
  const enabledSwitch = node("label", "np-switch");
  enabledSwitch.append(enabledInput, node("span", "np-switch__track"));
  const enabledHelp = node("p", "np-help", t("Use Meilisearch for site search; falls back to the built-in database automatically if unavailable."));
  enabledHelp.id = "meili-enabled-help";
  enabledInput.setAttribute("aria-describedby", enabledHelp.id);
  makeSettingsRow(t("Enable Meilisearch"), enabledInput.id, [enabledSwitch], enabledHelp);

  // 2. 服务地址
  const endpointInput = node("input", "np-input");
  endpointInput.type = "url";
  endpointInput.id = "meili-endpoint";
  endpointInput.name = "endpoint";
  endpointInput.placeholder = "http://127.0.0.1:7700";
  endpointInput.spellcheck = false;
  endpointInput.autocapitalize = "none";
  const endpointErr = makeSettingsRow(t("Server URL"), endpointInput.id, [endpointInput]);

  // 3. 索引名称
  const indexUidInput = node("input", "np-input");
  indexUidInput.type = "text";
  indexUidInput.id = "meili-index-uid";
  indexUidInput.name = "indexUid";
  indexUidInput.placeholder = "netpress_contents";
  indexUidInput.maxLength = 128;
  indexUidInput.spellcheck = false;
  indexUidInput.autocapitalize = "none";
  const indexHelp = node("p", "np-help", t("Leave blank to auto-generate per site. Letters, digits, hyphens, and underscores only."));
  indexHelp.id = "meili-index-uid-help";
  indexUidInput.setAttribute("aria-describedby", indexHelp.id);
  const indexUidErr = makeSettingsRow(t("Index Name"), indexUidInput.id, [indexUidInput], indexHelp);

  // 4. API 密钥（直接放 .np-settings__control 内，与上方输入框严格 25em 右对齐）
  const apiKeyInput = node("input", "np-input");
  apiKeyInput.type = "password";
  apiKeyInput.id = "meili-api-key";
  apiKeyInput.name = "apiKey";
  apiKeyInput.autocomplete = "new-password";
  apiKeyInput.maxLength = 4096;
  apiKeyInput.placeholder = t("Enter API key (optional)");
  const apiKeyHelp = node("p", "np-help", t("Optional for local instances without authentication."));
  apiKeyHelp.id = "meili-api-key-help";
  apiKeyInput.setAttribute("aria-describedby", apiKeyHelp.id);

  const clearKeyInput = node("input");
  clearKeyInput.type = "checkbox";
  clearKeyInput.id = "meili-clear-key";
  const clearKeyLabel = node("label", "np-check");
  clearKeyLabel.append(clearKeyInput, node("span", "np-check__text", t("Clear saved API key")));
  clearKeyLabel.hidden = true;
  const apiKeyErr = makeSettingsRow(t("API Key"), apiKeyInput.id, [apiKeyInput, apiKeyHelp, clearKeyLabel]);

  // 5. 请求超时（紧凑 9rem 带单位后缀）
  const timeoutInput = node("input", "np-input");
  timeoutInput.type = "number";
  timeoutInput.id = "meili-timeout";
  timeoutInput.name = "timeoutSeconds";
  timeoutInput.min = "1";
  timeoutInput.max = "30";
  timeoutInput.step = "1";
  timeoutInput.value = "5";
  const timeoutGroup = node("div", "np-input-group ms-timeout-group");
  timeoutGroup.append(timeoutInput, node("span", "np-input-group__addon", t("s")));
  const timeoutHelp = node("p", "np-help", t("1–30 seconds. Falls back to built-in search on timeout."));
  timeoutHelp.id = "meili-timeout-help";
  timeoutInput.setAttribute("aria-describedby", timeoutHelp.id);
  const timeoutErr = makeSettingsRow(t("Request Timeout"), timeoutInput.id, [timeoutGroup], timeoutHelp);

  connBody.append(fields);
  connCard.append(connHead, connBody);

  const saveBar = node("div", "np-savebar np-savebar--static");
  const btnSave = makeButton(t("Save Settings"), "primary", "submit");
  const btnTest = makeButton(t("Test Connection"));
  saveBar.append(btnSave, btnTest);
  form.append(connCard, saveBar);

  // 卡片 2：维护操作
  const maintCard = node("section", "np-card");
  const maintHead = node("div", "np-card__head");
  maintHead.append(node("h2", "np-card__title", t("Maintenance")));
  const maintBody = node("div", "np-card__body np-card__body--flush");

  const makeActionRow = (title, desc, actionBtn) => {
    const row = node("div", "ms-action-row");
    const info = node("div", "ms-action-row__info");
    info.append(
      node("div", "ms-action-row__title", title),
      node("p", "np-help ms-action-row__desc", desc),
    );
    row.append(info, actionBtn);
    return row;
  };

  const btnRebuild = makeButton(t("Rebuild Index"));
  const btnReset = makeButton(t("Reset Configuration"), "danger-quiet");

  maintBody.append(
    makeActionRow(
      t("Rebuild Index"),
      t("Sync all published site content to the current Meilisearch index."),
      btnRebuild,
    ),
    makeActionRow(
      t("Reset Configuration"),
      t("Remove saved connection details and revert to the built-in database."),
      btnReset,
    ),
  );
  maintCard.append(maintHead, maintBody);

  // 清除确认弹窗（复用 NPUI Dialog）
  const resetDialog = node("dialog", "np-dialog np-dialog--sm np-scope");
  resetDialog.setAttribute("aria-labelledby", "meili-reset-dialog-title");
  const dlgHead = node("header", "np-dialog__head");
  const dlgTitles = node("div", "np-dialog__titles");
  const dlgTitle = node("h2", "np-dialog__title", t("Reset Meilisearch Configuration?"));
  dlgTitle.id = "meili-reset-dialog-title";
  dlgTitles.append(dlgTitle);
  const dlgClose = node("button", "np-icon-btn np-icon-btn--sm", "×");
  dlgClose.type = "button";
  dlgClose.setAttribute("aria-label", t("Close"));
  dlgHead.append(dlgTitles, dlgClose);

  const dlgBody = node("div", "np-dialog__body");
  dlgBody.append(node("p", "", t("This removes the saved server URL and API key, switches search back to the built-in database, and queues a local index rebuild.")));

  const dlgFoot = node("footer", "np-dialog__foot");
  const dlgCancel = makeButton(t("Cancel"));
  const dlgConfirm = makeButton(t("Confirm Reset"), "danger");
  dlgFoot.append(dlgCancel, dlgConfirm);
  resetDialog.append(dlgHead, dlgBody, dlgFoot);

  content.append(form, maintCard, resetDialog);
  page.append(statusBar, loadingBox, retryWrap, content);
  root.append(page);

  const fieldMap = {
    endpoint: { input: endpointInput, error: endpointErr },
    indexUid: { input: indexUidInput, error: indexUidErr },
    apiKey: { input: apiKeyInput, error: apiKeyErr },
    timeoutSeconds: { input: timeoutInput, error: timeoutErr },
  };

  let savedActive = false;
  let hasSavedConfig = false;
  let busy = false;

  const clearFieldErrors = () => {
    for (const { input, error } of Object.values(fieldMap)) {
      error.hidden = true;
      error.textContent = "";
      input.removeAttribute("aria-invalid");
    }
  };

  const applyApiErrors = (err) => {
    const errors = err?.fieldErrors;
    if (!errors || typeof errors !== "object") return;
    for (const [key, messages] of Object.entries(errors)) {
      const entry = fieldMap[key];
      if (entry && Array.isArray(messages) && messages.length > 0) {
        entry.error.textContent = messages[0];
        entry.error.hidden = false;
        entry.input.setAttribute("aria-invalid", "true");
      }
    }
  };

  const syncControls = () => {
    fields.disabled = busy;
    endpointInput.required = enabledInput.checked;
    apiKeyInput.disabled = busy || clearKeyInput.checked;
    if (!btnSave.classList.contains("is-loading")) btnSave.disabled = busy;
    if (!btnTest.classList.contains("is-loading")) {
      btnTest.disabled = busy || endpointInput.value.trim().length === 0;
    }
    if (!btnRebuild.classList.contains("is-loading")) {
      btnRebuild.disabled = busy || !savedActive;
    }
    if (!btnReset.classList.contains("is-loading")) {
      btnReset.disabled = busy || !hasSavedConfig;
    }
  };

  const setBusy = (nextBusy, activeBtn = null, loadingLabel = "") => {
    busy = nextBusy;
    if (nextBusy && activeBtn) {
      setButtonLoading(activeBtn, true, loadingLabel);
    } else if (!nextBusy) {
      for (const btn of [btnSave, btnTest, btnRebuild, btnReset]) {
        if (btn.classList.contains("is-loading")) {
          setButtonLoading(btn, false);
        }
      }
    }
    syncControls();
  };

  const applyView = (data) => {
    enabledInput.checked = Boolean(data.enabled);
    endpointInput.value = data.endpoint || "";
    indexUidInput.value = data.indexUid || "";
    timeoutInput.value = String(data.timeoutSeconds || 5);
    apiKeyInput.value = "";
    clearKeyInput.checked = false;

    savedActive = Boolean(data.enabled && data.endpoint);
    hasSavedConfig = Boolean(data.enabled || data.endpoint || data.hasApiKey);

    activeBadge.className = savedActive ? "np-badge np-badge--success" : "np-badge";
    activeBadge.textContent = savedActive ? t("Active") : t("Inactive");

    if (data.hasApiKey) {
      apiKeyInput.placeholder = t("Leave blank to keep existing key");
      apiKeyHelp.textContent = t("A key is saved. Changing the server URL requires re-entering or clearing it.");
      clearKeyLabel.hidden = false;
    } else {
      apiKeyInput.placeholder = t("Enter API key (optional)");
      apiKeyHelp.textContent = t("Optional for local instances without authentication.");
      clearKeyLabel.hidden = true;
    }
    syncControls();
  };

  const readPayload = () => ({
    endpoint: endpointInput.value.trim(),
    indexUid: indexUidInput.value.trim(),
    apiKey: apiKeyInput.value || null,
    clearApiKey: clearKeyInput.checked,
    timeoutSeconds: Number.parseInt(timeoutInput.value, 10) || 5,
    enabled: enabledInput.checked,
  });

  const loadSettings = async () => {
    retryWrap.hidden = true;
    loadingBox.hidden = false;
    try {
      const data = await apiFetch(ctx, `${apiBase}/settings`, { signal });
      applyView(data);
      loadingBox.hidden = true;
      content.hidden = false;
    } catch (err) {
      if (isAbortError(err)) return;
      loadingBox.hidden = true;
      retryWrap.hidden = false;
      setStatus("danger", err?.message || t("Could not load Meilisearch settings."));
    }
  };

  form.addEventListener("input", () => {
    if (clearKeyInput.checked) apiKeyInput.value = "";
    clearFieldErrors();
    syncControls();
  }, { signal });

  form.addEventListener("change", () => {
    if (clearKeyInput.checked) apiKeyInput.value = "";
    syncControls();
  }, { signal });

  form.addEventListener("submit", async (e) => {
    e.preventDefault();
    if (busy || !form.reportValidity()) return;
    clearFieldErrors();
    setStatus("", "");
    setBusy(true, btnSave, t("Saving…"));
    try {
      const data = await apiFetch(ctx, `${apiBase}/settings`, {
        method: "PUT",
        body: readPayload(),
        signal,
      });
      applyView(data);
      if (data.needsRebuild) {
        setStatus("info", t("Settings saved. Rebuild the index to sync existing content."));
      } else if (data.switchedBackToLocal) {
        setStatus("info", t("Meilisearch disabled. Switched back to the built-in database and queued a local rebuild."));
      } else {
        setStatus("success", t("Settings saved."));
      }
    } catch (err) {
      if (!isAbortError(err)) {
        applyApiErrors(err);
        setStatus("danger", err?.message || t("Could not save settings. Check the highlighted fields."));
      }
    } finally {
      setBusy(false);
    }
  }, { signal });

  btnTest.addEventListener("click", async () => {
    if (busy) return;
    clearFieldErrors();
    setStatus("", "");
    setBusy(true, btnTest, t("Testing…"));
    try {
      const data = await apiFetch(ctx, `${apiBase}/test`, {
        method: "POST",
        body: readPayload(),
        signal,
      });
      if (data.healthy) {
        setStatus("success", t("Connected ({0} indexed document(s)).", data.documentCount ?? 0));
      } else {
        setStatus("danger", t("Connection failed: {0}", data.message || t("Could not reach Meilisearch.")));
      }
    } catch (err) {
      if (!isAbortError(err)) {
        applyApiErrors(err);
        setStatus("danger", t("Connection failed: {0}", err?.message || t("Could not reach Meilisearch.")));
      }
    } finally {
      setBusy(false);
    }
  }, { signal });

  btnRebuild.addEventListener("click", async () => {
    if (busy || !savedActive) return;
    setStatus("", "");
    setBusy(true, btnRebuild, t("Rebuilding…"));
    try {
      const data = await apiFetch(ctx, `${apiBase}/rebuild`, {
        method: "POST",
        signal,
      });
      setStatus("success", t("Index rebuilt: {0} indexed, {1} skipped in {2} ms.", data.indexed, data.skipped, data.elapsedMs));
    } catch (err) {
      if (!isAbortError(err)) {
        setStatus("danger", err?.message || t("Rebuild failed."));
      }
    } finally {
      setBusy(false);
    }
  }, { signal });

  const closeResetDialog = () => {
    if (resetDialog.open) resetDialog.close();
  };

  btnReset.addEventListener("click", () => {
    if (busy || !hasSavedConfig) return;
    if (typeof resetDialog.showModal === "function") {
      resetDialog.showModal();
    }
  }, { signal });

  dlgClose.addEventListener("click", closeResetDialog, { signal });
  dlgCancel.addEventListener("click", closeResetDialog, { signal });
  resetDialog.addEventListener("click", (e) => {
    if (e.target === resetDialog) closeResetDialog();
  }, { signal });

  dlgConfirm.addEventListener("click", async () => {
    closeResetDialog();
    if (busy) return;
    clearFieldErrors();
    setStatus("", "");
    setBusy(true, btnReset, t("Resetting…"));
    try {
      await apiFetch(ctx, `${apiBase}/settings`, {
        method: "DELETE",
        signal,
      });
      const fresh = await apiFetch(ctx, `${apiBase}/settings`, { signal });
      applyView(fresh);
      setStatus("success", t("Configuration cleared. Switched back to the built-in database and queued a local rebuild."));
    } catch (err) {
      if (!isAbortError(err)) {
        setStatus("danger", err?.message || t("Reset failed."));
      }
    } finally {
      setBusy(false);
    }
  }, { signal });

  btnRetry.addEventListener("click", () => {
    setStatus("", "");
    void loadSettings();
  }, { signal });

  void loadSettings();

  return () => {
    controller.abort();
    closeResetDialog();
    apiKeyInput.value = "";
    root.replaceChildren();
  };
}
