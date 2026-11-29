import { apiFetch, createLocalizer, isAbortError, pluginApi } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress.meilisearch");
const t = (message, ...args) => localizer.sprintf(localizer.__(message), ...args);

function createEl(tag, className, text) {
  const el = document.createElement(tag);
  if (className) el.className = className;
  if (text !== undefined && text !== null) el.textContent = String(text);
  return el;
}

export default function mount(root, ctx) {
  const apiBase = String(pluginApi(ctx, ctx?.page) || "/api/netpress.meilisearch/v1").replace(/\/$/, "");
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

  const card = createEl("section", "np-card");
  const header = createEl("div", "np-card__header");
  header.appendChild(createEl("h2", "np-card__title", t("Meilisearch Connection")));
  card.appendChild(header);

  const body = createEl("div", "np-card__body np-admin-stack");
  body.appendChild(createEl("p", "np-muted", t("When enabled, theme search pages and /api/v1/search transparently route to Meilisearch (CJK tokenization, typo tolerance, sub-10ms latency) and automatically fall back to local database search on outage.")));

  const form = createEl("form", "np-settings");
  const makeRow = (labelText, controlEl, hintText) => {
    const row = createEl("div", "np-settings__row");
    const labelWrap = createEl("div", "np-settings__label");
    const label = createEl("label", "", labelText);
    if (controlEl.id) label.htmlFor = controlEl.id;
    labelWrap.appendChild(label);

    const controlWrap = createEl("div", "np-settings__control");
    controlWrap.appendChild(controlEl);
    if (hintText) {
      controlWrap.appendChild(createEl("p", "np-field__hint", hintText));
    }
    const err = createEl("p", "np-field__error");
    err.hidden = true;
    controlWrap.appendChild(err);

    row.append(labelWrap, controlWrap);
    form.appendChild(row);
    return err;
  };

  const enabledCheck = createEl("input");
  enabledCheck.type = "checkbox";
  enabledCheck.id = "meili-enabled";
  const enabledLabel = createEl("label", "np-check");
  enabledLabel.append(enabledCheck, createEl("span", "np-check__text", t("Use Meilisearch as the site full-text search engine")));
  makeRow(t("Enable Meilisearch"), enabledLabel, "");

  const endpointInput = createEl("input", "np-input");
  endpointInput.type = "url";
  endpointInput.id = "meili-endpoint";
  endpointInput.placeholder = "http://127.0.0.1:7700";
  const endpointErr = makeRow(
    t("Meilisearch Endpoint"),
    endpointInput,
    t("Example: http://127.0.0.1:7700 or https://search.example.com"),
  );

  const indexUidInput = createEl("input", "np-input");
  indexUidInput.type = "text";
  indexUidInput.id = "meili-index-uid";
  indexUidInput.placeholder = "netpress_contents";
  const indexUidErr = makeRow(
    t("Index UID"),
    indexUidInput,
    t("ASCII letters, digits, hyphens, or underscores (1–128 chars). A per-site unique default is generated automatically."),
  );

  const apiKeyInput = createEl("input", "np-input");
  apiKeyInput.type = "password";
  apiKeyInput.id = "meili-api-key";
  apiKeyInput.autocomplete = "new-password";
  apiKeyInput.placeholder = t("Leave blank to keep existing key");
  const apiKeyHint = createEl("p", "np-field__hint", t("No API key saved (unauthenticated local instance or enter your key)."));
  const clearKeyCheck = createEl("input");
  clearKeyCheck.type = "checkbox";
  clearKeyCheck.id = "meili-clear-key";
  const clearKeyLabel = createEl("label", "np-check");
  clearKeyLabel.append(clearKeyCheck, createEl("span", "np-check__text", t("Clear saved API key")));
  clearKeyLabel.hidden = true;

  const apiKeyBox = createEl("div", "np-admin-stack");
  apiKeyBox.append(apiKeyInput, apiKeyHint, clearKeyLabel);
  const apiKeyErr = makeRow(t("API Key (Master / Admin Key)"), apiKeyBox, "");

  const timeoutInput = createEl("input", "np-input");
  timeoutInput.type = "number";
  timeoutInput.id = "meili-timeout";
  timeoutInput.min = "1";
  timeoutInput.max = "30";
  timeoutInput.value = "5";
  const timeoutErr = makeRow(
    t("Request Timeout (seconds)"),
    timeoutInput,
    t("1–30 seconds; automatic SQL fallback triggers on timeout."),
  );

  const fieldErrors = {
    endpoint: endpointErr,
    indexUid: indexUidErr,
    apiKey: apiKeyErr,
    timeoutSeconds: timeoutErr,
  };

  const clearFieldErrors = () => {
    for (const el of Object.values(fieldErrors)) {
      el.hidden = true;
      el.textContent = "";
    }
  };

  const actions = createEl("div", "np-card-actions");
  const btnSave = createEl("button", "np-btn np-btn--primary", t("Save Settings"));
  btnSave.type = "submit";
  const btnTest = createEl("button", "np-btn", t("Test Connection"));
  btnTest.type = "button";
  const btnRebuild = createEl("button", "np-btn", t("Rebuild Meilisearch Index"));
  btnRebuild.type = "button";
  const btnReset = createEl("button", "np-btn np-btn--danger", t("Clear & Revert to Built-in"));
  btnReset.type = "button";
  actions.append(btnSave, btnTest, btnRebuild, btnReset);
  form.appendChild(actions);

  body.appendChild(form);
  card.appendChild(body);
  page.appendChild(card);
  root.appendChild(page);

  let savedActive = false;
  let busy = false;

  const syncButtons = () => {
    btnSave.disabled = busy;
    btnTest.disabled = busy;
    btnRebuild.disabled = busy || !savedActive;
    btnReset.disabled = busy;
  };

  const setBusy = (nextBusy) => {
    busy = nextBusy;
    syncButtons();
  };

  const applyView = (data) => {
    enabledCheck.checked = Boolean(data.enabled);
    endpointInput.value = data.endpoint || "";
    indexUidInput.value = data.indexUid || "";
    timeoutInput.value = String(data.timeoutSeconds || 5);
    apiKeyInput.value = "";
    clearKeyCheck.checked = false;
    savedActive = Boolean(data.enabled && data.endpoint);
    if (data.hasApiKey) {
      apiKeyHint.textContent = t("An encrypted API key is saved. Changing the endpoint requires re-entering or clearing the key.");
      clearKeyLabel.hidden = false;
    } else {
      apiKeyHint.textContent = t("No API key saved (unauthenticated local instance or enter your key).");
      clearKeyLabel.hidden = true;
    }
    syncButtons();
  };

  const readPayload = () => ({
    endpoint: endpointInput.value.trim(),
    indexUid: indexUidInput.value.trim(),
    apiKey: apiKeyInput.value || null,
    clearApiKey: clearKeyCheck.checked,
    timeoutSeconds: Number.parseInt(timeoutInput.value, 10) || 5,
    enabled: enabledCheck.checked,
  });

  const applyApiErrors = (err) => {
    const errors = err?.fieldErrors;
    if (errors && typeof errors === "object") {
      for (const [key, messages] of Object.entries(errors)) {
        if (fieldErrors[key] && Array.isArray(messages) && messages.length > 0) {
          fieldErrors[key].textContent = messages[0];
          fieldErrors[key].hidden = false;
        }
      }
    }
  };

  const loadSettings = async () => {
    try {
      const data = await apiFetch(ctx, `${apiBase}/settings`, { signal });
      applyView(data);
    } catch (err) {
      if (!isAbortError(err)) {
        setStatus("danger", err?.message || t("Failed to load Meilisearch settings."));
      }
    }
  };

  form.addEventListener("submit", async (e) => {
    e.preventDefault();
    clearFieldErrors();
    setBusy(true);
    setStatus("", "");
    btnSave.textContent = t("Saving…");
    try {
      const data = await apiFetch(ctx, `${apiBase}/settings`, {
        method: "PUT",
        body: readPayload(),
        signal,
      });
      applyView(data);
      if (data.needsRebuild) {
        setStatus("info", t("Meilisearch settings saved. Because the endpoint, index UID, or active state changed, run Rebuild Meilisearch Index to sync existing content."));
      } else if (data.switchedBackToLocal) {
        setStatus("info", t("Meilisearch disabled. Switched back to the built-in database index and queued a background local rebuild."));
      } else {
        setStatus("success", t("Meilisearch settings saved."));
      }
    } catch (err) {
      if (!isAbortError(err)) {
        applyApiErrors(err);
        setStatus("danger", err?.message || t("Failed to save settings. Check the highlighted fields."));
      }
    } finally {
      btnSave.textContent = t("Save Settings");
      setBusy(false);
    }
  });

  btnTest.addEventListener("click", async () => {
    clearFieldErrors();
    setBusy(true);
    setStatus("", "");
    btnTest.textContent = t("Testing…");
    try {
      const data = await apiFetch(ctx, `${apiBase}/test`, {
        method: "POST",
        body: readPayload(),
        signal,
      });
      if (data.healthy) {
        setStatus("success", t("Connection succeeded (status: {0}, documents: {1}).", data.status || "available", data.documentCount ?? 0));
      } else {
        setStatus("danger", t("Connection failed: {0}", data.message || t("Could not reach Meilisearch.")));
      }
    } catch (err) {
      if (!isAbortError(err)) {
        applyApiErrors(err);
        setStatus("danger", t("Connection failed: {0}", err?.message || t("Could not reach Meilisearch.")));
      }
    } finally {
      btnTest.textContent = t("Test Connection");
      setBusy(false);
    }
  });

  btnRebuild.addEventListener("click", async () => {
    setBusy(true);
    setStatus("", "");
    btnRebuild.textContent = t("Rebuilding…");
    try {
      const data = await apiFetch(ctx, `${apiBase}/rebuild`, {
        method: "POST",
        signal,
      });
      setStatus("success", t("Meilisearch index rebuilt: {0} indexed, {1} skipped in {2} ms.", data.indexed, data.skipped, data.elapsedMs));
    } catch (err) {
      if (!isAbortError(err)) {
        setStatus("danger", err?.message || t("Failed to save settings. Check the highlighted fields."));
      }
    } finally {
      btnRebuild.textContent = t("Rebuild Meilisearch Index");
      setBusy(false);
    }
  });

  btnReset.addEventListener("click", async () => {
    setBusy(true);
    setStatus("", "");
    try {
      await apiFetch(ctx, `${apiBase}/settings`, {
        method: "DELETE",
        signal,
      });
      await loadSettings();
      setStatus("success", t("Meilisearch settings cleared; switched back to the built-in database search index and queued a local rebuild."));
    } catch (err) {
      if (!isAbortError(err)) {
        setStatus("danger", err?.message || t("Failed to save settings. Check the highlighted fields."));
      }
    } finally {
      setBusy(false);
    }
  });

  loadSettings();

  return () => {
    controller.abort();
    root.textContent = "";
  };
}
