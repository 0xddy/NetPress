import { ApiError } from "@netpress/editor-sdk";
import {
  button, failure, feedback, field, inRange, maxLifetime, minLifetime,
  isExclusion, maxExclusionCount, node, numberField, settingsRow, switchRow, t,
} from "./shared.js";

const maxGroups = 32;
const maxPatterns = 32;
const maxPatternLength = 256;
const maxNameLength = 64;
const namesPattern = /^[a-z0-9][a-z0-9_-]{0,63}$/i;
const fragmentGroupPattern = /^[a-z0-9._-]{1,64}$/;
const storageLabels = new Map([
  ["memory", t("In-process memory")],
  ["disk", t("Disk")],
  ["redis", t("Redis")],
  ["memcached", t("Memcached")],
]);
const sources = new Map([
  ["user-agent", t("User agent")],
  ["referer", t("Referrer")],
  ["cookie", t("Cookie")],
]);
const cacheOptions = [
  ["databaseEnabled", "read-database", t("Cache public database reads")],
  ["restEnabled", "read-rest", t("Cache public REST responses")],
  ["fragmentEnabled", "read-fragment", t("Cache public template fragments")],
];

function assertSettings(settings) {
  if (!settings || typeof settings.canConfigure !== "boolean" || typeof settings.canPurge !== "boolean" ||
      !cacheOptions.every(([key]) => typeof settings[key] === "boolean") ||
      !inRange(settings.lifetimeSeconds, minLifetime, maxLifetime) ||
      (settings.excludedQueryPaths !== undefined && (!Array.isArray(settings.excludedQueryPaths) ||
        !settings.excludedQueryPaths.every((path) => typeof path === "string"))) ||
      !storageLabels.has(settings.storage) || !Array.isArray(settings.availableStorage) ||
      !settings.availableStorage.every((key) => storageLabels.has(key)) || !Array.isArray(settings.groups) ||
      !settings.groups.every((group) => group && typeof group.name === "string" && sources.has(group.source) &&
        typeof group.enabled === "boolean" && typeof group.cache === "boolean" &&
        Array.isArray(group.patterns) && group.patterns.every((pattern) => typeof pattern === "string"))) {
    throw new ApiError(t("The server returned invalid read cache settings."), 0);
  }
  return settings;
}

function panel(title) {
  const card = node("section", "np-card");
  const head = node("div", "np-card__head");
  const body = node("div", "np-card__body");
  head.append(node("h2", "np-card__title", title));
  card.append(head, body);
  return { card, body };
}

