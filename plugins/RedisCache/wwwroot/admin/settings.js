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
  const targetId = control.id || control.querySelector("input, select, textarea")?.id || "";
  if (targetId) label.htmlFor = targetId;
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
    ? "np-admin-stack redis-cache-settings"
    : "np-admin-page redis-cache-settings";
  const panel = node("div", outerClass);
  const status = node("div", "np-admin-status");
  status.id = "redis-cache-feedback";
  status.setAttribute("aria-live", "polite");
  const retryWrap = node("div", "redis-cache-settings__retry");
  retryWrap.hidden = true;
  const retry = button(__("Retry"));
  retryWrap.append(retry);
  const healthAlertWrap = node("div", "redis-cache-settings__health");
  healthAlertWrap.hidden = true;

  const form = node("form", "np-admin-stack");
  form.autocomplete = "off";
  form.hidden = true;

  const card = node("section", "np-card");
  const cardHead = node("div", "np-card__head");
  const activeBadge = node("span", "np-badge", __("Inactive"));
  cardHead.append(node("h2", "np-card__title", __("Connection Settings")), activeBadge);
  const cardBody = node("div", "np-card__body");

  const host = input("host");
  host.maxLength = 253;
  host.spellcheck = false;
  host.autocapitalize = "none";
  host.placeholder = "127.0.0.1";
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
    row(__("Enable Redis cache"), switchControl(enabled)),
    row(__("Hostname or IP address"), host),
    row(__("Port"), port),
    row(__("ACL username"), username),
    row(__("Password"), password, passwordHelp, clearChoice),
    row(__("Use TLS"), switchControl(tls)),
  );
  cardBody.append(fields);
  card.append(cardHead, cardBody);

  const save = button(__("Save changes"), { type: "submit", primary: true });
  const test = button(__("Test connection"));
  const purge = button(__("Purge Redis cache"));
  const actionsWrap = node("div", "np-savebar np-savebar--static");
  const actionsRight = node("div", "np-savebar__actions");
  actionsRight.append(purge, test, save);
  actionsWrap.append(node("span", "np-savebar__status"), actionsRight);
  form.append(card, actionsWrap);
  panel.append(status, retryWrap, healthAlertWrap, form);

  const inputs = { host, port, username, password };
  let pending = false;
  let savedEnabled = false;

  function feedback(text, tone = "info") {
    status.replaceChildren();
    if (!text) return;
    const alert = node("div", `np-inline-alert np-inline-alert--${tone}`, text);
    alert.setAttribute("role", tone === "danger" ? "alert" : "status");
    status.append(alert);
  }

  function showError(error, message) {
    const serverDetail = (error?.status === 400 || error?.status === 503) && error?.message ? error.message : "";
    feedback(serverDetail || message, "danger");
    for (const [key, control] of Object.entries(inputs)) {
      if (error?.fieldErrors?.[key]) {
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
      purge.disabled = !savedEnabled;
    }
    host.required = enabled.checked;
    password.disabled = pending || clearPassword.checked;
  }

  function renderHealth(settings) {
    const health = settings.health;
    healthAlertWrap.replaceChildren();
    healthAlertWrap.hidden = true;

    if (!settings.enabled || !health || health.status === "disabled") {
      activeBadge.className = "np-badge";
      activeBadge.textContent = __("Inactive");
      return;
    }

    if (health.status === "degraded") {
      activeBadge.className = "np-badge np-badge--danger";
      activeBadge.textContent = __("Degraded");
      const detail = health.error || __("Unable to reach the Redis server.");
      const since = health.degradedSince ? new Date(health.degradedSince).toLocaleString() : "";
      const summary = since
        ? __("Redis cache is unreachable ({0} consecutive failures since {1}): {2}", health.consecutiveFailures ?? 1, since, detail)
        : __("Redis cache is unreachable ({0} consecutive failures): {1}", health.consecutiveFailures ?? 1, detail);
      const alert = node("div", "np-inline-alert np-inline-alert--danger", summary);
      alert.setAttribute("role", "alert");
      healthAlertWrap.append(alert);
      healthAlertWrap.hidden = false;
      return;
    }

    if (health.status === "healthy") {
      activeBadge.className = "np-badge np-badge--success";
      activeBadge.textContent = __("Active");
      return;
    }

    activeBadge.className = "np-badge np-badge--warning";
    activeBadge.textContent = __("Checking…");
  }

  function showSettings(settings) {
    savedEnabled = Boolean(settings.enabled);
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
    renderHealth(settings);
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
    retryWrap.hidden = true;
    feedback(__("Loading Redis settings…"));
    try {
      showSettings(await request("/settings"));
      clearFeedback();
      form.hidden = false;
    } catch (error) {
      if (signal.aborted) return;
      showError(error, __("Redis settings could not be loaded."));
      retryWrap.hidden = false;
    }
  }

  async function submit(mode) {
    if (pending) return;
    if (mode !== "purge" && !form.reportValidity()) return;
    const isTest = mode === "test";
    const isPurge = mode === "purge";
    const activeButton = isTest ? test : isPurge ? purge : save;
    const edit = isPurge ? null : candidate();
    clearFeedback();
    pending = true;
    setButtonLoading(
      activeButton,
      true,
      isTest ? __("Testing the Redis connection…")
        : isPurge ? __("Purging Redis cache…")
          : __("Saving Redis settings…"),
    );
    for (const btn of [test, save, purge]) {
      if (btn !== activeButton) btn.disabled = true;
    }
    updateControls();

    try {
      if (isTest) {
        const res = await request("/test", "POST", edit);
        if (res.success) {
          feedback(__("Redis connection test passed."), "success");
        } else {
          feedback(res.error || __("Redis connection test failed. Check the address, credentials, TLS, and cache permissions."), "danger");
        }
      } else if (isPurge) {
        showSettings(await request("/purge", "POST", {}));
        feedback(__("Purged Redis cache namespace for this site."), "success");
      } else {
        showSettings(await request("/settings", "PUT", edit));
        feedback(__("Redis settings saved."), "success");
      }
    } catch (error) {
      if (signal.aborted) return;
      showError(
        error,
        isTest ? __("The Redis connection test could not be completed.")
          : isPurge ? __("Redis cache could not be purged.")
            : __("Redis settings could not be saved."),
      );
      if (isPurge) {
        try {
          showSettings(await request("/settings"));
        } catch {
        }
      }
    } finally {
      pending = false;
      setButtonLoading(activeButton, false);
      updateControls();
    }
  }

  form.addEventListener("submit", (event) => {
    event.preventDefault();
    void submit("save");
  });
  form.addEventListener("input", () => {
    if (clearPassword.checked) password.value = "";
    clearFeedback();
    updateControls();
  });
  test.addEventListener("click", () => void submit("test"));
  purge.addEventListener("click", () => void submit("purge"));
  retry.addEventListener("click", () => void load());
  element.append(panel);
  void load();

  return () => {
    controller.abort();
    password.value = "";
    panel.remove();
  };
}
