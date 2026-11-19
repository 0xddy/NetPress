// 模板目录里的添加向导：保留目录，用同一创建页的服务端 HTML 更新原生对话框。
import { __ } from "@netpress/i18n";

import { closestFrom, make } from "./util";

const ADD = "a[data-np-template-add][href]";
const DIALOG = "dialog[data-np-template-wizard]";
const FINAL = "[data-np-template-create-submit]";

interface Wizard {
  dialog: HTMLDialogElement;
  opener: HTMLAnchorElement;
  title: HTMLElement;
  initialTitle: string;
  body: HTMLElement;
  status: HTMLElement;
  fallback: HTMLAnchorElement;
  retry: HTMLButtonElement;
  path: string;
  request: AbortController | null;
  searchTimer: number | undefined;
}

let installed = false;
let active: Wizard | null = null;

/** 装上模板向导（幂等）；增强导航移除对话框时取消载入。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick, true);
    document.addEventListener("submit", onSubmit, true);
    document.addEventListener("input", onSearchInput);
    document.addEventListener("close", onClose, true);
  }

  if (active !== null && !active.dialog.isConnected) {
    reset(active);
  }
}

function onSearchInput(event: Event): void {
  const input = event.target;
  const wizard = active;
  if (!wizard || !(input instanceof HTMLInputElement) || input.name !== "targetSearch" ||
      !input.form?.matches("[data-np-template-live-search]") || !wizard.body.contains(input)) {
    return;
  }

  wizard.request?.abort();
  window.clearTimeout(wizard.searchTimer);
  wizard.searchTimer = window.setTimeout(() => {
    if (active === wizard && input.isConnected) {
      input.form?.requestSubmit();
    }
  }, 250);
}

function onClick(event: MouseEvent): void {
  if (event.defaultPrevented || event.button !== 0 ||
      event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) {
    return;
  }

  const link = closestFrom<HTMLAnchorElement>(event.target, `${ADD}, a[data-np-template-step][href]`);
  if (!link || link.target || link.hasAttribute("download")) {
    return;
  }

  const url = new URL(link.href);
  if (link.matches(ADD)) {
    if (url.origin !== location.origin || !url.pathname.endsWith("/new") || !open(link, url)) {
      return;
    }
  } else {
    if (active === null || !active.dialog.open || !active.body.contains(link)) {
      return;
    }

    void load(active, url, link.matches(FINAL));
  }

  event.preventDefault();
  event.stopPropagation();
}

function onSubmit(event: SubmitEvent): void {
  const form = event.target;
  const wizard = active;
  if (event.defaultPrevented || wizard === null || !wizard.dialog.open ||
      !(form instanceof HTMLFormElement) || !form.matches("[data-np-template-step]") ||
      !wizard.body.contains(form) || form.method !== "get") {
    return;
  }

  event.preventDefault();
  event.stopPropagation();
  const url = new URL(form.action);
  const query = new URLSearchParams();
  for (const [name, value] of new FormData(form, event.submitter)) {
    if (typeof value === "string") {
      query.append(name, value);
    }
  }

  url.search = query.toString();
  void load(wizard, url, form.matches(FINAL) || event.submitter?.matches(FINAL) === true);
}

function open(opener: HTMLAnchorElement, url: URL): boolean {
  const dialog = opener.closest("[data-np-template-workspace]")?.querySelector<HTMLDialogElement>(DIALOG);
  if (!dialog || typeof dialog.showModal !== "function" || dialog.open) {
    return false;
  }

  const title = dialog.querySelector<HTMLElement>(".np-dialog__title");
  const body = dialog.querySelector<HTMLElement>("[data-np-template-wizard-body]");
  const status = dialog.querySelector<HTMLElement>("[data-np-template-wizard-status]");
  const fallback = dialog.querySelector<HTMLAnchorElement>("[data-np-template-wizard-fallback]");
  if (!title || !body || !status || !fallback) {
    return false;
  }

  if (active !== null) {
    reset(active);
  }

  const retry = make("button", "np-btn np-btn--sm", __("Preview.Retry"));
  retry.type = "button";
  retry.hidden = true;
  const wizard: Wizard = {
    dialog, opener, title, initialTitle: title.textContent, body, status, fallback, retry,
    path: url.pathname, request: null, searchTimer: undefined,
  };
  try {
    dialog.showModal();
  } catch {
    return false;
  }

  active = wizard;
  title.tabIndex = -1;
  title.focus({ preventScroll: true });
  fallback.href = opener.href;
  fallback.before(retry);
  dialog.dataset["npTemplateStage"] = "kind";
  void load(wizard, url, false);
  return true;
}

function onClose(event: Event): void {
  if (active === null || event.target !== active.dialog || active.dialog.open) {
    return;
  }

  const { opener, dialog } = active;
  reset(active);
  const target = opener.isConnected ? opener :
    dialog.closest("[data-np-template-workspace]")?.querySelector<HTMLElement>(ADD);
  target?.focus({ preventScroll: true });
}

function reset(wizard: Wizard): void {
  active = null;
  wizard.request?.abort();
  window.clearTimeout(wizard.searchTimer);
  wizard.retry.remove();
  wizard.fallback.hidden = true;
  wizard.status.textContent = "";
  wizard.body.replaceChildren();
  wizard.body.removeAttribute("aria-busy");
  wizard.title.textContent = wizard.initialTitle;
  delete wizard.dialog.dataset["npTemplateStage"];
}

async function load(wizard: Wizard, url: URL, final: boolean): Promise<void> {
  window.clearTimeout(wizard.searchTimer);
  wizard.request?.abort();
  const request = new AbortController();
  wizard.request = request;
  const { dialog, body, title, status, retry, fallback } = wizard;
  const isCurrent = () => active === wizard && wizard.request === request && dialog.open && dialog.isConnected;
  if (document.activeElement === retry) {
    title.focus({ preventScroll: true });
  }

  retry.hidden = true;
  fallback.hidden = true;
  status.textContent = status.dataset["loading"] ?? "";
  body.setAttribute("aria-busy", "true");
  try {
    if (url.origin !== location.origin || url.pathname !== wizard.path) {
      throw new Error();
    }

    url.hash = "";
    url.searchParams.set("wizard", "1");
    const response = await fetch(url, {
      credentials: "same-origin",
      headers: { Accept: "text/html" },
      signal: request.signal,
    });
    if (!isCurrent()) {
      return;
    }

    const destination = new URL(response.url);
    if (!response.ok || destination.origin !== url.origin) {
      throw new Error();
    }

    if (final && url.searchParams.get("ready") === "1" &&
        destination.pathname === wizard.path.replace(/\/new$/, "/edit")) {
      dialog.close();
      location.assign(destination.href);
      return;
    }

    if (destination.href !== url.href || response.redirected) {
      throw new Error();
    }

    const page = new DOMParser().parseFromString(await response.text(), "text/html");
    if (!isCurrent()) {
      return;
    }

    const section = page.querySelector<HTMLElement>("[data-np-template-create][data-np-template-stage]");
    const stage = section?.dataset["npTemplateStage"];
    const stageTitle = section?.querySelector<HTMLElement>("[data-np-template-stage-title]");
    if (!section || !stage || !stageTitle?.textContent.trim()) {
      throw new Error();
    }

    title.textContent = stageTitle.textContent;
    stageTitle.remove();
    dialog.dataset["npTemplateStage"] = stage;
    const search = body.querySelector<HTMLInputElement>("[data-np-template-live-search] input[name=targetSearch]");
    const keepSearch = stage === "targets" && document.activeElement === search;
    const searchState = keepSearch && search
      ? { value: search.value, start: search.selectionStart, end: search.selectionEnd } : null;
    body.replaceChildren(document.importNode(section, true));
    status.textContent = "";
    const scroller = body.closest(".np-dialog__body");
    if (scroller !== null) {
      scroller.scrollTop = 0;
    }

    const nextSearch = keepSearch ? body.querySelector<HTMLInputElement>("[data-np-template-live-search] input[name=targetSearch]") : null;
    (nextSearch ?? body.querySelector<HTMLElement>("[data-np-template-focus]") ?? title).focus({ preventScroll: true });
    if (nextSearch && searchState) {
      nextSearch.value = searchState.value;
      nextSearch.setSelectionRange(searchState.start, searchState.end);
    }
  } catch {
    if (isCurrent()) {
      status.textContent = status.dataset["error"] ?? "";
      retry.onclick = () => void load(wizard, url, final);
      retry.hidden = false;
      fallback.hidden = false;
    }
  } finally {
    if (isCurrent()) {
      wizard.request = null;
      body.removeAttribute("aria-busy");
    }
  }
}