export function readCachePanel({ request, signal, onAccess }) {
  const cache = panel(t("Read caching"));
  const requestGroups = panel(t("Request groups"));
  const form = node("form", "total-cache-panels");
  form.noValidate = true;
  const host = node("div", "total-cache-panels");
  const loadStatus = node("div");
  loadStatus.setAttribute("aria-live", "polite");
  const status = node("div");
  status.setAttribute("aria-live", "polite");
  const readOnly = node("p", "np-help", t("You do not have permission to change read cache or request group settings."));
  readOnly.hidden = true;
  const cacheFields = node("fieldset", "np-fieldset np-settings");
  const groupFields = node("fieldset", "np-fieldset total-cache-group-fields");
  const enabled = cacheOptions.map(([key, id, label]) => {
    const control = field("input", key, id);
    cacheFields.append(switchRow(label, control));
    return [key, control];
  });
  const storage = field("select", "storage", "read-storage", "np-select");
  const lifetime = numberField("lifetimeSeconds", "read-lifetime", minLifetime, maxLifetime);
  const lifetimeHelp = t("Enter a whole number from 1 to 86,400 seconds.");
  const exclusions = field("textarea", "excludedQueryPaths", "read-excluded-paths", "np-textarea");
  exclusions.rows = 4;
  exclusions.spellcheck = false;
  cacheFields.append(settingsRow(t("Storage"), storage),
    settingsRow(t("Cache lifetime (seconds)"), lifetime, node("p", "np-help", lifetimeHelp)),
    settingsRow(t("Excluded query paths"), exclusions, node("p", "np-help",
      t("Enter one site path per line, up to 64 rules. Use /exact for one path or /path/* for a directory and its descendants."))));
  cache.body.append(cacheFields, readOnly);

  const list = node("div", "total-cache-request-groups");
  const empty = node("p", "np-help", t("No request groups have been added."));
  const add = button(t("Add group"));
  const save = button(t("Save read cache and groups"), true, "submit");
  const saveBar = node("div", "np-savebar");
  groupFields.append(node("p", "np-help", t("For each source, the first enabled group that matches the request takes priority.")), empty, list, add);
  saveBar.append(save);
  requestGroups.body.append(groupFields, saveBar, status);
  form.append(cache.card, requestGroups.card);
  const fragment = panel(t("Purge fragment group"));
  const purgeForm = node("form");
  const purgeFields = node("fieldset", "np-fieldset np-settings");
  const fragmentGroup = field("input", "fragmentGroup", "fragment-purge-group", "np-input");
  fragmentGroup.maxLength = maxNameLength;
  const purgeHelp = t("Use 1 to 64 lowercase letters, digits, dots, hyphens, or underscores. Use default for fragments without a named group.");
  purgeFields.append(settingsRow(t("Group name"), fragmentGroup, node("p", "np-help", purgeHelp)));
  const purge = button(t("Purge group"), false, "submit");
  const purgeBar = node("div", "np-savebar");
  const purgeState = node("p", "np-help", t("Enable and save fragment caching to purge a group."));
  const purgeStatus = node("div");
  purgeStatus.setAttribute("aria-live", "polite");
  purgeBar.append(purge);
  purgeForm.append(purgeFields, purgeBar, purgeState, purgeStatus);
  fragment.body.append(purgeForm);
  host.append(loadStatus, form, fragment.card);
  form.hidden = true;
  fragment.card.hidden = true;

  let settings;
  let pending = false;
  let purging = false;
  let nextId = 0;
  const editors = [];

  function sync() {
    const editable = settings.canConfigure && !pending && !purging;
    readOnly.hidden = settings.canConfigure;
    saveBar.hidden = !settings.canConfigure;
    cacheFields.disabled = groupFields.disabled = !editable;
    save.disabled = !editable;
    save.textContent = pending ? t("Saving…") : t("Save read cache and groups");
    form.setAttribute("aria-busy", String(pending));
    empty.hidden = editors.length > 0;
    add.disabled = editors.length >= maxGroups;
    for (const [index, editor] of editors.entries()) {
      editor.up.disabled = index === 0;
      editor.down.disabled = index === editors.length - 1;
    }
    fragment.card.hidden = !settings.canPurge;
    purgeFields.disabled = purge.disabled = pending || purging || !settings.fragmentEnabled;
    purgeState.hidden = settings.fragmentEnabled;
    purge.textContent = purging ? t("Purging…") : t("Purge group");
    purgeForm.setAttribute("aria-busy", String(purging));
  }

  function makeEditor(value) {
    const id = ++nextId;
    const section = node("section", "total-cache-request-group");
    const heading = node("h3", "", value.name || t("New group"));
    heading.id = `total-cache-group-heading-${id}`;
    section.setAttribute("aria-labelledby", heading.id);
    const fields = node("div", "np-settings");
    const name = field("input", "groupName", `group-name-${id}`, "np-input");
    name.maxLength = maxNameLength;
    name.value = value.name;
    const source = field("select", "groupSource", `group-source-${id}`, "np-select");
    for (const [key, label] of sources) {
      const option = node("option", "", label);
      option.value = key;
      source.append(option);
    }
    source.value = value.source;
    const patterns = field("textarea", "groupPatterns", `group-patterns-${id}`, "np-textarea");
    patterns.rows = 3;
    patterns.spellcheck = false;
    patterns.value = value.patterns.join("\n");
    const patternHelp = node("p", "np-help");
    const active = field("input", "groupEnabled", `group-enabled-${id}`);
    active.checked = value.enabled;
    const allow = field("input", "groupCache", `group-cache-${id}`);
    allow.checked = value.cache;
    fields.append(settingsRow(t("Group name"), name),
      settingsRow(t("Request source"), source),
      settingsRow(t("Match patterns"), patterns, patternHelp),
      switchRow(t("Enable group"), active),
      switchRow(t("Cache matching requests"), allow));
    const actions = node("div", "total-cache-group-actions");
    const up = button(t("Move up"));
    const down = button(t("Move down"));
    const remove = button(t("Remove group"));
    actions.append(up, down, remove);
    section.append(heading, fields, actions);

    function syncPatternHelp() {
      patternHelp.textContent = source.value === "cookie"
        ? t("Enter one cookie name or name=value pattern per line. Names are literal. Values may be regular expressions.")
        : t("Enter one case-insensitive regular expression per line.");
    }

    const editor = {
      section, name, patterns, up, down,
      read: () => ({
        name: name.value.trim(), source: source.value,
        patterns: patterns.value.split("\n").map((pattern) => pattern.trim()).filter(Boolean),
        enabled: active.checked, cache: allow.checked,
      }),
    };
    function move(delta) {
      const position = editors.indexOf(editor);
      const target = position + delta;
      if (target < 0 || target >= editors.length) return;
      [editors[position], editors[target]] = [editors[target], editors[position]];
      const next = editors[target + 1]?.section ?? null;
      list.insertBefore(section, next);
      sync();
      (delta < 0 && !up.disabled ? up : !down.disabled ? down : name).focus();
    }

    name.addEventListener("input", () => {
      heading.textContent = name.value.trim() || t("New group");
      name.removeAttribute("aria-invalid");
    }, { signal });
    patterns.addEventListener("input", () => patterns.removeAttribute("aria-invalid"), { signal });
    source.addEventListener("change", syncPatternHelp, { signal });
    up.addEventListener("click", () => move(-1), { signal });
    down.addEventListener("click", () => move(1), { signal });
    remove.addEventListener("click", () => {
      const index = editors.indexOf(editor);
      editors.splice(index, 1);
      section.remove();
      sync();
      (editors[index]?.name ?? editors[index - 1]?.name ?? add).focus();
    }, { signal });
    syncPatternHelp();
    return editor;
  }

  function apply(value) {
    settings = assertSettings(value);
    onAccess(settings.canConfigure);
    for (const [key, control] of enabled) control.checked = settings[key];
    lifetime.value = String(settings.lifetimeSeconds);
    exclusions.value = (settings.excludedQueryPaths ?? []).join("\n");
    storage.replaceChildren(...Array.from(storageLabels, ([key, label]) => {
      const available = settings.availableStorage.includes(key);
      const option = node("option", "", available ? label : t("{0} (unavailable)", label));
      option.value = key;
      option.disabled = !available;
      return option;
    }));
    storage.value = settings.storage;
    editors.splice(0, editors.length, ...settings.groups.map(makeEditor));
    list.replaceChildren(...editors.map((editor) => editor.section));
    form.hidden = false;
    sync();
  }

  function invalid(control, explanation) {
    control.setAttribute("aria-invalid", "true");
    feedback(status, explanation, "danger");
    control.focus();
  }

  add.addEventListener("click", () => {
    const editor = makeEditor({ name: "", source: "user-agent", patterns: [], enabled: true, cache: true });
    editors.push(editor);
    list.append(editor.section);
    sync();
    editor.name.focus();
  }, { signal });
  for (const control of [lifetime, storage, exclusions, fragmentGroup]) {
    control.addEventListener("input", () => control.removeAttribute("aria-invalid"), { signal });
  }

  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (pending || purging || !settings.canConfigure) return;
    if (!settings.availableStorage.includes(storage.value)) {
      invalid(storage, t("Choose an available cache storage."));
      return;
    }
    if (!inRange(lifetime.valueAsNumber, minLifetime, maxLifetime)) {
      invalid(lifetime, lifetimeHelp);
      return;
    }
    const excludedQueryPaths = exclusions.value.split("\n").map((line) => line.trim()).filter(Boolean);
    if (excludedQueryPaths.length > maxExclusionCount || !excludedQueryPaths.every(isExclusion)) {
      invalid(exclusions, t("Use up to 64 valid site paths, each no longer than 200 characters. Only an ending /* wildcard is supported."));
      return;
    }

    const groups = editors.map((editor) => editor.read());
    const names = new Set();
    for (const [index, group] of groups.entries()) {
      const name = group.name.toLowerCase();
      if (!namesPattern.test(group.name) || names.has(name)) {
        invalid(editors[index].name, t("Use a unique group name up to 64 characters. Start with a letter or digit and use only letters, digits, hyphens, and underscores."));
        return;
      }
      if (!group.patterns.length || group.patterns.length > maxPatterns || group.patterns.some((pattern) => pattern.length > maxPatternLength)) {
        invalid(editors[index].patterns, t("Enter one to 32 patterns, with up to 256 characters per pattern."));
        return;
      }
      names.add(name);
    }

    const draft = {
      ...Object.fromEntries(enabled.map(([key, control]) => [key, control.checked])),
      lifetimeSeconds: lifetime.valueAsNumber, storage: storage.value, groups, excludedQueryPaths,
    };
    pending = true;
    sync();
    status.replaceChildren();
    try {
      const value = await request("/read-cache", "PUT", draft);
      if (signal.aborted) return;
      apply(value);
      feedback(status, t("Read cache and request group settings saved."), "success");
    } catch (error) {
      if (!signal.aborted) {
        const detail = error.status === 400 ? t("Check the storage, group names, and match patterns.") : undefined;
        failure(status, t("The read cache and request group settings could not be saved."), error, undefined, detail);
      }
    } finally {
      if (!signal.aborted) {
        pending = false;
        sync();
      }
    }
  }, { signal });

  purgeForm.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (pending || purging || !settings.canPurge || !settings.fragmentEnabled) return;
    const group = fragmentGroup.value.trim();
    if (group === "." || group === ".." || !fragmentGroupPattern.test(group)) {
      fragmentGroup.setAttribute("aria-invalid", "true");
      feedback(purgeStatus, purgeHelp, "danger");
      fragmentGroup.focus();
      return;
    }
    purging = true;
    sync();
    purgeStatus.replaceChildren();
    try {
      await request(`/read-cache/fragments/${encodeURIComponent(group)}/purge`, "POST");
      if (!signal.aborted) feedback(purgeStatus, t("The fragment group was purged."), "success");
    } catch (error) {
      if (!signal.aborted) failure(purgeStatus, t("The fragment group could not be purged."), error);
    } finally {
      if (!signal.aborted) {
        purging = false;
        sync();
      }
    }
  }, { signal });

  async function load() {
    feedback(loadStatus, t("Loading read cache settings…"), "info");
    try {
      const value = await request("/read-cache");
      if (signal.aborted) return;
      apply(value);
      loadStatus.replaceChildren();
    } catch (error) {
      if (!signal.aborted) {
        const retry = button(t("Retry"));
        retry.addEventListener("click", load, { once: true, signal });
        failure(loadStatus, t("The read cache settings could not be loaded."), error, retry);
      }
    }
  }

  void load();
  return host;
}
