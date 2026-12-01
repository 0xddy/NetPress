// 插件详情窗口（照 WordPress 插件列表 / 安装插件页的 thickbox「查看详情」+ plugin-install.js）。
// 挂载：a[data-np-plugin-modal]（href 是插件详情页 /admin/plugins/{id}）——点了不跳页，在当前页上开一个 772 宽、离顶 30 的白窗，
// 背后 70% 黑的遮罩；窗里是详情页的 [data-np-modal-content]（取回整页 HTML 截这一块，表单 id 加后缀免得和本页的撞，returnUrl 改成本页）。
// 关闭：右上角窗外的 ×、点遮罩、Esc；窗口 fadeOut('fast') 200ms 后连遮罩一起拿掉，焦点回到打开它的链接。打开时焦点在 ×，Tab 在窗里循环。
// 窗里点别的插件详情链接、换版本（GET 表单）在窗里重新载入；启用 / 停用 / 更新这些 POST 表单照常提交整页（长操作对话框）。
// 详情页本身的标签（[data-np-tabs] 里的 a[data-np-tab]）在窗里和独立页上都就地切换，不重新载入（WordPress 的 #plugin-information-tabs）。
// 没有脚本、或按住 Ctrl / 中键时就是普通链接，去独立的详情页。

import { __ } from "@netpress/i18n";

import { fadeOut } from "./slide";
import { closestFrom, icon, make } from "./util";

const OVERLAY_ID = "np-tb-overlay";
const WINDOW_ID = "np-tb-window";
const SUFFIX = "-modal";

let installed = false;
let opener: HTMLElement | null = null;
let request: AbortController | null = null;

/** 装上（幂等）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick);
  document.addEventListener("keydown", onKeyDown, true);
  document.addEventListener("submit", onSubmit, true);
  window.addEventListener("resize", position);
}

function windowEl(): HTMLElement | null {
  return document.getElementById(WINDOW_ID);
}

/** 窗口尺寸（WordPress plugin-install.js 的 tb_position）：宽 772（窄屏 = 视口 − 20），高 = 视口 − 60（窄屏 − 40），离顶 30。 */
function position(): void {
  const win = windowEl();
  if (win === null) {
    return;
  }

  const width = window.innerWidth;
  const w = width > 792 ? 772 : width - 20;
  const h = window.innerHeight - (width > 792 ? 60 : 40);
  win.style.width = `${w}px`;
  win.style.height = `${h}px`;
  win.style.marginLeft = `-${Math.trunc(w / 2)}px`;
}

function onClick(event: MouseEvent): void {
  if (
    event.defaultPrevented ||
    event.button !== 0 ||
    event.ctrlKey ||
    event.metaKey ||
    event.shiftKey ||
    event.altKey
  ) {
    return;
  }

  const close = closestFrom(event.target, `#${OVERLAY_ID}, #${WINDOW_ID} .pg-tb__close`);
  if (close !== null) {
    event.preventDefault();
    void closeModal();
    return;
  }

  const tab = closestFrom<HTMLAnchorElement>(event.target, "[data-np-tabs] a[data-np-tab]");
  if (tab !== null) {
    event.preventDefault();
    showTab(tab);
    return;
  }

  const inside = windowEl()?.contains(event.target as Node) === true;
  const link = closestFrom<HTMLAnchorElement>(
    event.target,
    inside ? "a[href]" : "a[data-np-plugin-modal]",
  );
  if (link === null || (link.target.length > 0 && link.target !== "_self")) {
    return;
  }

  const url = new URL(link.href, location.href);
  if (inside) {
    // 窗里只接管别的插件详情（已安装详情或应用市场详情）；其余链接（删除、设置……）照常跟着走
    const isPluginDetail =
      /^\/admin\/plugins\/(?!add$)[^/]+$/.test(url.pathname) ||
      /^\/admin\/plugins\/marketplace\/[^/]+\/[^/]+$/.test(url.pathname);
    if (url.origin !== location.origin || !isPluginDetail || url.searchParams.has("uninstall")) {
      return;
    }

    event.preventDefault();
    void load(url);
    return;
  }

  event.preventDefault();
  event.stopPropagation();
  open(link, url);
}

