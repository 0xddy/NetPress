import { ApiError } from "@netpress/editor-sdk";
import { button, failure, feedback, field, inRange, isSitePath, node, numberField, settingsRow, switchRow, t } from "./shared.js";

const actionsPath = "/delivery/cdn";
const providerFlags = ["static", "fullSite", "push"];
const availability = ["cdnProbeAvailable", "cdnFullSiteAvailable", "cdnSyncAvailable", "cdnPurgeAllAvailable"];

function validInterval(value) {
  return value === 0 || inRange(value, 15, 1440);
}

export function validCdnSettings(config) {
  return typeof config.cdnProvider === "string" && typeof config.cdnFullSiteProvider === "string" &&
    inRange(config.cdnFullSiteTtlSeconds, 30, 3600) && validInterval(config.cdnSyncIntervalMinutes) &&
    availability.every((key) => typeof config[key] === "boolean") && Array.isArray(config.cdnProviders) &&
    config.cdnProviders.every((provider) => provider && typeof provider.id === "string" && typeof provider.name === "string" &&
      providerFlags.every((key) => typeof provider[key] === "boolean"));
}

function option(value, label) {
  const element = node("option", "", label);
  element.value = value;
  return element;
}

function validOrigin(value, allowPath) {
  const pattern = allowPath ? /^https?:\/\/[^/?#@\\\s]+(?:\/[^?#\\\s]*)?$/i : /^https?:\/\/[^/?#@\\\s]+\/?$/i;
  if (!pattern.test(value) || /\p{Cc}/u.test(value)) return false;
  try {
    const { protocol, hostname } = new URL(value);
    return protocol === "https:" || hostname === "localhost" || hostname === "loopback" || hostname === "[::1]" ||
      /^127(?:\.\d{1,3}){3}$/.test(hostname);
  } catch {
    return false;
  }
}

export function cdnSettings(fields, signal) {
  const enabled = field("input", "cdnEnabled", "cdn-enabled");
  const provider = field("select", "cdnProvider", "cdn-provider", "np-select");
  const origin = field("input", "cdnOrigin", "cdn-origin", "np-input");
  origin.type = "url";
  origin.spellcheck = false;
  const theme = field("input", "cdnThemeAssets", "cdn-theme-assets");
  const plugins = field("input", "cdnPluginAssets", "cdn-plugin-assets");
  const media = field("input", "cdnMedia", "cdn-media");
  const fullSite = field("select", "cdnFullSiteProvider", "cdn-full-site-provider", "np-select");
  const ttl = numberField("cdnFullSiteTtlSeconds", "cdn-full-site-ttl-seconds", 30, 3600);
  const interval = numberField("cdnSyncIntervalMinutes", "cdn-sync-interval-minutes", 0, 1440);
  const rootHelp = t("Enter an HTTPS or loopback HTTP origin with an optional port.");
  const pushHelp = t("Enter an HTTPS or loopback HTTP address with an optional port and path prefix.");
  const ttlHelp = t("Enter a whole number from 30 to 3600 seconds.");
  const intervalHelp = t("Enter 0 to disable scheduled sync, or a whole number from 15 to 1440 minutes.");
  const originHelp = node("p", "np-help", rootHelp);
  const ttlRow = settingsRow(t("Full-site cache lifetime (seconds)"), ttl, node("p", "np-help", ttlHelp));
  const intervalRow = settingsRow(t("Scheduled sync interval (minutes)"), interval, node("p", "np-help", intervalHelp));
  fields.append(
    switchRow(t("Enable the CDN"), enabled),
    settingsRow(t("Static file provider"), provider),
    settingsRow(t("CDN origin"), origin, originHelp),
    switchRow(t("Serve theme assets through the CDN"), theme),
    switchRow(t("Serve plugin assets through the CDN"), plugins),
    switchRow(t("Serve media through the CDN"), media),
    intervalRow,
    settingsRow(t("Full-site provider"), fullSite, node("p", "np-help", t("Caches eligible public pages through the full-site connection configured in the deployment."))),
    ttlRow,
  );

  let providers = [];
  const usesPush = () => providers.some(({ id, push }) => id === provider.value && push);
  function showOptions() {
    originHelp.textContent = usesPush() ? pushHelp : rootHelp;
    intervalRow.hidden = !usesPush();
    ttlRow.hidden = !fullSite.value;
  }

  function select(control, choices, value) {
    if (value && !choices.some((choice) => choice.value === value)) {
      const unavailable = option(value, t("{0} (unavailable)", value));
      unavailable.disabled = true;
      choices.push(unavailable);
    }
    control.replaceChildren(...choices);
    control.value = value;
  }

  function check(control, valid, message) {
    if (valid) return;
    control.setAttribute("aria-invalid", "true");
    control.focus();
    throw new ApiError(message, 0);
  }

  for (const input of [origin, ttl, interval]) {
    input.addEventListener("input", () => input.removeAttribute("aria-invalid"), { signal });
  }
  provider.addEventListener("change", () => {
    origin.removeAttribute("aria-invalid");
    showOptions();
  }, { signal });
  fullSite.addEventListener("change", showOptions, { signal });

  return {
    sync(config) {
      providers = config.cdnProviders;
      enabled.checked = config.cdnEnabled;
      origin.value = config.cdnOrigin;
      theme.checked = config.cdnThemeAssets;
      plugins.checked = config.cdnPluginAssets;
      media.checked = config.cdnMedia;
      select(provider, providers.filter((item) => item.static).map(({ id, name }) => option(id,
        id === "mirror" ? t("Generic Mirror") : id === "ftp" ? t("Self-hosted / FTP Upload") : name)), config.cdnProvider);
      select(fullSite, [option("", t("Disabled")), ...providers.filter((item) => item.fullSite).map(({ id, name }) => option(id, name))],
        config.cdnFullSiteProvider);
      ttl.value = String(config.cdnFullSiteTtlSeconds);
      interval.value = String(config.cdnSyncIntervalMinutes);
      for (const input of [origin, ttl, interval]) input.removeAttribute("aria-invalid");
      showOptions();
    },
    draft(config) {
      const value = origin.value.trim();
      const lifetime = fullSite.value ? ttl.valueAsNumber : config.cdnFullSiteTtlSeconds;
      const syncInterval = usesPush() ? interval.valueAsNumber : config.cdnSyncIntervalMinutes;
      check(origin, (!value && !enabled.checked) || validOrigin(value, usesPush()), originHelp.textContent);
      check(ttl, inRange(lifetime, 30, 3600), ttlHelp);
      check(interval, validInterval(syncInterval), intervalHelp);
      return {
        cdnEnabled: enabled.checked, cdnProvider: provider.value, cdnOrigin: value, cdnThemeAssets: theme.checked,
        cdnPluginAssets: plugins.checked, cdnMedia: media.checked, cdnFullSiteProvider: fullSite.value,
        cdnFullSiteTtlSeconds: lifetime, cdnSyncIntervalMinutes: syncInterval,
      };
    },
  };
}

function exactPath(value, fullSite) {
  if (value.length > 1024 || /%2f/i.test(value)) return false;
  try {
    const decoded = decodeURIComponent(value);
    return isSitePath(decoded) && (fullSite || !decoded.endsWith("/"));
  } catch {
    return false;
  }
}

export function cdnActions({ request, signal, status, run }) {
  const actions = node("div", "total-cache-cdn-actions");
  const target = field("select", "target", "cdn-action-target", "np-select");
  const staticFiles = option("static", t("Static files"));
  const fullSitePages = option("fullSite", t("Full-site pages"));
  target.append(staticFiles, fullSitePages);
  function controlGroup(label, control) {
    const wrap = node("div", "total-cache-cdn-purge-input");
    const caption = node("label", "np-label", label);
    caption.htmlFor = control.id;
    wrap.append(caption, control);
    return wrap;
  }

  const targetField = controlGroup(t("CDN action scope"), target);
  const probe = button(t("Test CDN connection"));
  probe.id = "total-cache-cdn-test";
  const purge = button(t("Purge all static CDN files"));
  purge.id = "total-cache-cdn-purge-all";
  const purgeForm = node("form", "total-cache-cdn-purge-form");
  purgeForm.noValidate = true;
  const path = field("input", "path", "cdn-purge-path", "np-input");
  path.type = "text";
  path.maxLength = 1024;
  path.spellcheck = false;
  const pathField = controlGroup(t("Static file path"), path);
  const pathLabel = pathField.firstElementChild;
  const single = button(t("Purge this CDN file"), false, "submit");
  single.id = "total-cache-cdn-purge-single";
  purgeForm.append(pathField, single);
  const block = node("p", "np-help total-cache-cdn-purge-note");
  block.id = "total-cache-cdn-purge-note";
  for (const control of [probe, purge, single]) control.setAttribute("aria-describedby", block.id);

  const syncForm = node("form", "total-cache-cdn-purge-form");
  const scope = field("select", "scope", "cdn-sync-scope", "np-select");
  scope.append(option("all", t("All enabled static files")), option("theme", t("Theme assets")),
    option("plugin", t("Plugin assets")), option("media", t("Media")));
  const sync = button(t("Sync CDN files"), false, "submit");
  sync.id = "total-cache-cdn-sync";
  syncForm.append(controlGroup(t("Sync scope"), scope), sync);
  const jobStatus = node("div");
  jobStatus.id = "total-cache-cdn-sync-status";
  jobStatus.setAttribute("aria-live", "polite");
  const buttons = node("div", "total-cache-cdn-actions__buttons");
  buttons.append(targetField, probe, purge);
  actions.append(buttons, purgeForm, block, syncForm, jobStatus);

  const checkConnection = t("Check the CDN provider connection in the deployment and try again.");
  const jobStates = {
    pending: [t("CDN synchronization has been queued."), "info"],
    running: [t("CDN synchronization is running."), "info"],
    succeeded: [t("CDN synchronization finished."), "success"],
    failed: [t("CDN synchronization failed and is waiting for a retry."), "danger"],
    dead: [t("CDN synchronization failed after all retry attempts."), "danger"],
  };
  let config;
  let busy;
  let jobId;
  let timer;
  const fullSite = () => target.value === "fullSite";
  const validId = (id) => Number.isSafeInteger(id) && id > 0;
  const pathHelp = () => fullSite() ? t("Enter the path to a single public page on this site.")
    : t("Enter the path to a single public static file on this site.");

  function update(saved, pending) {
    config = saved;
    busy = pending;
    actions.hidden = !config?.canConfigure && !config?.canPurge;
    if (!config) return;
    fullSitePages.disabled = !config.cdnFullSiteProvider;
    if (fullSitePages.disabled && fullSite()) target.value = "static";
    target.disabled = busy || fullSitePages.disabled;
    targetField.hidden = fullSitePages.disabled;
    probe.hidden = !config.canConfigure;
    purge.hidden = purgeForm.hidden = !config.canPurge;
    const active = fullSite() ? config.cdnFullSiteAvailable : config.cdnEnabled;
    const canProbe = active && (fullSite() || config.cdnProbeAvailable);
    const canPurgeAll = active && (fullSite() || config.cdnPurgeAllAvailable);
    const canPurgeSingle = active && (fullSite() || config.cdnPurgeAvailable);
    probe.disabled = busy || !canProbe;
    purge.disabled = busy || !canPurgeAll;
    path.disabled = single.disabled = busy || !canPurgeSingle;
    const staticProvider = config.cdnProviders.find(({ id }) => id === config.cdnProvider);
    syncForm.hidden = !config.canConfigure || !staticProvider?.push || fullSite();
    scope.disabled = sync.disabled = busy || !config.cdnEnabled || !config.cdnSyncAvailable;
    scope.options[1].disabled = !config.cdnThemeAssets;
    scope.options[2].disabled = !config.cdnPluginAssets;
    scope.options[3].disabled = !config.cdnMedia;
    if (scope.selectedOptions[0]?.disabled) scope.value = "all";
    const enabled = fullSite() ? Boolean(config.cdnFullSiteProvider) : config.cdnEnabled;
    const available = (config.canConfigure && canProbe) || (config.canPurge && (canPurgeAll || canPurgeSingle));
    const syncUnavailable = !syncForm.hidden && !config.cdnSyncAvailable;
    block.textContent = !enabled ? t("Enable and save the CDN to use its actions.")
      : !available || syncUnavailable ? t("Configure a connection for this CDN provider in the deployment.") : "";
    purge.textContent = fullSite() ? t("Purge all CDN pages") : t("Purge all static CDN files");
    single.textContent = fullSite() ? t("Purge this CDN page") : t("Purge this CDN file");
    pathLabel.textContent = fullSite() ? t("Public page path") : t("Static file path");
  }

  async function poll(id) {
    try {
      const job = await request(`${actionsPath}/sync/${id}`);
      if (signal.aborted || id !== jobId) return;
      if (job?.id !== id || !Object.hasOwn(jobStates, job.status)) {
        throw new ApiError(t("The server returned an invalid CDN job status."), 0);
      }
      const [message, tone] = jobStates[job.status];
      feedback(jobStatus, message, tone, tone === "danger" ? checkConnection : undefined);
      if (job.status !== "succeeded" && job.status !== "dead") timer = setTimeout(() => void poll(id), 2000);
    } catch (error) {
      if (!signal.aborted && id === jobId) failure(jobStatus, t("The CDN job status could not be loaded."), error);
    }
  }

  function watch(id) {
    clearTimeout(timer);
    jobId = id;
    feedback(jobStatus, jobStates.pending[0], "info");
    timer = setTimeout(() => void poll(id), 2000);
  }

  async function command(name, payload, fallback, onResult) {
    await run(async () => {
      try {
        const result = await request(`${actionsPath}/${name}`, "POST", payload);
        if (!signal.aborted) onResult(result);
      } catch (error) {
        if (signal.aborted) return;
        const detail = error.status === 400 && name === "purge" ? pathHelp()
          : error.status === 409 || error.status === 502 ? checkConnection : undefined;
        failure(status, fallback, error, undefined, detail);
      }
    });
  }

  function purgePath(value) {
    void command("purge", { path: value, fullSite: fullSite() }, t("The CDN purge could not be completed."),
      (result) => {
        if (result?.state === "accepted") {
          if (validId(result.id)) watch(result.id);
          else feedback(status, t("The CDN provider accepted the purge request."), "info");
        } else {
          feedback(status, t("CDN purge completed."), "success");
        }
      });
  }

  target.addEventListener("change", () => {
    path.value = "";
    path.removeAttribute("aria-invalid");
    update(config, busy);
  }, { signal });
  probe.addEventListener("click", () => {
    if (probe.disabled) return;
    void command("test", { fullSite: fullSite() }, t("The CDN connection test failed."),
      () => feedback(status, t("CDN connection test passed."), "success"));
  }, { signal });
  purge.addEventListener("click", () => { if (!purge.disabled) purgePath(null); }, { signal });
  path.addEventListener("input", () => path.removeAttribute("aria-invalid"), { signal });
  purgeForm.addEventListener("submit", (event) => {
    event.preventDefault();
    if (single.disabled) return;
    const value = path.value.trim();
    if (!exactPath(value, fullSite())) {
      path.setAttribute("aria-invalid", "true");
      path.focus();
      feedback(status, pathHelp(), "danger");
      return;
    }
    purgePath(value);
  }, { signal });
  syncForm.addEventListener("submit", (event) => {
    event.preventDefault();
    if (sync.disabled) return;
    void command("sync", { scope: scope.value }, t("CDN synchronization could not be queued."), (result) => {
      if (!validId(result?.id)) throw new ApiError(t("The server returned an invalid CDN job status."), 0);
      watch(result.id);
    });
  }, { signal });
  signal.addEventListener("abort", () => clearTimeout(timer), { once: true });
  return { actions, update };
}
