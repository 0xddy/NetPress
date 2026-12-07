import { ApiError, createLocalizer } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress.seo-tools");
export const t = (message, ...args) => localizer.sprintf(localizer.__(message), ...args);
export const base = "/admin/seo";
let nextId = 0;

export function node(tag, attrs = {}, ...children) {
  const element = document.createElement(tag);
  for (const [key, value] of Object.entries(attrs)) {
    if (value === undefined || value === null) continue;
    if (key === "class") element.className = value;
    else if (key.startsWith("on")) element.addEventListener(key.slice(2).toLowerCase(), value);
    else if (key in element && !key.startsWith("aria-") && !key.startsWith("data-")) element[key] = value;
    else element.setAttribute(key, String(value));
  }
  for (const child of children.flat(Infinity)) {
    if (child !== undefined && child !== null && child !== false) element.append(child instanceof Node ? child : String(child));
  }
  return element;
}

export const stack = (...children) => node("div", { class: "seo-stack" }, children);
export const row = (...children) => node("div", { class: "seo-row" }, children);
export const help = (message) => node("p", { class: "np-help" }, message);
export const statusHost = () => node("div", { class: "np-admin-status seo-status", "aria-live": "polite" });
export const heading = (title) => node("h2", { class: "seo-heading" }, title);
export const subheading = (title) => node("h3", { class: "seo-subheading" }, title);
export const link = (label, href, attrs = {}) => node("a", { href, "data-enhance-nav": "false", ...attrs }, label);
export const action = (label, href, primary = false) => link(label, href, { class: `np-btn${primary ? " np-btn--primary" : ""}` });
export const button = (label, onClick, attrs = {}) => node("button", { type: "button", class: "np-btn", onClick, ...attrs }, label);
export const submit = (label) => button(label, undefined, { class: "np-btn np-btn--primary", type: "submit" });
export const input = (name, value = "", attrs = {}) => node("input", { class: "np-input", id: `seo-input-${++nextId}`, name, value, ...attrs });
export const textarea = (name, value = "", attrs = {}) => node("textarea", { class: "np-textarea", id: `seo-input-${++nextId}`, name, value, rows: 3, ...attrs });

export function select(name, value, options, attrs = {}) {
  const element = node("select", { class: "np-select", id: `seo-input-${++nextId}`, name, ...attrs },
    options.map(([id, label]) => node("option", { value: String(id) }, label)));
  element.value = String(value ?? "");
  return element;
}

export function toggle(name, label, value, onChange) {
  return node("label", { class: "np-switch" },
    input(name, "true", { type: "checkbox", role: "switch", checked: Boolean(value), class: "", onChange }),
    node("span", { class: "np-switch__track", "aria-hidden": "true" }), node("span", { class: "seo-switch-label" }, label));
}

export function field(label, control, description = "") {
  const fieldId = `seo-help-${++nextId}`;
  if (description) control.setAttribute("aria-describedby", fieldId);
  return node("div", { class: "np-field" },
    node("label", { class: "np-label", htmlFor: control.id }, label), control,
    description && node("span", { class: "np-help", id: fieldId }, description));
}

export function imageUrlField(name, value, label, description) {
  const control = input(name, value, { maxLength: 2048 });
  const browse = button(t("Choose from media library"), async () => {
    const selection = await window.npui.pickMedia({ mime: "image/", title: label });
    const image = selection?.[0];
    if (!image || !control.isConnected) return;
    control.value = image.url;
    control.dispatchEvent(new Event("input", { bubbles: true }));
  });
  const root = field(label, control, description);
  if (window.npui?.pickMedia) root.append(row(browse));
  return { control, root };
}

export function card(title, ...children) {
  return node("section", { class: "np-card seo-card" },
    node("div", { class: "np-card__head" }, node("h2", { class: "np-card__title" }, title)),
    node("div", { class: "np-card__body" }, children));
}

export function notice(message, tone = "info") {
  return node("div", { class: `np-inline-alert np-inline-alert--${tone}`, role: tone === "danger" ? "alert" : "status" }, message);
}