function open(link: HTMLElement, url: URL): void {
  opener = link;
  document.getElementById(OVERLAY_ID)?.remove();
  windowEl()?.remove();
  const overlay = make("div", "pg-tb-overlay");
  overlay.id = OVERLAY_ID;
  const win = make("div", "np-scope pg-tb is-loading");
  win.id = WINDOW_ID;
  win.setAttribute("role", "dialog");
  win.setAttribute("aria-label", __("Pluginmodal.PluginDetails"));
  const close = make("button", "pg-tb__close");
  close.type = "button";
  close.append(make("span", "np-sr", __("Mediapicker.CloseDialog")), icon("close", 32));
  const spinner = make("span", "np-spinner np-spinner--lg pg-tb__spinner");
  spinner.setAttribute("aria-hidden", "true");
  const content = make("div", "pg-tb__content");
  win.append(close, spinner, content);
  document.body.append(overlay, win);
  document.body.classList.add("np-modal-open");
  position();
  close.focus();
  void load(url);
}

async function load(url: URL): Promise<void> {
  const win = windowEl();
  const content = win?.querySelector<HTMLElement>(".pg-tb__content");
  if (win === null || content === null || content === undefined) {
    return;
  }

  request?.abort();
  const controller = new AbortController();
  request = controller;
  win.classList.add("is-loading");
  try {
    const response = await fetch(url, {
      credentials: "same-origin",
      headers: { Accept: "text/html" },
      signal: controller.signal,
    });
    const doc = new DOMParser().parseFromString(await response.text(), "text/html");
    const part = doc.querySelector("[data-np-modal-content]");
    if (controller.signal.aborted || windowEl() !== win) {
      return;
    }

    content.replaceChildren();
    if (part === null) {
      content.append(make("p", "pg-tb__error", __("Plugininstall.TheRequestCouldNotBeCompleted")));
    } else {
      const node = document.importNode(part, true) as HTMLElement;
      adopt(node);
      content.append(node);
    }

    content.scrollTop = 0;
    document.dispatchEvent(new CustomEvent("np:content-replaced"));
  } catch {
    // 被下一次载入取消，或网络断了
  } finally {
    if (request === controller) {
      request = null;
      win.classList.remove("is-loading");
    }
  }
}

/** 搬进窗里的内容：表单 id 加后缀（连同 form="" 引用、label for 不动），returnUrl 改成本页，元素 id 去重。 */
function adopt(root: HTMLElement): void {
  const here = location.pathname + location.search;
  for (const form of root.querySelectorAll<HTMLFormElement>("form[id]")) {
    const old = form.id;
    form.id = old + SUFFIX;
    for (const control of root.querySelectorAll(`[form="${CSS.escape(old)}"]`)) {
      control.setAttribute("form", form.id);
    }
  }

  for (const input of root.querySelectorAll<HTMLInputElement>("input[name='returnUrl']")) {
    input.value = here;
  }

  for (const element of root.querySelectorAll<HTMLElement>("[id]:not(form)")) {
    if (element.id.length > 0 && document.getElementById(element.id) !== null) {
      const old = element.id;
      element.id = old + SUFFIX;
      for (const label of root.querySelectorAll<HTMLLabelElement>(
        `label[for="${CSS.escape(old)}"]`,
      )) {
        label.htmlFor = element.id;
      }
    }
  }
}

