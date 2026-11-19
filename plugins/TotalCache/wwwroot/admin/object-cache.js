import { ApiError } from "@netpress/editor-sdk";
import {
  button, duration, failure, feedback, field, inRange, maxLifetime, minLifetime,
  node, numberField, objectCacheUrl, settingsRow, summaryRow, switchRow, t,
} from "./shared.js";

const backendStatuses = ["available", "unavailable", "unconfigured"];
const purgeTimes = Array.from({ length: 48 }, (_, index) => {
  const hour = String(Math.floor(index / 2)).padStart(2, "0");
  return `${hour}:${index % 2 === 0 ? "00" : "30"}`;
});
const purgeIntervals = new Map([
  ["hourly", t("Hourly")],
  ["twicedaily", t("Twice daily")],
  ["daily", t("Daily")],
  ["weekly", t("Weekly")],
]);

function assertSettings(settings) {
  const schedule = settings?.purgeSchedule;
  if (!settings || typeof settings.enabled !== "boolean" || typeof settings.canConfigure !== "boolean" ||
      typeof settings.canPurge !== "boolean" || !inRange(settings.lifetimeSeconds, minLifetime, maxLifetime) ||
      !Array.isArray(settings.groups) || !settings.groups.every((id) => typeof id === "string") ||
      !Array.isArray(settings.nonPersistentGroups) || !settings.nonPersistentGroups.every((id) => typeof id === "string") ||
      (settings.provider !== null && typeof settings.provider !== "string") || !backendStatuses.includes(settings.backendStatus) ||
      typeof schedule?.enabled !== "boolean" || !purgeTimes.includes(schedule.time) || !purgeIntervals.has(schedule.interval) ||
      typeof settings.timeZone !== "string" || !settings.timeZone ||
      (settings.nextPurgeAt !== null &&
        (typeof settings.nextPurgeAt !== "string" || !Number.isFinite(Date.parse(settings.nextPurgeAt))))) {
    throw new ApiError(t("The server returned invalid object cache settings."), 0);
  }
  return settings;
}

function scheduledTime(utc, timeZone, locale) {
  const time = node("time");
  time.dateTime = utc;
  const format = { dateStyle: "medium", timeStyle: "short", timeZone };
  const date = new Date(utc);
  try {
    time.textContent = new Intl.DateTimeFormat(locale, format).format(date);
  } catch (error) {
    if (!(error instanceof RangeError)) throw error;
    time.textContent = t("{0} UTC", new Intl.DateTimeFormat(locale, { ...format, timeZone: "UTC" }).format(date));
  }
  return time;
}

function purgeScheduleEditor(locale) {
  const enabled = field("input", "scheduledPurgeEnabled", "object-schedule-enabled");
  const time = field("select", "scheduledPurgeTime", "object-schedule-time", "np-select");
  const interval = field("select", "scheduledPurgeInterval", "object-schedule-interval", "np-select");
  for (const value of purgeTimes) {
    const option = node("option", "", value);
    option.value = value;
    time.append(option);
  }
  for (const [value, label] of purgeIntervals) {
    const option = node("option", "", label);
    option.value = value;
    interval.append(option);
  }

  const enabledText = node("dd");
  const timeText = node("dd");
  const intervalText = node("dd");
  const scheduleRows = [
    summaryRow(t("Scheduled purging"), enabledText),
    summaryRow(t("First purge time"), timeText),
    summaryRow(t("Purge interval"), intervalText),
  ];
  const zone = node("dd");
  zone.id = "total-cache-object-time-zone";
  const nextRun = node("dd");
  nextRun.id = "total-cache-object-next-purge";
  nextRun.setAttribute("aria-live", "polite");
  const summary = [
    ...scheduleRows,
    summaryRow(t("Site time zone"), zone),
    summaryRow(t("Next scheduled purge"), nextRun),
  ];
  const fields = [
    switchRow(t("Enable scheduled purging"), enabled, node("p", "np-help",
      t("Scheduled purges use the site time zone and run only while object caching is enabled."))),
    settingsRow(t("First purge time"), time),
    settingsRow(t("Purge interval"), interval),
  ];

  function readDraft() {
    return { enabled: enabled.checked, time: time.value, interval: interval.value };
  }

  function apply(settings, previous) {
    const saved = settings.purgeSchedule;
    const draft = readDraft();
    enabled.checked = previous && draft.enabled !== previous.enabled ? draft.enabled : saved.enabled;
    time.value = previous && draft.time !== previous.time ? draft.time : saved.time;
    interval.value = previous && draft.interval !== previous.interval ? draft.interval : saved.interval;
    enabledText.textContent = saved.enabled ? (settings.enabled ? t("Enabled") : t("Paused")) : t("Disabled");
    timeText.textContent = saved.time;
    intervalText.textContent = purgeIntervals.get(saved.interval);
    zone.textContent = settings.timeZone;
    nextRun.replaceChildren(settings.nextPurgeAt === null
      ? t("No purge scheduled")
      : scheduledTime(settings.nextPurgeAt, settings.timeZone, locale));
  }

  function sync(objectEnabled, canConfigure) {
    enabled.disabled = !objectEnabled;
    time.disabled = interval.disabled = !objectEnabled || !enabled.checked;
    for (const row of scheduleRows) row.hidden = canConfigure;
  }

  return { enabled, fields, summary, readDraft, apply, sync };
}

