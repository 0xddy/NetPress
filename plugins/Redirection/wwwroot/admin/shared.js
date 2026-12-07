import { createLocalizer, readApiError, isAbortError } from "@netpress/editor-sdk";
import { translateServerMessage } from "./server-messages.js";

const localizer = createLocalizer("netpress.redirection");
export const t = (message, ...args) => localizer.sprintf(localizer.__(message), ...args);
export const serverMessage = (message) => translateServerMessage(message, t);
let nextId = 0;

/** 所有远程内容都以文本节点写入；模块不修改挂载点之外的 DOM。 */
export function node(tag, attrs = {}, ...children) {
  const element = document.createElement(tag);
  for (const [key, value] of Object.entries(attrs)) {
    if (value === undefined || value === null) continue;
    if (key === "class") element.className = value;
    else if (key.startsWith("on")) element.addEventListener(key.slice(2).toLowerCase(), value);
    else if (key === "list") element.setAttribute(key, String(value));
    else if (key in element && !key.startsWith("aria-") && !key.startsWith("data-")) element[key] = value;
    else element.setAttribute(key, String(value));
  }
  for (const child of children.flat(Infinity)) {
    if (child !== null && child !== undefined && child !== false) element.append(child instanceof Node ? child : String(child));
  }
  return element;
}

export const row = (...children) => node("div", { class: "rd-row" }, children);
export const stack = (...children) => node("div", { class: "rd-stack" }, children);
export const help = (text) => node("p", { class: "np-help" }, text);
export const heading = (text) => node("h2", { class: "np-settings__title" }, text);
export function button(text, onClick, variant = "", attrs = {}) {
  return node("button", { type: "button", class: `np-btn${variant ? ` np-btn--${variant}` : ""}`, onClick, ...attrs }, text);
}
export function input(name, value = "", attrs = {}) {
  return node("input", { type: "text", class: "np-input", id: `rd-field-${++nextId}`, name, value, ...attrs });
}
export function textarea(name, value = "", attrs = {}) {
  return node("textarea", { class: "np-textarea", id: `rd-field-${++nextId}`, name, value, rows: 4, ...attrs });
}
export function select(name, value, options, attrs = {}) {
  const element = node("select", { class: "np-select", id: `rd-field-${++nextId}`, name, ...attrs },
    options.map(([id, label]) => node("option", { value: String(id) }, label)));
  element.value = String(value ?? "");
  return element;
}
export function check(name, label, checked = false, attrs = {}) {
  const control = input(name, "true", { type: "checkbox", class: "", checked, ...attrs });
  const wrapper = node("label", { class: "np-check" }, control, node("span", { class: "np-check__text" }, label));
  return wrapper;
}
export function field(label, control, description = "") {
  const labelFor = control.id || control.querySelector("input,select,textarea")?.id;
  const wrap = node("div", { class: "np-field rd-field" }, node("label", { class: "np-label", htmlFor: labelFor }, label), control);
  if (description) {
    const descriptionId = `rd-help-${++nextId}`;
    wrap.append(node("span", { class: "np-help", id: descriptionId }, description));
    const element = control.matches("input,select,textarea") ? control : control.querySelector("input,select,textarea");
    element?.setAttribute("aria-describedby", descriptionId);
  }
  return wrap;
}
export function setting(label, control, description = "") {
  const labelFor = control.id || control.querySelector("input,select,textarea")?.id;
  return node("div", { class: "np-settings__row" },
    node("label", { class: "np-settings__label", htmlFor: labelFor }, label),
    node("div", { class: "np-settings__control" }, control, description ? help(description) : null));
}
export function card(title, ...children) {
  return node("section", { class: "np-card" },
    node("div", { class: "np-card__head" }, node("h2", { class: "np-card__title" }, title)),
    node("div", { class: "np-card__body rd-stack" }, children));
}
export function notice(message, tone = "info") {
  return node("div", { class: `np-inline-alert np-inline-alert--${tone}`, role: tone === "danger" ? "alert" : "status" }, node("span", {}, message));
}
export function statusHost() { return node("div", { class: "rd-status", "aria-live": "polite" }); }
export const lines = (value) => String(value).split(/\r?\n/).map((part) => part.trim()).filter(Boolean);
export const value = (form, name) => form.elements.namedItem(name)?.value ?? "";
export const checked = (form, name) => Boolean(form.elements.namedItem(name)?.checked);
export const number = (form, name) => Number(value(form, name));
export function queryString(query) {
  const params = new URLSearchParams();
  for (const [key, item] of Object.entries(query)) if (item !== "" && item !== null && item !== undefined) params.set(key, String(item));
  return params.toString();
}
/** 查询串可以留空；JSON 写请求中的可空数字、布尔和日期必须使用实际类型。 */
export function queryBody(query) {
  const body = { ...query };
  for (const key of ["groupId", "ruleId", "code", "module"]) body[key] = body[key] === "" || body[key] == null ? null : Number(body[key]);
  for (const key of ["enabled", "regex"]) body[key] = body[key] === "" || body[key] == null ? null : body[key] === true || body[key] === "true";
  body.searchExact = body.searchExact === true || body.searchExact === "true";
  for (const key of ["from", "to"]) body[key] = body[key] || null;
  return body;
}
export function groupOptions(app, all = false) {
  return [...(all ? [["", t("All groups")]] : []), ...app.data.groups.map((group) => [group.id,
    t("{0} ({1})", group.name, moduleOptions().find(([id]) => id === group.module)?.[1] || String(group.module))])];
}
export const queryOptions = () => [["exactorder", t("Exact match in the same order")], ["exact", t("Exact match in any order")], ["ignore", t("Ignore extra query parameters")], ["pass", t("Ignore and pass extra parameters to the target")]];
export const moduleOptions = () => [[1, t("NetPress")], [2, t("Apache")], [3, t("Nginx")]];
export const formatOptions = () => [["json", t("JSON (complete data)")], ["csv", t("CSV")], ["apache", t("Apache .htaccess")], ["nginx", t("Nginx")], ["redirects", t("_redirects")]];
export const sectionOptions = () => [["redirects", t("Redirects")], ["logs", t("Redirect logs")], ["errors_404", t("404 logs")], ["groups", t("Groups")], ["settings", t("Settings")]];
export function availableSections(app) {
  return sectionOptions().filter(([name]) => !["logs", "errors_404"].includes(name) || app.can("logs")).filter(([name]) => name !== "settings" || app.can("settings"));
}
export function dateText(value, locale) {
  if (!value) return t("Never");
  const date = new Date(/(?:Z|[+-]\d\d:\d\d)$/.test(value) ? value : `${value}Z`);
  return Number.isNaN(date.getTime()) ? String(value) : date.toLocaleString(locale);
}

