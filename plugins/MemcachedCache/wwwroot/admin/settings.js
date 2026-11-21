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
  label.htmlFor = control.id;
  const body = node("div", "np-settings__control");
  body.append(control);
  element.append(label, body);
  return element;
}

export default function mount(element, context) {
  const controller = new AbortController();
  const { signal } = controller;
  const api = pluginApi(context, context.page);
  const request = (path, method = "GET", body) => apiFetch(context, api + path, { method, body, signal });

  const panel = node("div", "memcached-cache-settings");
  const status = node("div");
  status.id = "memcached-cache-feedback";
  status.setAttribute("aria-live", "polite");
  const retry = node("button", "np-btn", __("Retry"));
  retry.type = "button";
  retry.hidden = true;
  const form = node("form");
  form.autocomplete = "off";
  form.hidden = true;

  const host = input("host", "text");
  host.maxLength = 253;
  host.spellcheck = false;
  host.autocapitalize = "none";
  const port = input("port", "number");
  port.required = true;
  port.min = "1";
  port.max = "65535";
  port.step = "1";
  const enabled = input("enabled", "checkbox");
  const enabledLabel = node("label", "np-check memcached-cache-settings__enabled");
  enabledLabel.append(enabled, node("span", "np-check__text", __("Enable Memcached cache")));

  const fields = node("fieldset", "np-fieldset np-settings");
  fields.append(
    row(__("Hostname or IP address"), host),
    row(__("Port"), port),
    enabledLabel,
  );

  const save = node("button", "np-btn np-btn--primary", __("Save changes"));
  save.type = "submit";
  const test = node("button", "np-btn", __("Test connection"));
  test.type = "button";
  const actions = node("div", "np-savebar np-savebar--static");
  actions.append(save, test);
  form.append(fields, actions);
  panel.append(status, retry, form);

  const inputs = { host, port };
  let pending = false;

  function feedback(text, tone = "info") {
    status.className = `np-inline-alert np-inline-alert--${tone}`;
    status.textContent = text;
    status.hidden = text.length === 0;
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
    save.disabled = pending;
    test.disabled = pending || host.value.trim().length === 0;
    host.required = enabled.checked;
  }

  function showSettings(settings) {
    host.value = settings.host;
    port.value = String(settings.port);
    enabled.checked = settings.enabled;
    updateControls();
  }

  async function load() {
    retry.hidden = true;
    feedback(__("Loading Memcached settings…"));
    try {
      showSettings(await request("/settings"));
      clearFeedback();
      form.hidden = false;
    } catch (error) {
      if (signal.aborted) return;
      showError(error, __("Memcached settings could not be loaded."));
      retry.hidden = false;
    }
    if (!signal.aborted && !panel.isConnected) element.append(panel);
  }

  async function submit(isTest) {
    if (pending || !form.reportValidity()) return;
    const edit = { host: host.value.trim(), port: port.valueAsNumber, enabled: enabled.checked };
    clearFeedback();
    pending = true;
    updateControls();
    feedback(isTest ? __("Testing the Memcached connection…") : __("Saving Memcached settings…"));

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
  void load();

  return () => {
    controller.abort();
    panel.remove();
  };
}
