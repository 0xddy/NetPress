import { ApiError } from "@netpress/editor-sdk";
import { button, failure, feedback, field, inRange, node, numberField, settingsRow, switchRow, t } from "./shared.js";

const maxAge = 31536000;
const minifyFlags = ["minifyEnabled", "minifyCss", "minifyJavaScript", "minifyHtml", "minifyInlineCss", "minifyInlineJavaScript"];
const browserFlags = ["expires", "eTag", "lastModified", "gzip", "brotli"];
const groupNames = ["assets", "documents", "media"];
const modeNames = ["auto", "manual"];
const strings = (values) => Array.isArray(values) && values.every((value) => typeof value === "string");

function validateSettings(config) {
  if (!config || ![...minifyFlags, "browserEnabled", "canConfigure", "canPurge"].every((key) => typeof config[key] === "boolean") ||
      !modeNames.includes(config.minifyMode) || typeof config.storage !== "string" ||
      !["includedHandles", "excludedHandles", "availableStorage", "registeredHandles"].every((key) => strings(config[key])) ||
      !groupNames.every((name) => config[name] && inRange(config[name].maxAgeSeconds, 0, maxAge) &&
        browserFlags.every((key) => typeof config[name][key] === "boolean"))) {
    throw new ApiError(t("The server returned invalid asset delivery settings."), 0);
  }
  return config;
}

function option(value, label, disabled = false) {
  const item = node("option", "", label);
  item.value = value;
  item.disabled = disabled;
  return item;
}

function changes(values, saved) {
  return Object.fromEntries(Object.entries(values).filter(([key, value]) => {
    if (Array.isArray(value)) {
      return value.length !== saved[key].length || value.some((item, index) => item !== saved[key][index]);
    }
    return value !== saved[key];
  }));
}

function handlePicker(id, title, description) {
  const group = node("fieldset", "np-fieldset total-cache-asset-handle-picker");
  group.id = `total-cache-minify-${id}`;
  const list = node("div", "total-cache-object-groups");
  const empty = node("p", "np-help", t("No asset handles are registered."));
  group.append(node("legend", "", title), node("p", "np-help", description), list, empty);
  return {
    group,
    sync(registered, saved) {
      const selected = new Set(saved);
      const known = new Set(registered);
      const handles = [...new Set([...registered, ...saved])].sort();
      list.replaceChildren(...handles.map((handle) => {
        const checkbox = node("input");
        checkbox.type = "checkbox";
        checkbox.value = handle;
        checkbox.checked = selected.has(handle);
        const name = node("span");
        name.append(node("code", "", handle));
        if (!known.has(handle)) name.append(node("span", "np-help", t("Not currently registered")));
        const label = node("label", "np-check total-cache-object-group");
        label.append(checkbox, name);
        return label;
      }));
      empty.hidden = handles.length > 0;
    },
    values() { return [...list.querySelectorAll("input:checked")].map((input) => input.value); },
  };
}

