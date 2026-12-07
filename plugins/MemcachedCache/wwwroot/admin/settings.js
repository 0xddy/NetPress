import { apiFetch, createLocalizer, pluginApi } from "@netpress/editor-sdk";

const { __ } = createLocalizer("netpress.memcached-cache");

function node(tag, className = "", text) {
  const element = document.createElement(tag);
  if (className) element.className = className;
  if (text !== undefined) element.textContent = text;
  return element;
}

function input(name, type) {
  const control = node("input", type === "checkbox" ? "" : "np-input");
  control.id = `memcached-cache-${name}`;
  control.name = name;
  control.type = type;
  return control;
}

function row(title, control) {
  const element = node("div", "np-settings__row");
  const label = node("label", "np-settings__label", title);
  const targetId = control.id || control.querySelector("input, select, textarea")?.id || "";
  if (targetId) label.htmlFor = targetId;
  const body = node("div", "np-settings__control");
  body.append(control);
  element.append(label, body);
  return element;
}

function switchControl(control) {
  control.className = "np-switch__input";
  control.setAttribute("role", "switch");
  const label = node("label", "np-switch");
  const track = node("span", "np-switch__track");
  track.setAttribute("aria-hidden", "true");
  label.append(control, track);
  return label;
}

function button(text, { type = "button", primary = false } = {}) {
  const control = node("button", primary ? "np-btn np-btn--primary" : "np-btn", text);
  control.type = type;
  control.dataset.npLabel = text;
  return control;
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

export default function mount(element, context) {
  const controller = new AbortController();
  const { signal } = controller;
  const api = pluginApi(context, context.page);
  const request = (path, method = "GET", body) => apiFetch(context, api + path, { method, body, signal });

  const outerClass = element.closest(".np-admin-page")
    ? "np-admin-stack memcached-cache-settings"
    : "np-admin-page memcached-cache-settings";
  const panel = node("div", outerClass);
  const status = node("div", "np-admin-status");
  status.id = "memcached-cache-feedback";
  status.setAttribute("aria-live", "polite");
  const retryWrap = node("div", "memcached-cache-settings__retry");
  retryWrap.hidden = true;
  const retry = button(__("Retry"));
  retryWrap.append(retry);

  const form = node("form", "np-admin-stack");
  form.autocomplete = "off";
  form.hidden = true;

  const card = node("section", "np-card");
  const cardHead = node("div", "np-card__head");
  const activeBadge = node("span", "np-badge", __("Inactive"));
  cardHead.append(node("h2", "np-card__title", __("Connection Settings")), activeBadge);
  const cardBody = node("div", "np-card__body");

  const host = input("host", "text");
  host.maxLength = 253;
  host.spellcheck = false;
  host.autocapitalize = "none";
  host.placeholder = "127.0.0.1";
  const port = input("port", "number");
  port.required = true;
  port.min = "1";
  port.max = "65535";
  port.step = "1";
  const enabled = input("enabled", "checkbox");

  const fields = node("fieldset", "np-fieldset np-settings");
  fields.append(
    row(__("Enable Memcached cache"), switchControl(enabled)),
    row(__("Hostname or IP address"), host),
    row(__("Port"), port),
  );
  cardBody.append(fields);
  card.append(cardHead, cardBody);

  const save = button(__("Save changes"), { type: "submit", primary: true });
  const test = button(__("Test connection"));
  const actionsWrap = node("div", "np-savebar np-savebar--static");
  const actionsRight = node("div", "np-savebar__actions");
  actionsRight.append(test, save);
  actionsWrap.append(node("span", "np-savebar__status"), actionsRight);
  form.append(card, actionsWrap);
  panel.append(status, retryWrap, form);

  const inputs = { host, port };
  let pending = false;

  function feedback(text, tone = "info") {
    status.replaceChildren();
    if (!text) return;
    const alert = node("div", `np-inline-alert np-inline-alert--${tone}`, text);
    alert.setAttribute("role", tone === "danger" ? "alert" : "status");
    status.append(alert);
  }

  function showError(error, message) {
    feedback(error.status === 400 ? error.message : message, "danger");
    for (const [key, control] of Object.entries(inputs)) {
      if (error.fieldErrors?.[key]) {
        control.setAttribute("aria-invalid", "true");
        control.setAttribute("aria-errormessage", status.id);
      }
    }
  }

  function clearFeedback() {
    feedback("");
    for (const control of Object.values(inputs)) {
      control.removeAttribute("aria-invalid");
      control.removeAttribute("aria-errormessage");
    }
  }

  function updateControls() {
    fields.disabled = pending;
    if (!pending) {
      save.disabled = false;
      test.disabled = host.value.trim().length === 0;
    }
    host.required = enabled.checked;
  }

  function showSettings(settings) {
    host.value = settings.host;
    port.value = String(settings.port);
    enabled.checked = settings.enabled;
    activeBadge.className = settings.enabled ? "np-badge np-badge--success" : "np-badge";
    activeBadge.textContent = settings.enabled ? __("Active") : __("Inactive");
    updateControls();
  }

  async function load() {
    retryWrap.hidden = true;
    feedback(__("Loading Memcached settings…"));
    try {
      showSettings(await request("/settings"));
      clearFeedback();
      form.hidden = false;
    } catch (error) {
      if (signal.aborted) return;
      showError(error, __("Memcached settings could not be loaded."));
      retryWrap.hidden = false;
    }
  }

  async function submit(isTest) {
    if (pending || !form.reportValidity()) return;
    const edit = { host: host.value.trim(), port: port.valueAsNumber, enabled: enabled.checked };
    clearFeedback();
    pending = true;
    setButtonLoading(isTest ? test : save, true, isTest ? __("Testing the Memcached connection…") : __("Saving Memcached settings…"));
    (isTest ? save : test).disabled = true;
    updateControls();

    try {
      if (isTest) {
        const { success } = await request("/test", "POST", edit);
        if (success) feedback(__("Memcached connection test passed."), "success");
        else feedback(__("Memcached connection test failed. Check the address and port."), "danger");
      } else {
        showSettings(await request("/settings", "PUT", edit));
        feedback(__("Memcached settings saved."), "success");
      }
    } catch (error) {
      if (signal.aborted) return;
      showError(error, isTest ? __("The Memcached connection test could not be completed.") : __("Memcached settings could not be saved."));
    } finally {
      pending = false;
      setButtonLoading(isTest ? test : save, false);
      updateControls();
    }
  }

  form.addEventListener("submit", (event) => {
    event.preventDefault();
    void submit(false);
  });
  form.addEventListener("input", () => {
    clearFeedback();
    updateControls();
  });
  test.addEventListener("click", () => void submit(true));
  retry.addEventListener("click", () => void load());
  element.append(panel);
  void load();

  return () => {
    controller.abort();
    panel.remove();
  };
}