/** 同时保留协议错误、字段错误与跟踪编号，失败不会重建或清空表单。 */
export function showError(host, error, retry, form) {
  if (isAbortError(error)) return;
  const content = stack(node("strong", {}, t("The request could not be completed.")), node("span", {}, error.message ? serverMessage(error.message) : t("Check your connection and try again.")));
  const fields = error.fieldErrors || (!Array.isArray(error.errors) ? error.errors : null);
  if (Array.isArray(error.errors)) content.append(node("ul", {}, error.errors.map((message) => node("li", {}, serverMessage(message)))));
  if (fields) {
    const items = node("ul");
    for (const [name, messages] of Object.entries(fields)) {
      const control = form && Array.from(form.elements).find((element) => element.name?.toLowerCase() === name.toLowerCase());
      const id = `rd-error-${++nextId}`;
      const label = control?.closest(".np-field")?.querySelector(".np-label")?.textContent || control?.closest(".np-settings__row")?.querySelector(".np-settings__label")?.textContent || name;
      items.append(node("li", { id }, `${label}: ${messages.map(serverMessage).join(" ")}`));
      if (control) {
        control.setAttribute("aria-invalid", "true");
        control.dataset.rdError = id;
        control.setAttribute("aria-describedby", [control.getAttribute("aria-describedby"), id].filter(Boolean).join(" "));
      }
    }
    content.append(items);
  }
  if (error.code) content.append(help(t("Error code: {0}", error.code)));
  if (error.traceId) content.append(help(t("Reference: {0}", error.traceId)));
  if (error.status === 409) content.append(help(t("This record changed elsewhere. Your input is preserved. Copy it before reopening the latest record.")));
  if (error.retryAfterSeconds) content.append(help(t("Wait {0} seconds before trying again.", error.retryAfterSeconds)));
  if (retry) content.append(button(t("Retry"), retry));
  const alert = node("div", { class: "np-inline-alert np-inline-alert--danger", role: "alert", tabIndex: -1 }, content);
  host.replaceChildren(alert);
  alert.focus({ preventScroll: true });
}
export function clearErrors(form, host) {
  host.replaceChildren();
  for (const control of form.querySelectorAll("[data-rd-error]")) {
    const ids = (control.getAttribute("aria-describedby") || "").split(" ").filter((id) => id !== control.dataset.rdError);
    if (ids.length) control.setAttribute("aria-describedby", ids.join(" ")); else control.removeAttribute("aria-describedby");
    control.removeAttribute("aria-invalid");
    delete control.dataset.rdError;
  }
}
export function bindForm(app, form, host, action, options = {}) {
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (form.dataset.busy || (options.canSubmit && !options.canSubmit()) || !form.reportValidity()) return;
    clearErrors(form, host);
    form.dataset.busy = "true";
    form.setAttribute("aria-busy", "true");
    const submits = [...form.querySelectorAll('[type="submit"]')];
    submits.forEach((item) => { item.disabled = true; });
    try { await action(); }
    catch (error) { if (!app.disposed) showError(host, error, () => form.requestSubmit(), form); }
    finally {
      delete form.dataset.busy;
      form.removeAttribute("aria-busy");
      submits.forEach((item) => { item.disabled = options.canSubmit ? !options.canSubmit() : false; });
    }
  });
}