function minifyFields(fields, signal) {
  const labels = [t("Enable minification"), t("Minify CSS"), t("Minify JavaScript"), t("Minify HTML"),
    t("Minify inline CSS"), t("Minify inline JavaScript")];
  const ids = ["enabled", "css", "javascript", "html", "inline-css", "inline-javascript"];
  const flags = minifyFlags.map((key, index) => field("input", key, `minify-${ids[index]}`));
  const mode = field("select", "minifyMode", "minify-mode", "np-select");
  mode.append(option("auto", t("Automatic")), option("manual", t("Manual")));
  const storage = field("select", "storage", "assets-storage", "np-select");
  const storageLabels = new Map([["memory", t("In-process memory")], ["disk", t("Disk")], ["redis", t("Redis")], ["memcached", t("Memcached")]]);
  const included = handlePicker("included-handles", t("Included asset handles"), t("Manual mode minifies the selected handles when the page uses them."));
  const excluded = handlePicker("excluded-handles", t("Excluded asset handles"), t("Automatic mode skips the selected handles."));
  fields.append(
    switchRow(labels[0], flags[0]),
    settingsRow(t("Minification mode"), mode),
    settingsRow(t("Storage"), storage),
    ...flags.slice(1).map((control, index) => switchRow(labels[index + 1], control)),
    included.group, excluded.group,
  );

  function syncMode() {
    included.group.hidden = mode.value !== "manual";
    excluded.group.hidden = mode.value !== "auto";
  }

  mode.addEventListener("change", syncMode, { signal });
  return {
    sync(config) {
      flags.forEach((control, index) => { control.checked = config[minifyFlags[index]]; });
      mode.value = config.minifyMode;
      storage.replaceChildren(...[...storageLabels].map(([key, label]) => {
        const available = config.availableStorage.includes(key);
        return option(key, available ? label : t("{0} (unavailable)", label), !available);
      }));
      storage.value = config.storage;
      included.sync(config.registeredHandles, config.includedHandles);
      excluded.sync(config.registeredHandles, config.excludedHandles);
      syncMode();
    },
    draft(config) {
      const values = Object.fromEntries(flags.map((control, index) => [minifyFlags[index], control.checked]));
      return changes({
        ...values,
        minifyMode: mode.value,
        includedHandles: included.values(),
        excludedHandles: excluded.values(),
        storage: storage.value,
      }, config);
    },
  };
}

function browserFields(fields, signal) {
  const enabled = field("input", "browserEnabled", "browser-enabled");
  fields.append(switchRow(t("Enable browser cache headers"), enabled,
    node("p", "np-help", t("Gzip and Brotli compression settings apply independently."))));
  const names = [t("CSS and JavaScript"), t("HTML and XML documents"), t("Media")];
  const switches = [t("Expires header"), t("ETag validation"), t("Last-Modified header"), t("Gzip compression"), t("Brotli compression")];
  const ids = ["expires", "etag", "last-modified", "gzip", "brotli"];
  const ageHelp = t("Enter a whole number from 0 to 31,536,000 seconds.");
  const groups = groupNames.map((name, index) => {
    const group = node("fieldset", "np-fieldset np-settings total-cache-browser-group");
    const age = numberField(`${name}.maxAgeSeconds`, `browser-${name}-max-age`, 0, maxAge);
    const flags = browserFlags.map((key, cursor) => field("input", `${name}.${key}`, `browser-${name}-${ids[cursor]}`));
    age.addEventListener("input", () => age.removeAttribute("aria-invalid"), { signal });
    group.append(node("legend", "", names[index]),
      settingsRow(t("Maximum age (seconds)"), age, node("p", "np-help", ageHelp)),
      ...flags.map((control, cursor) => switchRow(switches[cursor], control)));
    fields.append(group);
    return { name, age, flags };
  });

  return {
    sync(config) {
      enabled.checked = config.browserEnabled;
      for (const { name, age, flags } of groups) {
        age.value = String(config[name].maxAgeSeconds);
        age.removeAttribute("aria-invalid");
        flags.forEach((control, index) => { control.checked = config[name][browserFlags[index]]; });
      }
    },
    draft(config) {
      const invalid = groups.find(({ age }) => !inRange(age.valueAsNumber, 0, maxAge));
      if (invalid) {
        invalid.age.setAttribute("aria-invalid", "true");
        invalid.age.focus();
        throw new ApiError(ageHelp, 0);
      }

      const groupsChanged = groups.map(({ name, age, flags }) => [name, changes({
        maxAgeSeconds: age.valueAsNumber,
        ...Object.fromEntries(flags.map((control, index) => [browserFlags[index], control.checked])),
      }, config[name])]);
      return {
        ...changes({ browserEnabled: enabled.checked }, config),
        ...Object.fromEntries(groupsChanged.filter(([, group]) => Object.keys(group).length)),
      };
    },
  };
}

