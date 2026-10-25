// 左侧菜单（WordPress #adminmenu）的五件事。
// 1) 收起菜单：[data-np-sidebar-toggle] 点击切 .np-app 上的 is-folded，记 localStorage np.sidebar（"folded" | "full"），
//    初始化时恢复；按钮的 aria-expanded 跟着变。
// 2) 手机版：[data-np-sidebar-open]（管理栏最左边的菜单按钮）切 .np-app 上的 is-menu-open；点菜单外面或 Esc 收起。
// 3) 菜单比视口矮时加 is-sticky（随页面滚动时贴在管理栏下面），否则跟着页面滚（WordPress 的 sticky-menu）。
// 4) 悬停弹出照 WordPress common.js 的 hoverIntent：指针在一项上放慢（每 90ms 采样一次，两次之间移动 < 7px）才弹出（is-open），
//    离开 200ms 后才收起；弹出新的一项时立刻收起别的。所以从一项划到下一项时，上一项会多亮一会儿（WordPress 那种「粘」的感觉）。
//    触屏没有悬停：第一次点有子菜单的项只弹出、不跳转。
// 5) 弹出的子菜单会超出视口底部时往上挪。

import { closestFrom } from "./util";

const KEY = "np.sidebar";

/** hoverIntent 的参数（同 WordPress：interval 90、sensitivity 7、timeout 200）。 */
const INTERVAL = 90;
const SENSITIVITY = 7;
const TIMEOUT = 200;

interface Intent {
  /** 上一次采样的位置。 */
  sx: number;
  sy: number;
  /** 当前位置。 */
  x: number;
  y: number;
  timer: number;
  /** 已经弹出（over 已触发）。 */
  over: boolean;
}

const intents = new WeakMap<HTMLElement, Intent>();

/** 最近一次按下的指针类型：触屏的第一次点击只弹出。 */
let lastPointer = "mouse";

let installed = false;

/** 装上菜单行为（幂等；DOM 换了之后重跑一次恢复收起状态与吸顶）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("pointerover", onPointerOver);
    document.addEventListener("pointerout", onPointerOut);
    document.addEventListener("pointermove", onPointerMove, { passive: true });
    document.addEventListener("pointerdown", (event) => {
      lastPointer = event.pointerType;
    }, { passive: true });
    document.addEventListener("focusin", onFocusIn);
    document.addEventListener("focusout", onFocusOut);
    window.addEventListener("resize", syncSticky, { passive: true });
  }

  restoreFolded();
  syncSticky();
}

// ───────── 收起菜单 ─────────

function restoreFolded(): void {
  let value: string | null = null;
  try {
    value = localStorage.getItem(KEY);
  } catch {
    // 存储不可用：用标记里的默认
  }

  for (const app of document.querySelectorAll<HTMLElement>(".np-app")) {
    if (value !== null) {
      app.classList.toggle("is-folded", value === "folded");
    }

    syncToggle(app);
  }
}

function syncToggle(app: HTMLElement): void {
  const folded = app.classList.contains("is-folded");
  for (const button of app.querySelectorAll<HTMLElement>("[data-np-sidebar-toggle]")) {
    button.setAttribute("aria-expanded", folded ? "false" : "true");
    // 展开时名字就是看得见的「收起菜单」（axe：可见文字要在名字里）；收起后文字藏起来，名字换成「展开菜单」
    if (folded) {
      button.setAttribute("aria-label", "展开菜单");
    } else {
      button.removeAttribute("aria-label");
    }
  }
}

function toggleFolded(button: HTMLElement): void {
  const app = button.closest<HTMLElement>(".np-app");
  if (app === null) {
    return;
  }

  const folded = app.classList.toggle("is-folded");
  try {
    localStorage.setItem(KEY, folded ? "folded" : "full");
  } catch {
    // 存储不可用：只在本页生效
  }

  syncToggle(app);
  syncSticky();
}

// ───────── 手机版 ─────────

function setMenuOpen(app: HTMLElement, open: boolean): void {
  app.classList.toggle("is-menu-open", open);
  for (const button of app.querySelectorAll<HTMLElement>("[data-np-sidebar-open]")) {
    button.setAttribute("aria-expanded", open ? "true" : "false");
  }

  if (open) {
    app.querySelector<HTMLElement>(".np-menu a[href]")?.focus();
  }
}

// ───────── 吸顶 ─────────

function syncSticky(): void {
  for (const menu of document.querySelectorAll<HTMLElement>(".np-menu")) {
    const bar = document.querySelector<HTMLElement>(".np-adminbar")?.offsetHeight ?? 0;
    menu.classList.toggle("is-sticky", menu.offsetHeight + bar <= window.innerHeight);
  }
}

// ───────── 悬停弹出（hoverIntent） ─────────

function topOf(target: EventTarget | null): HTMLElement | null {
  const top = closestFrom(target, ".np-menu__top.has-sub");
  return top !== null && !isResponsive(top) ? top : null;
}

/** 手机版（菜单是抽屉）不弹出。 */
function isResponsive(top: HTMLElement): boolean {
  return window.matchMedia("(max-width: 782px)").matches || top.closest(".np-menu") === null;
}