/** 原生对话框负责焦点陷阱与 Escape，关闭后移除并恢复原按钮焦点。 */
export function dialog(app, title, content, options = {}) {
  const previous = document.activeElement;
  const element = node("dialog", { class: "rd-dialog", "aria-labelledby": `rd-dialog-${++nextId}` });
  const close = () => { if (element.open) element.close(); };
  if (app.disposed || app.signal?.aborted) {
    return { element, close };
  }
  const onAbort = () => { close(); };
  app.signal?.addEventListener("abort", onAbort, { once: true });
  element.append(node("div", { class: "rd-dialog__head" }, node("h2", { id: element.getAttribute("aria-labelledby") }, title), button(t("Close"), close, "ghost")), content);
  element.addEventListener("close", () => {
    app.signal?.removeEventListener("abort", onAbort);
    element.remove();
    if (!app.disposed && previous?.isConnected) previous.focus();
    options.onClose?.();
  }, { once: true });
  app.el.append(element);
  element.showModal();
  return { element, close };
}
export function confirm(app, title, description, action, label = t("Confirm")) {
  const host = statusHost();
  const form = node("form", { class: "rd-stack" }, node("p", {}, description), host);
  let panel;
  form.append(row(button(label, undefined, "primary", { type: "submit" }), button(t("Cancel"), () => panel.close())));
  panel = dialog(app, title, form);
  bindForm(app, form, host, async () => { await action(); panel.close(); });
}

export async function copyText(app, text, host) {
  try {
    if (!navigator.clipboard?.writeText) throw new Error(t("Select the text below and copy it with your keyboard."));
    await navigator.clipboard.writeText(text);
    if (!app.disposed) host.replaceChildren(notice(t("Copied to the clipboard."), "success"));
  } catch (error) { if (!app.disposed) showError(host, error); }
}
export function download(app, blob, filename) {
  const url = URL.createObjectURL(blob);
  app.urls.add(url);
  const link = node("a", { href: url, download: filename, hidden: true });
  app.el.append(link); link.click(); link.remove();
  app.defer(() => { URL.revokeObjectURL(url); app.urls.delete(url); }, 1000);
}

export function createApp(el, ctx) {
  const abort = new AbortController();
  const timers = new Set();
  const app = {
    el, ctx, signal: abort.signal, disposed: false, data: null, urls: new Set(),
    can: (capability) => ctx.user.capabilities.includes(`redirection:${capability}`),
    defer(callback, delay) { const id = setTimeout(() => { timers.delete(id); if (!app.disposed) callback(); }, delay); timers.add(id); return id; },
    cancelTimer(id) { clearTimeout(id); timers.delete(id); },
    async request(path, { method = "GET", body, signal, raw = false } = {}) {
      const headers = { Accept: raw ? "*/*" : "application/json" };
      if (body !== undefined) headers["Content-Type"] = "application/json";
      if (method !== "GET") {
        if (!ctx.csrf?.token || !ctx.csrf.header) throw new Error(t("The security token is missing. Reload the page and try again."));
        headers[ctx.csrf.header] = ctx.csrf.token;
      }
      const combined = signal ? AbortSignal.any([abort.signal, signal]) : abort.signal;
      const response = await fetch(`/api/netpress.redirection/v1${path}`, {
        method, headers, body: body === undefined ? undefined : JSON.stringify(body), credentials: "same-origin", cache: "no-store", signal: combined,
      });
      if (!response.ok) throw await readApiError(response, t("The server could not complete this request."));
      return raw ? response : response.status === 204 ? null : response.json();
    },
    async refreshGroups() {
      const result = await this.request("/bootstrap");
      if (!this.disposed) this.data.groups = result.groups;
    },
    dispose() {
      app.disposed = true; abort.abort(); timers.forEach(clearTimeout); timers.clear();
      app.urls.forEach((url) => URL.revokeObjectURL(url)); app.urls.clear();
      el.replaceChildren(); el.classList.remove("rd-admin");
    },
  };
  return app;
}

/** 自动补全只查询公开已发布内容；旧请求会取消，卸载后不再更新。 */
export function suggestions(app, control) {
  if (!app.can("view")) return control;
  const list = node("datalist", { id: `rd-suggest-${++nextId}` });
  control.setAttribute("list", list.id);
  const host = statusHost();
  const wrapper = node("div", { class: "rd-suggest" }, control, list, host);
  let timer; let pending; let revision = 0;
  const load = async () => {
    if (!wrapper.isConnected || app.disposed) return;
    const current = ++revision;
    pending?.abort();
    pending = new AbortController();
    if (!control.value.trim()) { list.replaceChildren(); host.replaceChildren(); return; }
    try {
      const items = await app.request(`/suggest?search=${encodeURIComponent(control.value)}`, { signal: pending.signal });
      if (!app.disposed && current === revision && wrapper.isConnected) {
        list.replaceChildren(...items.map((item) => node("option", { value: item.url }, item.title)));
        host.replaceChildren();
      }
    } catch (error) { if (!app.disposed && current === revision && wrapper.isConnected) showError(host, error, load); }
  };
  control.addEventListener("input", () => { app.cancelTimer(timer); pending?.abort(); timer = app.defer(load, 250); });
  return wrapper;
}
