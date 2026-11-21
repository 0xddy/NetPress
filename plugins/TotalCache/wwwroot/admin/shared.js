import { createLocalizer } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress.total-cache");
export const t = (message, ...args) => localizer.sprintf(localizer.__(message), ...args);
export const dashboardUrl = "/admin/total-cache";
export const settingsUrl = `${dashboardUrl}/settings`;
export const objectCacheUrl = `${dashboardUrl}/object-cache`;
export const regenerationUrl = `${dashboardUrl}/regeneration`;
export const minifyUrl = `${dashboardUrl}/minify`;
export const browserCacheUrl = `${dashboardUrl}/browser-cache`;
export const mediaDeliveryUrl = `${dashboardUrl}/media-delivery`;
export const cdnUrl = `${dashboardUrl}/cdn`;
export const minLifetime = 1;
export const maxLifetime = 86400;
export const maxExclusionCount = 64;
const maxExclusionLength = 200;

export function isSitePath(path) {
  return path.startsWith("/") && !path.includes("//") && !/[?#\\%*]|\p{Cc}/u.test(path) &&
    !path.split("/").some((part) => part === "." || part === "..");
}

export function isExclusion(rule) {
  return rule.length <= maxExclusionLength && isSitePath(rule.endsWith("/*") ? rule.slice(0, -1) : rule);
}

export function node(tag, className, text) {
  const element = document.createElement(tag);
  if (className) element.className = className;
  if (text !== undefined) element.textContent = text;
  return element;
}

const storageNames = new Map([
  ["memory", () => t("In-process memory")], ["disk", () => t("Disk")], ["redis", () => t("Redis")], ["memcached", () => t("Memcached")],
]);

export function storageLabel(key) {
  return storageNames.get(key)?.() ?? key;
}

export function setStorageOptions(select, available, selected) {
  const keys = new Set([...storageNames.keys(), ...available, selected]);
  select.replaceChildren(...Array.from(keys, (key) => {
    const label = storageLabel(key);
    const enabled = available.includes(key);
    const item = node("option", "", enabled ? label : t("{0} (unavailable)", label));
    item.value = key;
    item.disabled = !enabled;
    return item;
  }));
  select.value = selected;
}

export function tab(url, label, activeUrl) {
  const link = node("a", "np-tabs__item", label);
  link.href = url;
  link.dataset.enhanceNav = "false";
  if (url === activeUrl) link.setAttribute("aria-current", "page");
  return link;
}

export function button(label, primary = false, type = "button") {
  const control = node("button", primary ? "np-btn np-btn--primary" : "np-btn", label);
  control.type = type;
  return control;
}

export function feedback(host, message, tone, detail, action) {
  const alert = node("div", `np-inline-alert np-inline-alert--${tone}`);
  if (tone === "danger") alert.setAttribute("role", "alert");
  const content = node("div", "total-cache-feedback");
  content.append(node("div", "", message));
  if (detail) content.append(node("div", "np-help", detail));
  if (action) content.append(action);
  alert.append(content);
  host.replaceChildren(alert);
}

export function failure(host, message, error, action, explanation) {
  const denied = error.status === 401 || error.status === 403;
  const detail = explanation ?? (denied
    ? t("You do not have permission or your session has expired.")
    : error.status === 0 ? error.message : undefined);
  feedback(host, message, "danger", detail, action);
}

export function duration(value, format) {
  return value === 1 ? t("{0} second", format.format(value)) : t("{0} seconds", format.format(value));
}

export function settingsRow(label, control, description, labelled = control) {
  const row = node("div", "np-settings__row");
  const caption = node("label", "np-settings__label", label);
  caption.htmlFor = labelled.id;
  const body = node("div", "np-settings__control");
  body.append(control);
  if (description) {
    description.id = `${labelled.id}-help`;
    labelled.setAttribute("aria-describedby", description.id);
    body.append(description);
  }
  row.append(caption, body);
  return row;
}

export function summaryRow(label, value) {
  const row = node("div", "total-cache-summary__row");
  row.append(node("dt", "", label), value);
  return row;
}

export function field(tag, name, id, className) {
  const control = node(tag, className);
  control.id = `total-cache-${id}`;
  control.name = name;
  return control;
}

export function switchRow(label, control, description) {
  control.type = "checkbox";
  control.setAttribute("role", "switch");
  const wrap = node("label", "np-switch");
  const track = node("span", "np-switch__track");
  track.setAttribute("aria-hidden", "true");
  wrap.append(control, track);
  return settingsRow(label, wrap, description, control);
}

export function numberField(name, id, min, max) {
  const control = field("input", name, id, "np-input total-cache-number");
  control.type = "number";
  control.min = String(min);
  control.max = String(max);
  control.step = "1";
  control.required = true;
  return control;
}

export function inRange(value, min, max) {
  return Number.isInteger(value) && value >= min && value <= max;
}