function onPointerOver(event: PointerEvent): void {
  if (event.pointerType === "touch") {
    return;
  }

  const top = topOf(event.target);
  if (top === null || top.contains(event.relatedTarget as Node | null)) {
    return;
  }

  let state = intents.get(top);
  if (state === undefined) {
    state = { sx: event.clientX, sy: event.clientY, x: event.clientX, y: event.clientY, timer: 0, over: false };
    intents.set(top, state);
  }

  window.clearTimeout(state.timer);
  state.x = event.clientX;
  state.y = event.clientY;
  if (state.over) {
    return;
  }

  state.sx = event.clientX;
  state.sy = event.clientY;
  state.timer = window.setTimeout(() => compare(top), INTERVAL);
}

function onPointerMove(event: PointerEvent): void {
  const top = topOf(event.target);
  const state = top === null ? undefined : intents.get(top);
  if (state !== undefined) {
    state.x = event.clientX;
    state.y = event.clientY;
  }
}

function compare(top: HTMLElement): void {
  const state = intents.get(top);
  if (state === undefined) {
    return;
  }

  if (Math.hypot(state.x - state.sx, state.y - state.sy) < SENSITIVITY) {
    state.over = true;
    openSub(top);
    return;
  }

  state.sx = state.x;
  state.sy = state.y;
  state.timer = window.setTimeout(() => compare(top), INTERVAL);
}

function onPointerOut(event: PointerEvent): void {
  const top = topOf(event.target);
  if (top === null || top.contains(event.relatedTarget as Node | null)) {
    return;
  }

  const state = intents.get(top);
  if (state === undefined) {
    return;
  }

  window.clearTimeout(state.timer);
  if (!state.over) {
    intents.delete(top);
    return;
  }

  state.timer = window.setTimeout(() => {
    intents.delete(top);
    closeSub(top);
  }, TIMEOUT);
}

/** 弹出一项（已经在流里展开的当前项不用弹），同时收起别的。 */
function openSub(top: HTMLElement): void {
  const sub = top.querySelector<HTMLElement>(":scope > .np-menu__sub");
  if (sub === null) {
    return;
  }

  for (const other of top.parentElement?.querySelectorAll<HTMLElement>(":scope > .np-menu__top.is-open") ?? []) {
    if (other !== top) {
      closeSub(other);
    }
  }

  top.classList.add("is-open");
  if (getComputedStyle(sub).position !== "absolute") {
    // 当前项的子菜单本来就竖着展开（没收起菜单时），只留高亮
    return;
  }

  adjust(top, sub);
}

function closeSub(top: HTMLElement): void {
  const state = intents.get(top);
  if (state !== undefined) {
    window.clearTimeout(state.timer);
    intents.delete(top);
  }

  top.classList.remove("is-open");
  const sub = top.querySelector<HTMLElement>(":scope > .np-menu__sub");
  if (sub !== null) {
    sub.style.marginTop = "";
  }
}

/** 弹出的子菜单超出视口底部时往上挪（WordPress adjustSubmenu）。 */
function adjust(top: HTMLElement, sub: HTMLElement): void {
  sub.style.marginTop = "";
  const rect = sub.getBoundingClientRect();
  const overflow = rect.bottom - window.innerHeight + 8;
  if (overflow > 1) {
    sub.style.marginTop = `-${Math.min(overflow, Math.max(0, top.getBoundingClientRect().top - 40))}px`;
  }
}

function onFocusIn(event: FocusEvent): void {
  const top = closestFrom(event.target, ".np-menu__top.has-sub");
  if (top !== null && closestFrom(event.target, ".np-menu__sub") !== null && !isResponsive(top)) {
    top.classList.add("is-open");
  }
}

function onFocusOut(event: FocusEvent): void {
  const top = closestFrom(event.target, ".np-menu__top.has-sub");
  if (top !== null && !top.contains(event.relatedTarget as Node | null) && intents.get(top)?.over !== true) {
    top.classList.remove("is-open");
  }
}

// ───────── 事件 ─────────

function onClick(event: MouseEvent): void {
  // 触屏：第一次点有子菜单的项只弹出，第二次才跳转（WordPress wp-mobile-hover）
  if (lastPointer === "touch") {
    const link = closestFrom(event.target, ".np-menu__top.has-sub > .np-menu__link");
    const top = link?.parentElement ?? null;
    if (top !== null && !isResponsive(top) && !top.classList.contains("is-open")) {
      const sub = top.querySelector<HTMLElement>(":scope > .np-menu__sub");
      if (sub !== null && (getComputedStyle(sub).position === "absolute" || !top.classList.contains("is-current"))) {
        event.preventDefault();
        openSub(top);
        return;
      }
    }
  }

  const toggle = closestFrom(event.target, "[data-np-sidebar-toggle]");
  if (toggle !== null) {
    event.preventDefault();
    toggleFolded(toggle);
    return;
  }

  const opener = closestFrom(event.target, "[data-np-sidebar-open]");
  if (opener !== null) {
    event.preventDefault();
    const app = opener.closest<HTMLElement>(".np-app");
    if (app !== null) {
      setMenuOpen(app, !app.classList.contains("is-menu-open"));
    }

    return;
  }

  // 手机版菜单开着时点菜单外面收起
  const open = document.querySelector<HTMLElement>(".np-app.is-menu-open");
  if (open !== null && closestFrom(event.target, ".np-menu") === null) {
    setMenuOpen(open, false);
  }
}

function onKeyDown(event: KeyboardEvent): void {
  if (event.key !== "Escape") {
    return;
  }

  const open = document.querySelector<HTMLElement>(".np-app.is-menu-open");
  if (open !== null) {
    setMenuOpen(open, false);
    open.querySelector<HTMLElement>("[data-np-sidebar-open]")?.focus();
  }
}
