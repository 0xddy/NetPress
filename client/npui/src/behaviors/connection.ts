// Blazor 连接状态条与离线提示（规范 P28d）。
// 挂载：[data-np-conn]（顶栏下的状态条，初始 hidden）、[data-np-conn-text]（文字）、[data-np-conn-retry]（立即重试 → 刷新本页）。
// blazor.web.js 带 autostart="false"，由 start() 接上自己的重连处理器：断开时显示状态条并数重试次数，
// 超过 8 次或断开 30 秒还没回来就刷新本页（Blazor 自带的「重连失败」界面就不会出现了）。
// 页面上没有交互式组件时 Blazor 根本不建连接，这些都不会触发。
// 另外监听窗口的 offline / online：离线时状态条换成离线文案（加 np-conn--offline）。

import { __, sprintf } from "@netpress/i18n";

import { closestFrom } from "./util";

/** 重连最多试几次，超了就刷新。 */
const MAX_ATTEMPTS = 8;

/** 断开后多久还没回来就刷新（毫秒）。 */
const GIVE_UP_AFTER = 30_000;

interface ReconnectionHandler {
  onConnectionDown: (options?: unknown, error?: unknown) => void;
  onConnectionUp: () => void;
}

interface BlazorApi {
  start?: (options?: unknown) => Promise<void>;
  addEventListener?: (type: string, handler: () => void) => void;
  removeEventListener?: (type: string, handler: () => void) => void;
  /** 静态服务端渲染的页面上走增强导航。 */
  navigateTo?: (url: string, options?: { forceLoad?: boolean }) => void;
}

declare global {
  interface Window {
    /** blazor.web.js 挂上来的全局对象（没有交互式组件的页面上也有）。 */
    Blazor?: BlazorApi;
  }
}

let installed = false;
let started = false;
let attempts = 0;
let giveUpTimer = 0;

/** 装上状态条行为（幂等）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick);
  window.addEventListener("offline", showOffline);
  window.addEventListener("online", onOnline);
  if (!navigator.onLine) {
    showOffline();
  }
}

/** 如果页面上有 blazor.web.js 就把电路起起来，并换上我们自己的重连处理器。 */
export function start(): void {
  if (started) {
    return;
  }

  const blazor = window.Blazor;
  if (blazor === undefined || typeof blazor.start !== "function") {
    return;
  }

  started = true;
  const handler: ReconnectionHandler = {
    onConnectionDown: onDown,
    onConnectionUp: onUp,
  };

  try {
    void blazor.start({ circuit: { reconnectionHandler: handler } }).catch(() => {
      // 已经自己起过了（没有 autostart="false"）：状态条就只管 offline / online
    });
  } catch {
    // 同上
  }
}

function bars(): HTMLElement[] {
  return [...document.querySelectorAll<HTMLElement>("[data-np-conn]")];
}

function showText(text: string, offline: boolean): void {
  for (const bar of bars()) {
    bar.hidden = false;
    bar.classList.toggle("np-conn--offline", offline);
    const slot = bar.querySelector<HTMLElement>("[data-np-conn-text]");
    if (slot !== null) {
      slot.textContent = text;
    }

    // 离线时转圈和「立即重试」都没意义
    const spinner = bar.querySelector<HTMLElement>(".np-spinner");
    if (spinner !== null) {
      spinner.hidden = offline;
    }

    const retry = bar.querySelector<HTMLElement>("[data-np-conn-retry]");
    if (retry !== null) {
      retry.hidden = offline;
    }
  }
}

function hide(): void {
  for (const bar of bars()) {
    bar.hidden = true;
    bar.classList.remove("np-conn--offline");
  }
}

function onDown(): void {
  attempts += 1;
  showText(sprintf(__("Connection.ConnectionLostReconnectingAttempt"), String(attempts)), false);
  if (attempts > MAX_ATTEMPTS) {
    location.reload();
    return;
  }

  if (giveUpTimer === 0) {
    giveUpTimer = window.setTimeout(() => {
      location.reload();
    }, GIVE_UP_AFTER);
  }
}

function onUp(): void {
  attempts = 0;
  window.clearTimeout(giveUpTimer);
  giveUpTimer = 0;
  hide();
}

function showOffline(): void {
  showText(__("Connection.TheNetworkIsOfflineYourChangesAreKeptOnThis"), true);
}

function onOnline(): void {
  if (attempts > 0) {
    // 网回来了但电路还没接上：继续显示重连
    showText(sprintf(__("Connection.ConnectionLostReconnectingAttempt"), String(attempts)), false);
    return;
  }

  hide();
}

function onClick(event: MouseEvent): void {
  if (closestFrom(event.target, "[data-np-conn-retry]") === null) {
    return;
  }

  event.preventDefault();
  location.reload();
}
