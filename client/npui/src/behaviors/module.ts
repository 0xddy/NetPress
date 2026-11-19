// JS 应用页（19「JS 应用页」、35 第三档页面）：后台只渲染外壳、标题与一个挂载点，页面本体是插件自己的 ES 模块。
// 挂载：[data-np-mount="module"]，模块地址在 data-np-module，可选样式表在 data-np-style，ctx 是子元素 script[data-np-ctx] 里的 JSON。
// 约定：模块默认导出 mount(el, ctx)，返回 unmount()。共享依赖（react 等）由后台的 import map 提供。
// 外壳换页后给已摘掉的元素调 unmount，文档离开且不会进入浏览器往返缓存时全部卸掉。
// 增强导航（站内点「写文章」等）会按服务端的 HTML 同步整页：挂载点元素可能被原样复用、里面模块画的东西被换回服务端的样子，
// <head> 里脚本加的样式表也会被拿掉。所以：挂上时给挂载点打 data-np-mounted，同步后这个属性没了就先卸旧的再重挂；
// 样式表每次挂载都看一眼还在不在，不在就补上。

import { __, sprintf } from "@netpress/i18n";

import { make } from "./util";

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

const mounted = new Map<HTMLElement, { unmount: Unmount | null }>();

/** 挂上了的标记：增强导航按服务端 HTML 同步后它会被拿掉，据此知道要重挂。 */
const STAMP = "data-np-mounted";

let installed = false;

/** 装上 JS 应用页行为（幂等）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("blazor:enhancedload", sweep);
    window.addEventListener("pagehide", (event) => {
      if (!event.persisted) unmountAll();
    });
  }

  sweep();
  void mountModules();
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
