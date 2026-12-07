// JS 应用页（19「JS 应用页」、35 第三档页面）：后台只渲染外壳、标题与一个挂载点，页面本体是插件自己的 ES 模块。
// 挂载：[data-np-mount="module"]，模块地址在 data-np-module，可选样式表在 data-np-style，ctx 是子元素 script[data-np-ctx] 里的 JSON。
// 约定：模块默认导出 mount(el, ctx)，返回 unmount()。共享依赖（react 等）由后台的 import map 提供。
// 外壳换页后给已摘掉的元素调 unmount，文档离开且不会进入浏览器往返缓存时全部卸掉。
// 客户端接管挂载点后标为 data-permanent。增强导航遇到服务端新返回的无标记挂载点时会替换整个节点，
// 旧模块的卸载回调只能清理旧节点。同步 <head> 可能移除动态样式表，每次挂载时按需补上。

import { __, sprintf } from "@netpress/i18n";

import { closestFrom, make } from "./util";

/** 挂载点上传给模块的 ctx（与后台的 AdminModuleContext 对齐）。 */
export interface ModuleContext {
  /** REST 基址。 */
  apiBase: string;

  /** 防伪令牌与它的头名。 */
  csrf: { header: string; token: string };

  /** 当前用户与他的能力。 */
  user: { id: number; name: string; capabilities: string[] };

  /** 界面语言。 */
  locale: string;

  /** 这一页的地址、标题与登记它的插件。 */
  page: { url: string; title: string; pluginId: string };

  /** 配置由当前挂载点提供。 */
  data?: unknown;
}

/** 模块卸载自己。 */
export type Unmount = () => void | Promise<void>;

/** 一个 JS 应用页模块：默认导出 mount(el, ctx)。 */
export interface AdminModule {
  /** 挂载；返回 unmount（也可以什么都不返回）。 */
  default?: (el: HTMLElement, ctx: ModuleContext) => Unmount | void | Promise<Unmount | void>;
}

/** 取模块（单元测试里换掉它，省得真去网络上拿）。 */
export type Importer = (url: string) => Promise<AdminModule>;

const MOUNT = '[data-np-mount="module"]';
const SETTINGS_GROUP = "[data-np-settings-group]";
const SETTINGS_TAB = '[data-np-settings-group] > .np-tabs > a.np-tabs__item[role="tab"]';

function settingsGroupTabs(group: HTMLElement): HTMLAnchorElement[] {
  return [...group.querySelectorAll<HTMLAnchorElement>(':scope > .np-tabs > a.np-tabs__item[role="tab"]')];
}

const mounted = new Map<HTMLElement, { unmount: Unmount | null }>();
const groupLandings = new WeakMap<HTMLElement, { rootPath: string; initialTab: HTMLAnchorElement }>();

/** 挂上了的标记：增强导航按服务端 HTML 同步后它会被拿掉，据此知道要重挂。 */
const STAMP = "data-np-mounted";

let installed = false;

