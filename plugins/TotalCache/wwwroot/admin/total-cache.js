import { ApiError, apiFetch, createLocalizer, pluginApi } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress.total-cache");
const t = (message, ...args) => localizer.sprintf(localizer.__(message), ...args);
const dashboardUrl = "/admin/total-cache";
const settingsUrl = `${dashboardUrl}/settings`;
const minLifetime = 1;
const maxLifetime = 86400;

function node(tag, className, text) {
  const element = document.createElement(tag);
  if (className) element.className = className;
  if (text !== undefined) element.textContent = text;
  return element;
}

function tab(url, label, activeUrl) {
  const link = node("a", "np-tabs__item", label);
  link.href = url;
  link.dataset.enhanceNav = "false";
  if (url === activeUrl) link.setAttribute("aria-current", "page");
  return link;
}

function button(label, primary = false, type = "button") {
  const control = node("button", primary ? "np-btn np-btn--primary" : "np-btn", label);
  control.type = type;
  return control;
}

function feedback(host, message, tone, detail, action) {
  const alert = node("div", `np-inline-alert np-inline-alert--${tone}`);
  if (tone === "danger") alert.setAttribute("role", "alert");
  const content = node("div", "total-cache-feedback");
  content.append(node("div", "", message));
  if (detail) content.append(node("div", "np-help", detail));
  if (action) content.append(action);
  alert.append(content);
  host.replaceChildren(alert);
}

function failure(host, message, error, retry) {
  const denied = error.status === 401 || error.status === 403;
  const detail = denied
    ? t("You do not have permission or your session has expired.")
    : error.status === 0 ? error.message : undefined;
  feedback(host, message, "danger", detail, retry);
}

function duration(value, format) {
  return value === 1 ? t("{0} second", format.format(value)) : t("{0} seconds", format.format(value));
}

function settingsRow(label, control, description, labelled = control) {
  const row = node("div", "np-settings__row");
  const caption = node("label", "np-settings__label", label);
  caption.htmlFor = labelled.id;
  const body = node("div", "np-settings__control");
  body.append(control);
  if (description) body.append(description);
  row.append(caption, body);
  return row;
}

function summaryRow(label, value) {
  const row = node("div", "total-cache-summary__row");
  row.append(node("dt", "", label), value);
  return row;
}

function assertSettings(settings) {
  if (!settings || typeof settings.enabled !== "boolean" || typeof settings.canConfigure !== "boolean" ||
      typeof settings.canPurge !== "boolean" || !Number.isInteger(settings.lifetimeSeconds) ||
      settings.lifetimeSeconds < minLifetime || settings.lifetimeSeconds > maxLifetime) {
    throw new ApiError(t("The server returned invalid page cache settings."), 0);
  }
  return settings;
}

