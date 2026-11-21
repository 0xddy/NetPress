import { apiFetch, createLocalizer, pluginApi } from "@netpress/editor-sdk";

const { __ } = createLocalizer("netpress.redis-cache");

function node(tag, className = "", text) {
  const element = document.createElement(tag);
  if (className) element.className = className;
  if (text !== undefined) element.textContent = text;
  return element;
}

function input(name, type = "text") {
  const control = node("input", type === "checkbox" ? "" : "np-input");
  control.id = `redis-cache-${name}`;
  control.name = name;
  control.type = type;
  return control;
}

function row(title, control, ...extras) {
  const element = node("div", "np-settings__row");
  const label = node("label", "np-settings__label", title);
  label.htmlFor = control.id;
  const body = node("div", "np-settings__control");
  body.append(control, ...extras);
  element.append(label, body);
  return element;
}

function checkbox(control, text) {
  const label = node("label", "np-check");
  label.append(control, node("span", "np-check__text", text));
  return label;
}

function button(text, { type = "button", primary = false } = {}) {
  const control = node("button", primary ? "np-btn np-btn--primary" : "np-btn", text);
  control.type = type;
  return control;
}

export default function mount(element, context) {
  const controller = new AbortController();
  const { signal } = controller;
  const api = pluginApi(context, context.page);
  const request = (path, method = "GET", body) => apiFetch(context, api + path, { method, body, signal });

  const panel = node("div", "redis-cache-settings");
  const status = node("div");
  status.id = "redis-cache-feedback";
  status.setAttribute("aria-live", "polite");
  const retry = button(__("Retry"));
  retry.hidden = true;
  const form = node("form");
  form.autocomplete = "off";
  form.hidden = true;

  const host = input("host");
  host.maxLength = 253;
  host.spellcheck = false;
  host.autocapitalize = "none";
  const port = input("port", "number");
  port.required = true;
  port.min = "1";
  port.max = "65535";
  port.step = "1";
  const username = input("username");
  username.maxLength = 512;
  username.spellcheck = false;
  username.autocapitalize = "none";
  const password = input("password", "password");
  password.autocomplete = "new-password";
  password.maxLength = 4096;
  const passwordHelp = node("p", "np-help");
  passwordHelp.id = "redis-cache-password-help";
  password.setAttribute("aria-describedby", passwordHelp.id);
  const clearPassword = input("clear-password", "checkbox");
  const clearChoice = checkbox(clearPassword, __("Clear saved password"));
  const tls = input("tls", "checkbox");
  const enabled = input("enabled", "checkbox");

  const fields = node("fieldset", "np-fieldset np-settings");
  fields.append(
    row(__("Hostname or IP address"), host),
    row(__("Port"), port),
    row(__("ACL username"), username),
    row(__("Password"), password, passwordHelp, clearChoice),
  );
  const choices = node("div", "np-choice-list redis-cache-settings__choices");
  choices.append(checkbox(tls, __("Use TLS")), checkbox(enabled, __("Enable Redis cache")));
  fields.append(choices);

  const save = button(__("Save changes"), { type: "submit", primary: true });
  const test = button(__("Test connection"));
  const actions = node("div", "np-savebar np-savebar--static");
  actions.append(save, test);
  form.append(fields, actions);
  panel.append(status, retry, form);

  const inputs = { host, port, username, password };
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
    password.disabled = clearPassword.checked;
  }

  function showSettings(settings) {
    host.value = settings.host;
    port.value = String(settings.port);
    username.value = settings.username ?? "";
    password.value = "";
    passwordHelp.textContent = settings.hasPassword
      ? __("A password is saved. Leave the field blank to keep it.")
      : __("No password is saved.");
    clearPassword.checked = false;
    clearChoice.hidden = !settings.hasPassword;
    tls.checked = settings.tls;
    enabled.checked = settings.enabled;
    updateControls();
  }

  function candidate() {
    return {
      host: host.value.trim(),
      port: port.valueAsNumber,
      username: username.value || null,
      password: password.value,
      clearPassword: clearPassword.checked,
      tls: tls.checked,
      enabled: enabled.checked,
    };
  }

  async function load() {
    retry.hidden = true;
    feedback(__("Loading Redis settings…"));
    try {
      showSettings(await request("/settings"));
      clearFeedback();
      form.hidden = false;
    } catch (error) {
      if (signal.aborted) return;
      showError(error, __("Redis settings could not be loaded."));
      retry.hidden = false;
    }
    if (!signal.aborted && !panel.isConnected) element.append(panel);
  }

  async function submit(isTest) {
    if (pending || !form.reportValidity()) return;
    const edit = candidate();
    clearFeedback();
    pending = true;
    updateControls();
    feedback(isTest ? __("Testing the Redis connection…") : __("Saving Redis settings…"));

    try {
      if (isTest) {
        const { success } = await request("/test", "POST", edit);
        if (success) feedback(__("Redis connection test passed."), "success");
        else feedback(__("Redis connection test failed. Check the address, credentials, TLS, and cache permissions."), "danger");
      } else {
        showSettings(await request("/settings", "PUT", edit));
        feedback(__("Redis settings saved."), "success");
      }
    } catch (error) {
      if (signal.aborted) return;
      showError(error, isTest ? __("The Redis connection test could not be completed.") : __("Redis settings could not be saved."));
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
    if (clearPassword.checked) password.value = "";
    clearFeedback();
    updateControls();
  });
  test.addEventListener("click", () => void submit(true));
  retry.addEventListener("click", () => void load());
  void load();

  return () => {
    controller.abort();
    password.value = "";
    panel.remove();
  };
}