export function objectCachePanel({ request, signal, numberFormat, isSettings, isObjectCache, onAccess }) {
  let settings = null;
  let pending = null;
  const hasEditor = isSettings || isObjectCache;
  const card = node("section", "np-card");
  card.id = "total-cache-object-panel";
  const heading = node("h2", "np-card__title", t("Object Cache"));
  heading.id = "total-cache-object-heading";
  card.setAttribute("aria-labelledby", heading.id);
  const head = node("div", "np-card__head");
  const enabledState = node("span");
  enabledState.id = "total-cache-object-enabled-state";
  enabledState.setAttribute("aria-live", "polite");
  head.append(heading, enabledState);
  const body = node("div", "np-card__body");
  const status = node("div");
  status.id = "total-cache-object-status";
  status.setAttribute("aria-live", "polite");
  const provider = node("dd");
  provider.id = "total-cache-object-provider";
  const backend = node("dd");
  const backendState = node("span");
  backendState.id = "total-cache-object-backend-state";
  backendState.setAttribute("aria-live", "polite");
  backend.append(backendState);
  const sharedLifetime = node("dd");
  const lifetimeRow = summaryRow(t("Maximum shared lifetime"), sharedLifetime);
  const summary = node("dl", "total-cache-summary");
  summary.append(summaryRow(t("Shared cache provider"), provider), summaryRow(t("Backend status"), backend), lifetimeRow);
  const backendNotice = node("div");
  backendNotice.id = "total-cache-object-backend-notice";
  backendNotice.setAttribute("aria-live", "polite");
  body.append(status, summary, backendNotice);

  const form = node("form", "total-cache-object-form");
  form.noValidate = true;
  const fields = node("fieldset", "np-fieldset np-settings");
  const enabled = field("input", "enabled", "object-enabled");
  fields.append(switchRow(t("Enable object cache"), enabled, node("p", "np-help",
    t("Reuse data from registered cache groups across requests."))));
  const lifetime = numberField("lifetimeSeconds", "object-lifetime", minLifetime, maxLifetime);
  const lifetimeHelp = t("Enter a whole number from 1 to 86,400 seconds.");
  const groups = node("div", "total-cache-object-groups");
  groups.id = "total-cache-object-groups";
  const schedule = isObjectCache ? purgeScheduleEditor(numberFormat.resolvedOptions().locale) : null;
  if (schedule) {
    const groupsRow = node("div", "np-settings__row");
    const groupCaption = node("div", "np-settings__label", t("Non-persistent groups"));
    groupCaption.id = "total-cache-object-groups-label";
    const groupBody = node("div", "np-settings__control");
    const groupHelp = node("p", "np-help",
      t("Selected groups reuse data within a request. Group IDs use owner/name."));
    groupHelp.id = "total-cache-object-groups-help";
    groups.setAttribute("role", "group");
    groups.setAttribute("aria-labelledby", groupCaption.id);
    groups.setAttribute("aria-describedby", groupHelp.id);
    groupBody.append(groups, groupHelp);
    groupsRow.append(groupCaption, groupBody);
    fields.append(settingsRow(t("Maximum shared lifetime (seconds)"), lifetime, node("p", "np-help", lifetimeHelp)),
      groupsRow, ...schedule.fields);
    summary.append(...schedule.summary);
  }
  const save = button(t("Save object cache settings"), true, "submit");
  save.id = "total-cache-object-save";
  const saveBar = node("div", "np-savebar");
  saveBar.append(save);
  const saveStatus = node("div");
  saveStatus.setAttribute("aria-live", "polite");
  saveStatus.id = "total-cache-object-save-status";
  form.append(fields, saveBar, saveStatus);
  const permission = node("p", "np-help", t("You do not have permission to change object cache settings."));
  if (hasEditor) body.append(form, permission);

  const settingsLink = node("a", "np-btn");
  settingsLink.id = "total-cache-object-settings-link";
  settingsLink.href = objectCacheUrl;
  settingsLink.dataset.enhanceNav = "false";
  const refresh = button(t("Refresh object cache status"));
  refresh.id = "total-cache-object-refresh";
  const purge = button(t("Purge object cache"));
  purge.id = "total-cache-object-purge";
  const purgeAll = button(t("Purge all caches"));
  purgeAll.id = "total-cache-all-purge";
  const purgeStatus = node("div");
  purgeStatus.id = "total-cache-object-purge-status";
  purgeStatus.setAttribute("aria-live", "polite");
  const footer = node("div", "np-card__foot total-cache-object-actions");
  footer.append(settingsLink, refresh, purge, purgeAll, purgeStatus);
  card.append(head, body, footer);

  const backendLabels = {
    available: t("Available"),
    unavailable: t("Unavailable"),
    unconfigured: t("Not configured"),
  };
  const unconfigured = t("Configure a shared object cache provider in the deployment to enable shared caching.");
  const fallback = t("NetPress loads data from its source when shared storage is unavailable.");
  const purgeUnavailable = t("Shared cache purging may fail until storage is available.");
  const objectDisabled = t("Enable and save object caching to purge the shared object cache.");

  function syncControls() {
    const canConfigure = settings?.canConfigure === true;
    const canPurge = settings?.canPurge === true;
    const busy = pending !== null;
    const needsProvider = !settings?.provider && !settings?.enabled;
    enabledState.hidden = settings === null;
    summary.hidden = settings === null;
    lifetimeRow.hidden = isObjectCache && canConfigure;
    form.hidden = !canConfigure;
    permission.hidden = settings === null || canConfigure;
    settingsLink.hidden = isObjectCache || settings === null;
    settingsLink.textContent = canConfigure ? t("Object cache settings") : t("View object cache");
    refresh.disabled = busy;
    fields.disabled = pending === "save";
    enabled.disabled = needsProvider;
    schedule?.sync(enabled.checked, canConfigure);
    save.disabled = busy || (isSettings && needsProvider);
    purge.hidden = purgeAll.hidden = isSettings || !canPurge;
    purge.disabled = busy || !settings?.enabled;
    purgeAll.disabled = busy;
    form.setAttribute("aria-busy", String(pending === "save"));
    card.setAttribute("aria-busy", String(pending === "refresh"));
    footer.setAttribute("aria-busy", String(pending === "purge" || pending === "purge-all"));
    save.textContent = pending === "save" ? t("Saving…") : t("Save object cache settings");
    refresh.textContent = pending === "refresh" ? t("Refreshing…") : t("Refresh object cache status");
    purge.textContent = pending === "purge" ? t("Purging…") : t("Purge object cache");
    purgeAll.textContent = pending === "purge-all" ? t("Purging…") : t("Purge all caches");
    onAccess(canConfigure);
  }

  function selectedGroups() {
    return [...groups.querySelectorAll("input:checked")].map((control) => control.value);
  }

  function renderGroups(selected) {
    const registered = new Set(settings.groups);
    const ids = [...new Set([...registered, ...settings.nonPersistentGroups, ...selected])].sort();
    if (!ids.length) {
      groups.replaceChildren(node("p", "np-help", t("No shared object cache groups are registered.")));
      return;
    }
    const checked = new Set(selected);
    groups.replaceChildren(...ids.map((id, index) => {
      const label = node("label", "np-check total-cache-object-group");
      const control = node("input");
      control.type = "checkbox";
      control.name = "nonPersistentGroups";
      control.value = id;
      control.checked = checked.has(id);
      const caption = node("span", "np-check__text");
      const name = node("code", "", id);
      name.id = `${groups.id}-${index}-name`;
      control.setAttribute("aria-labelledby", name.id);
      caption.append(name);
      if (!registered.has(id)) {
        const unavailable = node("span", "np-check__help", t("Not currently registered"));
        unavailable.id = `${groups.id}-${index}-status`;
        control.setAttribute("aria-describedby", unavailable.id);
        caption.append(unavailable);
      }
      label.append(control, caption);
      return label;
    }));
  }

  function applySettings(next, preserveDraft = false) {
    const draftEnabled = preserveDraft && settings && enabled.checked !== settings.enabled
      ? enabled.checked : next.enabled;
    const draftLifetime = preserveDraft && settings && lifetime.valueAsNumber !== settings.lifetimeSeconds
      ? lifetime.value : String(next.lifetimeSeconds);
    const checked = selectedGroups();
    const groupsChanged = settings && (checked.length !== settings.nonPersistentGroups.length ||
      !checked.every((id) => settings.nonPersistentGroups.includes(id)));
    const draftGroups = preserveDraft && groupsChanged ? checked : next.nonPersistentGroups;
    const previousSchedule = preserveDraft ? settings?.purgeSchedule : undefined;
    settings = next;
    enabled.checked = draftEnabled;
    if (schedule) {
      lifetime.value = draftLifetime;
      renderGroups(draftGroups);
      schedule.apply(next, previousSchedule);
    }
    enabledState.className = settings.enabled ? "np-badge np-badge--success" : "np-badge";
    enabledState.textContent = settings.enabled ? t("Enabled") : t("Disabled");
    provider.replaceChildren(settings.provider
      ? node("code", "", settings.provider)
      : document.createTextNode(t("Not configured")));
    backendState.className = settings.backendStatus === "available" ? "np-badge np-badge--success" : "np-badge np-badge--warning";
    backendState.textContent = backendLabels[settings.backendStatus];
    sharedLifetime.textContent = duration(settings.lifetimeSeconds, numberFormat);
    backendNotice.replaceChildren();
    if (settings.backendStatus === "unconfigured") {
      feedback(backendNotice, unconfigured, "info", settings.enabled ? fallback : undefined);
    } else if (settings.backendStatus === "unavailable") {
      feedback(backendNotice, fallback, "warning", settings.enabled ? purgeUnavailable : undefined);
    } else if (!settings.enabled && settings.canPurge && !isSettings) {
      feedback(backendNotice, objectDisabled, "info");
    }
  }

  async function load(refreshing = false) {
    if (pending || signal.aborted) return;
    pending = "refresh";
    syncControls();
    if (!settings) feedback(status, t("Loading object cache settings…"), "info");
    try {
      const next = assertSettings(await request("/object-cache"));
      if (signal.aborted) return;
      applySettings(next, refreshing);
      if (refreshing) feedback(status, t("Object cache status refreshed."), "success");
      else status.replaceChildren();
    } catch (error) {
      if (signal.aborted) return;
      failure(status, t("The object cache settings could not be loaded."), error);
    } finally {
      if (!signal.aborted) {
        pending = null;
        syncControls();
      }
    }
  }

  if (schedule) {
    const syncSchedule = () => schedule.sync(enabled.checked, settings.canConfigure);
    enabled.addEventListener("change", syncSchedule, { signal });
    schedule.enabled.addEventListener("change", syncSchedule, { signal });
  }

  if (hasEditor) {
    lifetime.addEventListener("input", () => lifetime.removeAttribute("aria-invalid"), { signal });
    form.addEventListener("submit", async (event) => {
      event.preventDefault();
      if (pending || !settings?.canConfigure) return;
      const draft = { enabled: enabled.checked };
      if (schedule) {
        const seconds = lifetime.valueAsNumber;
        if (!inRange(seconds, minLifetime, maxLifetime)) {
          lifetime.setAttribute("aria-invalid", "true");
          feedback(saveStatus, lifetimeHelp, "danger");
          lifetime.focus();
          return;
        }
        draft.lifetimeSeconds = seconds;
        draft.nonPersistentGroups = selectedGroups();
        draft.purgeSchedule = schedule.readDraft();
      }
      if (draft.enabled && !settings.provider) {
        feedback(saveStatus, unconfigured, "danger");
        return;
      }
      saveStatus.replaceChildren();
      pending = "save";
      syncControls();
      try {
        const saved = assertSettings(await request("/object-cache", "PUT", draft));
        if (signal.aborted) return;
        applySettings(saved);
        feedback(saveStatus, t("Object cache settings saved."), "success");
      } catch (error) {
        if (signal.aborted) return;
        const detail = error.status === 409 ? unconfigured : error.status === 503 ? fallback : undefined;
        failure(saveStatus, t("The object cache settings could not be saved."), error, undefined, detail);
      } finally {
        if (!signal.aborted) {
          pending = null;
          syncControls();
        }
      }
    }, { signal });
  }

  async function purgeCaches(all) {
    if (pending || !settings?.canPurge || (!all && !settings.enabled)) return;
    purgeStatus.replaceChildren();
    pending = all ? "purge-all" : "purge";
    syncControls();
    try {
      await request(all ? "/purge/all" : "/purge/object", "POST");
      if (signal.aborted) return;
      feedback(purgeStatus, all ? t("All caches for this site were purged.")
        : t("The shared object cache for this site was purged."), "success");
    } catch (error) {
      if (signal.aborted) return;
      let detail;
      if (error.status === 409) detail = t("Object caching is disabled. Refresh the status to check the current settings.");
      if (error.status === 503) detail = all
        ? t("The shared cache could not be fully purged. The page cache was retained. Use Purge page cache on the dashboard to clear it separately.")
        : t("The shared backend could not complete the purge. NetPress loads data from its source when shared storage is unavailable.");
      failure(purgeStatus, all ? t("The site caches could not be purged.")
        : t("The object cache could not be purged."), error, undefined, detail);
    } finally {
      if (!signal.aborted) {
        pending = null;
        syncControls();
      }
    }
  }

  refresh.addEventListener("click", () => void load(true), { signal });
  purge.addEventListener("click", () => void purgeCaches(false), { signal });
  purgeAll.addEventListener("click", () => void purgeCaches(true), { signal });
  void load();
  return card;
}