export default function mount(el, ctx) {
  const controller = new AbortController();
  const { signal } = controller;
  const activeUrl = new URL(ctx.page.url, location.href).pathname.replace(/\/$/, "");
  const isSettings = activeUrl === settingsUrl;
  const api = pluginApi(ctx, ctx.page);
  const numberFormat = new Intl.NumberFormat(ctx.locale);
  const host = node("div", "total-cache-admin");
  const navigation = node("nav", "np-tabs");
  navigation.setAttribute("aria-label", t("Performance navigation"));
  const dashboardTab = tab(dashboardUrl, t("Dashboard"), activeUrl);
  const settingsTab = tab(settingsUrl, t("General settings"), activeUrl);
  navigation.append(dashboardTab);
  const loadStatus = node("div");
  loadStatus.setAttribute("aria-live", "polite");
  const content = node("div");
  host.append(navigation, loadStatus, content);
  el.append(host);
  let loading = false;

  function request(path, method = "GET", body) {
    if (!api) throw new ApiError(t("The page cache API is unavailable."), 0);
    if (method !== "GET" && (!ctx.csrf?.header || !ctx.csrf.token)) {
      throw new ApiError(t("The security token is missing. Reload the page and try again."), 0);
    }
    return apiFetch(ctx, api + path, { method, body, signal });
  }

  function render(initial) {
    let settings = initial;
    let pending = null;

    const card = node("section", "np-card");
    const head = node("div", "np-card__head");
    const cacheState = node("span");
    cacheState.setAttribute("aria-live", "polite");
    head.append(node("h2", "np-card__title", t("Page Cache")), cacheState);
    const cardBody = node("div", "np-card__body");

    const storage = node("dd", "", t("In-process memory"));
    const lifetimeSummary = node("dd");
    const summary = node("dl", "total-cache-summary");
    const lifetimeRow = summaryRow(t("Cache lifetime"), lifetimeSummary);
    summary.append(summaryRow(t("Storage"), storage), lifetimeRow);
    cardBody.append(summary);

    const form = node("form");
    form.noValidate = true;
    const fields = node("fieldset", "np-fieldset np-settings");
    const enabled = node("input");
    enabled.id = "total-cache-enabled";
    enabled.type = "checkbox";
    enabled.name = "enabled";
    enabled.setAttribute("role", "switch");
    const switchWrap = node("label", "np-switch");
    const track = node("span", "np-switch__track");
    track.setAttribute("aria-hidden", "true");
    switchWrap.append(enabled, track);
    const enabledRow = settingsRow(t("Enable page cache"), switchWrap, null, enabled);
    const lifetime = node("input", "np-input total-cache-lifetime");
    lifetime.id = "total-cache-lifetime";
    lifetime.name = "lifetimeSeconds";
    lifetime.type = "number";
    lifetime.min = String(minLifetime);
    lifetime.max = String(maxLifetime);
    lifetime.step = "1";
    lifetime.required = true;
    const range = node("p", "np-help", t("Enter a whole number from 1 to 86,400 seconds."));
    range.id = "total-cache-lifetime-help";
    lifetime.setAttribute("aria-describedby", range.id);
    fields.append(enabledRow, settingsRow(t("Cache lifetime (seconds)"), lifetime, range));
    const save = button(t("Save settings"), true, "submit");
    const saveBar = node("div", "np-savebar");
    saveBar.append(save);
    const saveStatus = node("div");
    saveStatus.setAttribute("aria-live", "polite");
    form.append(fields, saveBar);
    const permission = node("p", "np-help", t("You do not have permission to change page cache settings."));
    if (isSettings) cardBody.append(form, permission, saveStatus);

    const purge = button(t("Purge page cache"));
    const purgeStatus = node("div");
    purgeStatus.setAttribute("aria-live", "polite");
    const footer = node("div", "np-card__foot total-cache-purge");
    footer.append(purge, purgeStatus);
    card.append(head, cardBody, footer);
    content.replaceChildren(card);

    function syncAccess() {
      if (settings.canConfigure) navigation.append(settingsTab);
      else settingsTab.remove();
      form.hidden = !settings.canConfigure;
      permission.hidden = settings.canConfigure;
      lifetimeRow.hidden = isSettings && settings.canConfigure;
      footer.hidden = !settings.canPurge;
    }

    function syncSettings() {
      cacheState.textContent = settings.enabled ? t("Enabled") : t("Disabled");
      cacheState.className = settings.enabled ? "np-badge np-badge--success" : "np-badge";
      lifetimeSummary.textContent = duration(settings.lifetimeSeconds, numberFormat);
      enabled.checked = settings.enabled;
      lifetime.value = String(settings.lifetimeSeconds);
      syncAccess();
    }

    function setPending(action) {
      pending = action;
      fields.disabled = action === "save";
      save.disabled = action !== null;
      purge.disabled = action !== null;
      save.textContent = action === "save" ? t("Saving…") : t("Save settings");
      purge.textContent = action === "purge" ? t("Purging…") : t("Purge page cache");
      form.setAttribute("aria-busy", String(action === "save"));
      footer.setAttribute("aria-busy", String(action === "purge"));
    }

    if (isSettings) {
      lifetime.addEventListener("input", () => lifetime.removeAttribute("aria-invalid"), { signal });
      form.addEventListener("submit", async (event) => {
        event.preventDefault();
        if (pending || !settings.canConfigure) return;
        const lifetimeSeconds = lifetime.valueAsNumber;
        if (!Number.isInteger(lifetimeSeconds) || lifetimeSeconds < minLifetime || lifetimeSeconds > maxLifetime) {
          lifetime.setAttribute("aria-invalid", "true");
          feedback(saveStatus, t("Enter a whole number from 1 to 86,400 seconds."), "danger");
          lifetime.focus();
          return;
        }
        lifetime.removeAttribute("aria-invalid");
        const draft = { enabled: enabled.checked, lifetimeSeconds };
        saveStatus.replaceChildren();
        setPending("save");
        try {
          const saved = assertSettings(await request("/settings", "PUT", draft));
          if (signal.aborted) return;
          settings = saved;
          syncSettings();
          feedback(saveStatus, t("Page cache settings saved."), "success");
        } catch (error) {
          if (!signal.aborted) {
            failure(saveStatus, t("The page cache settings could not be saved."), error);
          }
        } finally {
          if (!signal.aborted) setPending(null);
        }
      }, { signal });
    }

    purge.addEventListener("click", async () => {
      if (pending || !settings.canPurge) return;
      purgeStatus.replaceChildren();
      setPending("purge");
      try {
        await request("/purge", "POST");
        if (!signal.aborted) feedback(purgeStatus, t("All cached pages for this site were purged."), "success");
      } catch (error) {
        if (!signal.aborted) {
          failure(purgeStatus, t("The page cache could not be purged."), error);
        }
      } finally {
        if (!signal.aborted) setPending(null);
      }
    }, { signal });

    syncSettings();
  }

  async function load() {
    if (loading || signal.aborted) return;
    loading = true;
    feedback(loadStatus, t("Loading page cache settings…"), "info");
    try {
      const settings = assertSettings(await request("/settings"));
      if (!signal.aborted) {
        render(settings);
        loadStatus.replaceChildren();
      }
    } catch (error) {
      if (!signal.aborted) {
        const retry = button(t("Retry"));
        retry.addEventListener("click", load, { once: true, signal });
        failure(loadStatus, t("The page cache settings could not be loaded."), error, retry);
      }
    } finally {
      loading = false;
    }
  }

  void load();
  return () => {
    controller.abort();
    host.remove();
  };
}
