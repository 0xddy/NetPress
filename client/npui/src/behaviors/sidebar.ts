// 侧栏的三件事。
// 1) 手动收起：[data-np-sidebar-toggle] 点击切 .np-app 上的 is-rail，记 localStorage np.sidebar（"rail" | "full"），
//    初始化时恢复；按钮 aria-label 在「收起菜单」/「展开菜单」间换。
// 2) 窄屏抽屉：[data-np-sidebar-open] 点击给 .np-side 加 is-open，并在 .np-body 里插 .np-side-scrim；
//    点遮罩或 Esc 关闭；打开时焦点进侧栏第一项，关闭时回按钮。
// 3) 悬浮子菜单：a.np-nav[data-np-flyout]（非当前的父级）悬停 / 聚焦 300ms 后，把它对应的
//    .np-nav-sub[data-np-flyout-for="同一个 id"] 克隆成 .np-nav-flyout 挂到 body，定位在侧栏右侧；
//    离开 200ms 后关闭；→ / Tab 进面板、↑↓ 在面板里移动、Esc 回父项。同一时间只有一个面板。

import { closestFrom, make } from "./util";

const KEY = "np.sidebar";
const OPEN_DELAY = 300;
const CLOSE_DELAY = 200;
const FLYOUT_GAP = 6;
const EDGE = 8;

const FOCUSABLE = "a[href], button:not([disabled])";

let installed = false;

/** 抽屉打开前的焦点，关闭时还回去。 */
let drawerTrigger: HTMLElement | null = null;

let flyoutNav: HTMLAnchorElement | null = null;
let flyout: HTMLElement | null = null;
let openTimer = 0;
let closeTimer = 0;

/** 刚用 Esc 关掉面板、焦点回到的那个父项：别因为这次聚焦又把它弹开。 */
let escapedNav: HTMLAnchorElement | null = null;