/** 装上 JS 应用页行为（幂等）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onSettingsGroupClick);
    document.addEventListener("keydown", onSettingsGroupKeyDown);
    window.addEventListener("np:app-popstate", onSettingsGroupPopState);
    document.addEventListener("blazor:enhancedload", sweep);
    window.addEventListener("pagehide", (event) => {
      if (!event.persisted) unmountAll();
    });
  }

  syncSettingsGroupTabIndexes();
  sweep();
  void mountModules();
}

function syncSettingsGroupTabIndexes(): void {
  const currentPath = window.location.pathname.replace(/\/+$/, "");
  for (const group of document.querySelectorAll<HTMLElement>(SETTINGS_GROUP)) {
    const tabs = settingsGroupTabs(group);
    let selectedTab: HTMLAnchorElement | undefined;
    for (const tab of tabs) {
      const selected = tab.getAttribute("aria-selected") === "true";
      tab.tabIndex = selected ? 0 : -1;
      if (selected && selectedTab === undefined) {
        selectedTab = tab;
      }
    }
    if (!groupLandings.has(group) && selectedTab !== undefined) {
      groupLandings.set(group, { rootPath: currentPath, initialTab: selectedTab });
    }
  }
}

function onSettingsGroupClick(event: MouseEvent): void {
  if (
    event.defaultPrevented ||
    event.button !== 0 ||
    event.metaKey ||
    event.ctrlKey ||
    event.shiftKey ||
    event.altKey
  ) {
    return;
  }

  const tab = closestFrom<HTMLAnchorElement>(event.target, SETTINGS_TAB);
  if (tab === null) {
    return;
  }

  const group = tab.closest<HTMLElement>(SETTINGS_GROUP);
  if (group === null) {
    return;
  }

  event.preventDefault();
  activateSettingsTab(group, tab, { pushHistory: true });
}

function onSettingsGroupKeyDown(event: KeyboardEvent): void {
  const tab = closestFrom<HTMLAnchorElement>(event.target, SETTINGS_TAB);
  if (tab === null) {
    return;
  }

  const tablist = tab.closest<HTMLElement>('[role="tablist"]');
  const group = tab.closest<HTMLElement>(SETTINGS_GROUP);
  if (tablist === null || group === null) {
    return;
  }

  const tabs = settingsGroupTabs(group);
  const index = tabs.indexOf(tab);
  if (index < 0 || tabs.length === 0) {
    return;
  }

  let nextIndex = index;
  if (event.key === "ArrowRight") {
    nextIndex = (index + 1) % tabs.length;
  } else if (event.key === "ArrowLeft") {
    nextIndex = (index - 1 + tabs.length) % tabs.length;
  } else if (event.key === "Home") {
    nextIndex = 0;
  } else if (event.key === "End") {
    nextIndex = tabs.length - 1;
  } else {
    return;
  }

  event.preventDefault();
  const target = tabs[nextIndex];
  if (target !== undefined) {
    activateSettingsTab(group, target, { pushHistory: true });
    target.focus();
  }
}

function onSettingsGroupPopState(event: Event): void {
  const group = document.querySelector<HTMLElement>(SETTINGS_GROUP);
  if (group === null || !group.isConnected) {
    return;
  }

  const currentPath = window.location.pathname.replace(/\/+$/, "");
  const tabs = settingsGroupTabs(group);
  let matched = tabs.find((tab) => {
    try {
      return new URL(tab.href, window.location.origin).pathname.replace(/\/+$/, "") === currentPath;
    } catch {
      return false;
    }
  });
  if (matched === undefined) {
    const groupUrl = (group.dataset["npSettingsGroupUrl"] ?? "").replace(/\/+$/, "");
    if (groupUrl.length > 0 && currentPath === groupUrl) {
      matched = tabs[0];
    } else {
      const landing = groupLandings.get(group);
      if (landing !== undefined && currentPath === landing.rootPath) {
        matched = landing.initialTab;
      }
    }
  }
  if (matched === undefined) {
    return;
  }

  event.preventDefault();
  activateSettingsTab(group, matched, { pushHistory: false });
}

function activateSettingsTab(
  group: HTMLElement,
  targetTab: HTMLAnchorElement,
  { pushHistory }: { pushHistory: boolean },
): void {
  const tabs = settingsGroupTabs(group);
  for (const tab of tabs) {
    const selected = tab === targetTab;
    tab.setAttribute("aria-selected", selected ? "true" : "false");
    tab.tabIndex = selected ? 0 : -1;
    if (selected) {
      tab.setAttribute("aria-current", "page");
    } else {
      tab.removeAttribute("aria-current");
    }

    const panelId = tab.getAttribute("aria-controls");
    const panel = panelId !== null && panelId.length > 0 ? document.getElementById(panelId) : null;
    if (panel !== null) {
      panel.hidden = !selected;
      if (selected) {
        panel.setAttribute("tabindex", "0");
      } else {
        panel.removeAttribute("tabindex");
      }
    }
  }

  if (pushHistory) {
    try {
      const targetUrl = new URL(targetTab.href, window.location.origin);
      const next = `${targetUrl.pathname}${targetUrl.search}${targetUrl.hash}`;
      const current = `${window.location.pathname}${window.location.search}${window.location.hash}`;
      if (next !== current) {
        window.history.pushState({ npSettingsGroupTab: targetUrl.pathname }, "", next);
      }
    } catch {
      // 无效地址时忽略历史同步
    }
  }

  const activePanelId = targetTab.getAttribute("aria-controls");
  const activePanel = activePanelId !== null && activePanelId.length > 0 ? document.getElementById(activePanelId) : null;
  if (activePanel !== null) {
    const lazyMount = activePanel.querySelector<HTMLElement>('[data-np-mount="module-lazy"]');
    if (lazyMount !== null) {
      lazyMount.setAttribute("data-np-mount", "module");
      void mountModules();
    }

    activePanel.dispatchEvent(new CustomEvent("np:tab-activated", { bubbles: true }));
  }
}

/** 把页面上还没挂的挂载点都挂起来。 */
export async function mountModules(load: Importer = importModule): Promise<void> {
  for (const el of document.querySelectorAll<HTMLElement>(MOUNT)) {
    if (!el.isConnected) continue;
    const current = mounted.get(el);
    if (current) {
      if (el.hasAttribute(STAMP)) {
        continue;
      }

      // 元素被复用了，但里面已经换回服务端的样子：旧的卸掉再挂
      mounted.delete(el);
      run(current.unmount);
    }

    await mount(el, load);
  }
}