export function showError(host, error, retry) {
  if (error.name === "AbortError") return;
  const items = Array.isArray(error.errors) ? error.errors : Object.values(error.fieldErrors ?? error.errors ?? {}).flat();
  host.replaceChildren(notice(stack(
    node("strong", {}, error.message ? t(error.message) : t("The request could not be completed.")),
    items.length ? node("ul", {}, items.map((item) => node("li", {}, t(String(item))))) : null,
    error.status === 409 ? help(t("Another session changed these settings. Your input is still here.")) : null,
    error.traceId ? help(t("Reference: {0}", error.traceId)) : null,
    retry ? row(button(t("Retry"), retry)) : null,
  ), "danger"));
}

export function bindForm(app, form, status, perform) {
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (form.hasAttribute("aria-busy")) return;
    form.setAttribute("aria-busy", "true");
    const submitter = event.submitter ?? form.querySelector('[type="submit"]');
    if (submitter) submitter.disabled = true;
    status.replaceChildren();
    try { await perform(); }
    catch (error) { if (!app.disposed) showError(status, error); }
    finally {
      form.removeAttribute("aria-busy");
      if (submitter) submitter.disabled = false;
    }
  });
}

export function safeUrl(value, local = false) {
  if (!value) return undefined;
  try {
    const url = new URL(value, location.origin);
    if (!["https:", "http:"].includes(url.protocol) || (local && url.origin !== location.origin)) return undefined;
    return url.href;
  } catch { return undefined; }
}

export function query(values) {
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(values)) if (value !== "" && value != null) params.set(key, String(value));
  return params.size ? `?${params}` : "";
}

export const lines = (value) => value.split(/\r?\n/).map((line) => line.trim()).filter(Boolean);

export function createApp(el, ctx) {
  const controller = new AbortController();
  const url = new URL(ctx.page.url, location.href);
  // 查询参数由浏览器负责往返。部分宿主的页面上下文只包含路径。
  if (url.pathname === location.pathname) url.search = location.search;
  return {
    el, ctx, url, signal: controller.signal,
    get disposed() { return controller.signal.aborted; },
    can: (suffix) => (ctx.user?.capabilities ?? []).includes(`seo-tools:${suffix}`),
    async request(path, { method = "GET", body, signal, raw = false } = {}) {
      const headers = { Accept: raw ? "*/*" : "application/json" };
      if (body !== undefined) headers["Content-Type"] = "application/json";
      if (method !== "GET") {
        if (!ctx.csrf?.token || !ctx.csrf.header) throw new Error(t("The security token is missing. Reload the page and try again."));
        headers[ctx.csrf.header] = ctx.csrf.token;
      }
      const response = await fetch(`/api/netpress.seo-tools/v1${path}`, {
        method, headers, body: body === undefined ? undefined : JSON.stringify(body), credentials: "same-origin",
        cache: "no-store", signal: signal ? AbortSignal.any([controller.signal, signal]) : controller.signal,
      });
      if (!response.ok) {
        const problem = await response.json().catch(() => null);
        const error = new ApiError(problem?.detail || problem?.title || t("The server could not complete this request."), response.status);
        error.fieldErrors = problem?.fieldErrors;
        error.errors = problem?.errors;
        error.traceId = problem?.traceId;
        throw error;
      }
      return raw ? response : response.status === 204 ? null : response.json();
    },
    async saveSettings(settings) {
      const saved = await this.request("/settings", { method: "PUT", body: settings });
      this.data.settings = saved;
      return saved;
    },
    dispose() {
      controller.abort();
      el.remove();
    },
  };
}

export function statusName(value) {
  switch (String(value).toLowerCase()) {
    case "publish":
    case "published": return t("Published");
    case "draft": return t("Draft");
    case "pending": return t("Pending review");
    case "future":
    case "scheduled": return t("Scheduled");
    case "private": return t("Private");
    case "trashed":
    case "trash": return t("Trash");
    default: return value;
  }
}

export function qualityName(value) {
  switch (String(value).toLowerCase()) {
    case "good":
    case "optimized": return t("Optimized");
    case "ok":
    case "fair": return t("Fair");
    case "poor":
    case "needs-attention":
    case "needsattention": return t("Needs attention");
    case "none":
    case "unscored": return t("Unscored");
    default: return value;
  }
}

export function number(value) {
  return Number(value ?? 0).toLocaleString(document.documentElement.lang || undefined);
}