export function assetDeliveryPanel({ request, signal, isMinify, onAccess }) {
  const card = node("section", "np-card");
  const head = node("div", "np-card__head");
  const state = node("span", "np-badge");
  head.append(node("h2", "np-card__title", isMinify ? t("Minification settings") : t("Cache headers and compression")), state);
  const body = node("div", "np-card__body");
  const form = node("form");
  form.noValidate = true;
  const fields = node("fieldset", "np-fieldset np-settings total-cache-asset-fields");
  const controls = isMinify ? minifyFields(fields, signal) : browserFields(fields, signal);
  const save = button(t("Save settings"), true, "submit");
  save.id = isMinify ? "total-cache-minify-save" : "total-cache-browser-save";
  const saveBar = node("div", "np-savebar");
  saveBar.append(save);
  form.append(fields, saveBar);
  const permission = node("p", "np-help", t("You do not have permission to change asset delivery settings."));
  body.append(form, permission);
  const foot = node("div", "np-card__foot total-cache-preload");
  const refresh = button(t("Reload saved settings"));
  refresh.id = "total-cache-assets-refresh";
  const purge = button(t("Clear minified assets"));
  purge.id = "total-cache-assets-purge";
  const status = node("div");
  status.id = "total-cache-assets-status";
  status.setAttribute("aria-live", "polite");
  foot.append(refresh, purge, status);
  card.append(head, body, foot);
  let settings = null;
  let pending = null;

  function syncActions(action) {
    pending = action;
    card.setAttribute("aria-busy", String(action !== null));
    form.hidden = !settings?.canConfigure;
    permission.hidden = !settings || settings.canConfigure;
    fields.disabled = save.disabled = refresh.disabled = action !== null;
    purge.hidden = !isMinify || !settings?.canPurge;
    purge.disabled = action !== null;
    save.textContent = action === "save" ? t("Saving…") : t("Save settings");
    refresh.textContent = action === "load" ? t("Refreshing…") : t("Reload saved settings");
    purge.textContent = action === "purge" ? t("Purging…") : t("Clear minified assets");
  }

  function render(config) {
    settings = config;
    onAccess(config.canConfigure);
    const enabled = isMinify ? config.minifyEnabled : config.browserEnabled;
    state.textContent = isMinify ? (enabled ? t("Enabled") : t("Disabled"))
      : (enabled ? t("Headers enabled") : t("Headers disabled"));
    state.className = enabled ? "np-badge np-badge--success" : "np-badge";
    controls.sync(config);
  }

  async function load() {
    if (pending || signal.aborted) return;
    syncActions("load");
    feedback(status, t("Loading asset delivery settings…"), "info");
    try {
      const config = validateSettings(await request("/assets"));
      if (!signal.aborted) {
        render(config);
        status.replaceChildren();
      }
    } catch (error) {
      if (!signal.aborted) failure(status, t("The asset delivery settings could not be loaded."), error);
    } finally {
      if (!signal.aborted) syncActions(null);
    }
  }

  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (pending || !settings?.canConfigure) return;
    let draft;
    try {
      draft = controls.draft(settings);
    } catch (error) {
      feedback(status, error.message, "danger");
      return;
    }

    syncActions("save");
    status.replaceChildren();
    try {
      const config = validateSettings(await request("/assets", "PUT", draft));
      if (!signal.aborted) {
        render(config);
        feedback(status, t("Asset delivery settings saved."), "success");
      }
    } catch (error) {
      if (!signal.aborted) failure(status, t("The asset delivery settings could not be saved."), error);
    } finally {
      if (!signal.aborted) syncActions(null);
    }
  }, { signal });

  purge.addEventListener("click", async () => {
    if (pending || !settings?.canPurge) return;
    syncActions("purge");
    status.replaceChildren();
    try {
      await request("/assets/purge", "POST");
      if (!signal.aborted) feedback(status, t("The minified asset cache was cleared."), "success");
    } catch (error) {
      if (!signal.aborted) failure(status, t("The minified asset cache could not be cleared."), error);
    } finally {
      if (!signal.aborted) syncActions(null);
    }
  }, { signal });

  refresh.addEventListener("click", load, { signal });
  void load();
  return card;
}