/** 关掉：窗口淡出 200ms，遮罩随后一起拿掉（tb_remove）。 */
export async function closeModal(): Promise<void> {
  const win = windowEl();
  const overlay = document.getElementById(OVERLAY_ID);
  if (win === null) {
    overlay?.remove();
    return;
  }

  request?.abort();
  document.body.classList.remove("np-modal-open");
  win.removeAttribute("id");
  await fadeOut(win, 200, (el) => el.remove());
  overlay?.remove();
  const back = opener;
  opener = null;
  if (back?.isConnected === true) {
    back.focus();
  }
}

function tabbables(root: HTMLElement): HTMLElement[] {
  return [
    ...root.querySelectorAll<HTMLElement>(
      "a[href], button:not([disabled]), input:not([disabled]):not([type='hidden']), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex='-1'])",
    ),
  ].filter((el) => !el.closest("[hidden]") && el.getClientRects().length > 0);
}

function onKeyDown(event: KeyboardEvent): void {
  const win = windowEl();
  if (win === null) {
    return;
  }

  if (
    event.key === "Escape" &&
    !event.isComposing &&
    document.querySelector("dialog[open]") === null
  ) {
    event.preventDefault();
    event.stopPropagation();
    void closeModal();
    return;
  }

  if (event.key !== "Tab") {
    return;
  }

  // 焦点只在窗里转：第一个是 ×，最后一个是窗里最后一个能聚焦的（WordPress constrainTabbing）
  const list = tabbables(win);
  const first = list[0];
  const last = list[list.length - 1];
  if (first === undefined || last === undefined) {
    return;
  }

  if (!win.contains(document.activeElement)) {
    event.preventDefault();
    first.focus();
  } else if (event.shiftKey && document.activeElement === first) {
    event.preventDefault();
    last.focus();
  } else if (!event.shiftKey && document.activeElement === last) {
    event.preventDefault();
    first.focus();
  }
}

function onSubmit(event: SubmitEvent): void {
  const form = event.target;
  const win = windowEl();
  if (
    !(form instanceof HTMLFormElement) ||
    win === null ||
    !win.contains(form) ||
    form.method.toLowerCase() !== "get"
  ) {
    return;
  }

  // 窗里的 GET 表单（换版本）在窗里重新载入
  event.preventDefault();
  const url = new URL(form.getAttribute("action") ?? location.pathname, location.href);
  url.search = new URLSearchParams(
    [...new FormData(form)].filter((pair): pair is [string, string] => typeof pair[1] === "string"),
  ).toString();
  void load(url);
}

/** 就地切换详情页的标签（plugin-install.js：翻 current、只显示对应的 #section-*；窄屏上非「描述」时藏起右侧信息栏）。 */
export function showTab(tab: HTMLAnchorElement): void {
  const nav = tab.closest<HTMLElement>("[data-np-tabs]");
  const root = nav?.parentElement;
  const key = tab.dataset["npTab"] ?? "";
  if (nav === null || nav === undefined || root === null || root === undefined) {
    return;
  }

  for (const other of nav.querySelectorAll<HTMLAnchorElement>("a[data-np-tab]")) {
    const current = other === tab;
    other.classList.toggle("is-current", current);
    if (current) {
      other.setAttribute("aria-current", "page");
    } else {
      other.removeAttribute("aria-current");
    }
  }

  for (const section of root.querySelectorAll<HTMLElement>("[data-np-section]")) {
    section.hidden = section.dataset["npSection"] !== key;
  }

  const fyi = root.querySelector<HTMLElement>("[data-np-fyi]");
  if (fyi !== null) {
    fyi.classList.toggle("is-narrow-hidden", key !== nav.dataset["npTabs"]);
  }

  // 独立页上跟着改地址与表单的 returnUrl（刷新还在这个标签）；窗里不动地址
  if (windowEl()?.contains(tab) !== true) {
    const url = new URL(tab.href, location.href);
    history.replaceState(history.state, "", url.pathname + url.search);
    for (const input of document.querySelectorAll<HTMLInputElement>(
      "input[name='returnUrl'][data-np-tab-return]",
    )) {
      input.value = url.pathname + url.search;
    }
  }
}