/** 装上侧栏行为（幂等；DOM 换了之后重跑一次恢复收起状态）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("pointerover", onPointerOver);
    document.addEventListener("focusin", onFocusIn);
    window.addEventListener("resize", closeFlyout, { passive: true });
  }

  closeFlyout();
  restoreRail();
  syncToggleLabels();
}

// ───────── 手动收起 ─────────

function restoreRail(): void {
  const rail = localStorageRail();
  if (rail === null) {
    return;
  }

  for (const app of document.querySelectorAll<HTMLElement>(".np-app")) {
    app.classList.toggle("is-rail", rail);
  }
}

function localStorageRail(): boolean | null {
  try {
    const value = localStorage.getItem(KEY);
    return value === "rail" ? true : value === "full" ? false : null;
  } catch {
    // 存储不可用：用标记里的默认
    return null;
  }
}

function syncToggleLabels(): void {
  for (const button of document.querySelectorAll<HTMLElement>("[data-np-sidebar-toggle]")) {
    const app = button.closest<HTMLElement>(".np-app");
    const rail = app?.classList.contains("is-rail") === true;
    button.setAttribute("aria-label", rail ? "展开菜单" : "收起菜单");
    button.setAttribute("aria-pressed", rail ? "true" : "false");
  }
}

function toggleRail(button: HTMLElement): void {
  const app = button.closest<HTMLElement>(".np-app") ?? document.querySelector<HTMLElement>(".np-app");
  if (app === null) {
    return;
  }

  const rail = app.classList.toggle("is-rail");
  try {
    localStorage.setItem(KEY, rail ? "rail" : "full");
  } catch {
    // 存储不可用：这次切换只在本页生效
  }

  closeFlyout();
  syncToggleLabels();
}

// ───────── 窄屏抽屉 ─────────

function openDrawer(button: HTMLElement): void {
  const app = button.closest<HTMLElement>(".np-app") ?? document.querySelector<HTMLElement>(".np-app");
  const side = app?.querySelector<HTMLElement>(".np-side") ?? null;
  const body = app?.querySelector<HTMLElement>(".np-body") ?? null;
  if (side === null || body === null) {
    return;
  }

  drawerTrigger = button;
  side.classList.add("is-open");
  button.setAttribute("aria-expanded", "true");
  if (body.querySelector(".np-side-scrim") === null) {
    body.append(make("div", "np-side-scrim"));
  }

  side.querySelector<HTMLElement>(FOCUSABLE)?.focus();
}

function closeDrawer(): void {
  let closed = false;
  for (const side of document.querySelectorAll<HTMLElement>(".np-side.is-open")) {
    side.classList.remove("is-open");
    closed = true;
  }

  for (const scrim of document.querySelectorAll(".np-side-scrim")) {
    scrim.remove();
  }

  for (const button of document.querySelectorAll<HTMLElement>("[data-np-sidebar-open]")) {
    button.setAttribute("aria-expanded", "false");
  }

  if (closed && drawerTrigger !== null && drawerTrigger.isConnected) {
    drawerTrigger.focus();
  }

  drawerTrigger = null;
}

function isDrawerOpen(): boolean {
  return document.querySelector(".np-side.is-open") !== null;
}

// ───────── 悬浮子菜单 ─────────

function navOf(target: EventTarget | null): HTMLAnchorElement | null {
  return closestFrom<HTMLAnchorElement>(target, "a.np-nav[data-np-flyout]");
}

function inFlyout(target: EventTarget | null): boolean {
  return flyout !== null && target instanceof Node && flyout.contains(target);
}

function scheduleOpen(nav: HTMLAnchorElement): void {
  window.clearTimeout(openTimer);
  openTimer = window.setTimeout(() => {
    showFlyout(nav);
  }, OPEN_DELAY);
}

function scheduleClose(): void {
  window.clearTimeout(closeTimer);
  closeTimer = window.setTimeout(closeFlyout, CLOSE_DELAY);
}

function closeFlyout(): void {
  window.clearTimeout(openTimer);
  window.clearTimeout(closeTimer);
  flyout?.remove();
  flyout = null;
  flyoutNav = null;
}

function showFlyout(nav: HTMLAnchorElement): void {
  if (!nav.isConnected) {
    return;
  }

  const id = nav.dataset["npFlyout"];
  if (id === undefined || id.length === 0) {
    return;
  }

  const source = document.querySelector<HTMLElement>(
    `.np-nav-sub[data-np-flyout-for="${CSS.escape(id)}"]`,
  );
  if (source === null) {
    return;
  }

  if (flyoutNav === nav && flyout !== null) {
    placeFlyout(nav, flyout);
    return;
  }

  closeFlyout();

  // 挂在 body 上、不在 .np-app 里：np-scope 给它字体、字号与颜色，否则落回浏览器默认的 16px
  const panel = make("div", "np-scope np-nav-flyout");
  panel.setAttribute("role", "group");
  const title = nav.querySelector<HTMLElement>(".np-nav__label")?.textContent?.trim() ?? "";
  panel.append(make("div", "np-nav-flyout__title", title));
  for (const item of source.querySelectorAll<HTMLAnchorElement>(".np-nav-sub__item")) {
    const clone = item.cloneNode(true) as HTMLAnchorElement;
    clone.removeAttribute("id");
    panel.append(clone);
  }

  if (panel.querySelector(".np-nav-sub__item") === null) {
    return;
  }

  document.body.append(panel);
  flyout = panel;
  flyoutNav = nav;
  placeFlyout(nav, panel);
}

function placeFlyout(nav: HTMLAnchorElement, panel: HTMLElement): void {
  const side = nav.closest<HTMLElement>(".np-side");
  const navRect = nav.getBoundingClientRect();
  const sideRect = side?.getBoundingClientRect() ?? navRect;
  const height = panel.getBoundingClientRect().height;
  const viewportHeight = document.documentElement.clientHeight;

  let top = navRect.top;
  if (top + height > viewportHeight - EDGE) {
    top = viewportHeight - height - EDGE;
  }

  panel.style.left = `${Math.round(sideRect.right + FLYOUT_GAP)}px`;
  panel.style.top = `${Math.round(Math.max(EDGE, top))}px`;
}

function flyoutItems(): HTMLAnchorElement[] {
  return flyout === null ? [] : [...flyout.querySelectorAll<HTMLAnchorElement>(".np-nav-sub__item")];
}

function focusFlyoutItem(offset: number): void {
  const items = flyoutItems();
  if (items.length === 0) {
    return;
  }

  const active = document.activeElement;
  const current = items.findIndex((item) => item === active);
  const next = current < 0 ? (offset < 0 ? items.length - 1 : 0) : current + offset;
  items[(next + items.length) % items.length]?.focus();
}

// ───────── 事件 ─────────

function onClick(event: MouseEvent): void {
  if (closestFrom(event.target, ".np-side-scrim") !== null) {
    event.preventDefault();
    closeDrawer();
    return;
  }

  const toggle = closestFrom(event.target, "[data-np-sidebar-toggle]");
  if (toggle !== null) {
    event.preventDefault();
    toggleRail(toggle);
    return;
  }

  const opener = closestFrom(event.target, "[data-np-sidebar-open]");
  if (opener !== null) {
    event.preventDefault();
    if (isDrawerOpen()) {
      closeDrawer();
      return;
    }

    openDrawer(opener);
  }
}

function onPointerOver(event: PointerEvent): void {
  const nav = navOf(event.target);
  if (nav !== null) {
    // 鼠标主动移上来：之前按 Esc 的抑制作废
    escapedNav = null;
    window.clearTimeout(closeTimer);
    if (flyoutNav !== nav) {
      scheduleOpen(nav);
    }

    return;
  }

  if (inFlyout(event.target)) {
    window.clearTimeout(closeTimer);
    window.clearTimeout(openTimer);
    return;
  }

  window.clearTimeout(openTimer);
  if (flyout !== null) {
    scheduleClose();
  }
}

function onFocusIn(event: FocusEvent): void {
  const nav = navOf(event.target);
  if (nav !== null) {
    window.clearTimeout(closeTimer);
    if (flyoutNav !== nav && escapedNav !== nav) {
      scheduleOpen(nav);
    }

    return;
  }

  escapedNav = null;
  if (inFlyout(event.target)) {
    window.clearTimeout(closeTimer);
    return;
  }

  window.clearTimeout(openTimer);
  closeFlyout();
}

function onKeyDown(event: KeyboardEvent): void {
  if (event.key === "Escape") {
    if (flyout !== null) {
      const nav = flyoutNav;
      closeFlyout();
      escapedNav = nav;
      nav?.focus();
      event.preventDefault();
      return;
    }

    if (isDrawerOpen()) {
      closeDrawer();
      event.preventDefault();
    }

    return;
  }

  if (inFlyout(event.target)) {
    if (event.key === "ArrowDown") {
      event.preventDefault();
      focusFlyoutItem(1);
      return;
    }

    if (event.key === "ArrowUp") {
      event.preventDefault();
      focusFlyoutItem(-1);
    }

    return;
  }

  const nav = navOf(event.target);
  if (nav === null) {
    return;
  }

  if (event.key === "ArrowRight" || (event.key === "Tab" && !event.shiftKey)) {
    window.clearTimeout(openTimer);
    escapedNav = null;
    showFlyout(nav);
    const first = flyoutItems()[0];
    if (first !== undefined) {
      event.preventDefault();
      first.focus();
    }
  }
}