/** 真正的动态 import：地址是运行期才知道的，交给浏览器（import map 负责里面的共享依赖）。 */
function importModule(url: string): Promise<AdminModule> {
  return import(/* @vite-ignore */ url) as Promise<AdminModule>;
}

async function mount(el: HTMLElement, load: Importer): Promise<void> {
  // 先占位：同一轮里不会挂两次，失败后也不会反复重试
  const current = { unmount: null as Unmount | null };
  mounted.set(el, current);
  el.toggleAttribute("data-permanent", true);
  el.setAttribute(STAMP, "");
  const url = el.dataset["npModule"] ?? "";
  if (url.length === 0) {
    fail(el, __("Module.TheMountPointHasNoModuleURL"));
    return;
  }

  const ctx = read(el);
  if (ctx === null) {
    fail(el, __("Module.TheMountPointContextIsNotValidJSON"));
    return;
  }

  loadModuleStyle(el.dataset["npStyle"]);
  try {
    const module = await load(url);
    if (!el.isConnected || mounted.get(el) !== current || !el.hasAttribute(STAMP)) return;
    if (typeof module.default !== "function") {
      fail(el, sprintf(__("Module.ModuleDoesNotExportADefaultMountElCtxFunction"), url));
      return;
    }

    const result = await module.default(el, ctx);
    current.unmount = typeof result === "function" ? result : null;
    if (mounted.get(el) !== current || !el.isConnected || !el.hasAttribute(STAMP)) {
      if (mounted.get(el) === current) mounted.delete(el);
      run(current.unmount);
    }
  } catch (error) {
    if (el.isConnected && mounted.get(el) === current && el.hasAttribute(STAMP)) fail(el, error);
  }
}

function read(el: HTMLElement): ModuleContext | null {
  const script = el.querySelector<HTMLScriptElement>("script[data-np-ctx]");
  const raw = script?.textContent ?? "";
  if (raw.trim().length === 0) {
    return null;
  }

  try {
    return JSON.parse(raw) as ModuleContext;
  } catch {
    return null;
  }
}

/** 模块自己的样式表：页面上没有这个地址的就加上（增强导航同步 <head> 时会把它拿掉，所以每次都看）。 */
/** 同一页面的模块公用一份样式表。 */
export function loadModuleStyle(url: string | undefined): void {
  if (url === undefined || url.length === 0) {
    return;
  }

  for (const existing of document.head.querySelectorAll<HTMLLinkElement>("link[rel=stylesheet]")) {
    if (existing.getAttribute("href") === url) {
      return;
    }
  }

  const link = document.createElement("link");
  link.rel = "stylesheet";
  link.href = url;
  document.head.append(link);
}

/** 加载或挂载失败：控制台记原因，页面上显示提示及页面提供的恢复入口。 */
function fail(el: HTMLElement, reason: unknown): void {
  console.error("JS 应用页没挂上", reason); // i18n: ignore 开发诊断日志
  const alert = make(
    "div",
    "np-inline-alert np-inline-alert--danger",
    __("Module.ThePageScriptDidNotLoad"),
  );
  alert.setAttribute("role", "alert");
  const recovery = el.querySelector<HTMLTemplateElement>(":scope > template[data-np-mount-recovery]");
  if (recovery) alert.append(" ", recovery.content.cloneNode(true));
  el.replaceChildren(alert);
}

/** 换页之后：已经被摘掉的挂载点调 unmount。 */
function sweep(): void {
  for (const [el, current] of mounted) {
    if (!el.isConnected) {
      mounted.delete(el);
      run(current.unmount);
    }
  }
}

/** 离开页面：全部卸掉。 */
function unmountAll(): void {
  for (const current of mounted.values()) {
    run(current.unmount);
  }

  mounted.clear();
}

function run(unmount: Unmount | null): void {
  if (unmount === null) {
    return;
  }

  try {
    const result = unmount();
    if (result instanceof Promise) {
      result.catch((error: unknown) => {
        console.error("JS 应用页卸载失败", error); // i18n: ignore 开发诊断日志
      });
    }
  } catch (error) {
    console.error("JS 应用页卸载失败", error); // i18n: ignore 开发诊断日志
  }
}
