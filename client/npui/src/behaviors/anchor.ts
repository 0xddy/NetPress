// 原生 popover 的定位。挂载：[popover][data-np-anchor]（下拉菜单、气泡），可选 data-np-align="end" 右对齐。
// 锚点取 data-np-anchor 指的按钮 id，没有就找 [popovertarget="<本元素 id>"]。data-np-side 可优先选 left 或 right，
// 默认放在锚点下方 6px，越界就翻到上方或贴边。实际方向写进 data-placement，窗口 resize / scroll 时重算。

import { closestFrom } from "./util";

/** 浮层与锚点的间距。 */
const GAP = 6;

/** 离视口边的最小留白。 */
const EDGE = 8;

const PANEL = "[popover][data-np-anchor]";
const MENU = ".np-dropdown[data-np-menu-keys]";
const open = new Set<HTMLElement>();
const dynamicPanelSize = typeof ResizeObserver === "undefined" ? undefined : new ResizeObserver((entries) => {
  for (const { target } of entries) {
    if (target instanceof HTMLElement && target.isConnected && target.matches(":popover-open")) {
      place(target);
    }
  }
});
let installed = false;

/** 装上定位行为（幂等；只在 document / window 上挂一次）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("beforetoggle", onBeforeToggle, true);
    document.addEventListener("toggle", onToggle, true);
    document.addEventListener("keydown", onMenuKey);
    window.addEventListener("resize", repositionAll, { passive: true });
    window.addEventListener("scroll", repositionAll, { passive: true, capture: true });
  }

  // 首次加载和增强导航结束时，也接管事件监听前已打开的浮层。
  repositionAll();
  for (const panel of document.querySelectorAll<HTMLElement>(`${PANEL}:popover-open`)) {
    positionOpenPanel(panel);
  }
}

function onBeforeToggle(event: Event): void {
  const panel = event.target;
  if (!(panel instanceof HTMLElement) || !panel.matches(PANEL)) return;
  const state = (event as ToggleEvent).newState;
  if (state === "open") {
    // beforetoggle 时还没进顶层。下一帧在绘制前读取实际尺寸，不等异步 toggle 才定位。
    requestAnimationFrame(() => {
      if (panel.isConnected && panel.matches(":popover-open")) positionOpenPanel(panel);
    });
  } else if (state === "closed") {
    forget(panel);
  }
}

function onToggle(event: Event): void {
  const panel = event.target;
  if (!(panel instanceof HTMLElement) || !panel.matches(PANEL)) return;

  const state = (event as Event & { newState?: unknown }).newState;
  if (state === "open") {
    positionOpenPanel(panel);
  } else {
    forget(panel);
  }
}

function positionOpenPanel(panel: HTMLElement, focusLast = false): void {
  const opening = !open.has(panel);
  if (opening) {
    open.add(panel);
    dynamicPanelSize?.observe(panel);
  }
  place(panel);
  if (opening && panel.matches(MENU)) {
    const items = menuItems(panel);
    (focusLast ? items.at(-1) : items[0])?.focus({ preventScroll: true });
  }
}

function forget(panel: HTMLElement): void {
  open.delete(panel);
  dynamicPanelSize?.unobserve(panel);
  delete panel.dataset["placement"];
}

function repositionAll(): void {
  for (const panel of [...open]) {
    if (panel.isConnected && panel.matches(":popover-open")) {
      place(panel);
      continue;
    }

    forget(panel);
  }
}

function menuItems(panel: HTMLElement): HTMLElement[] {
  return [...panel.querySelectorAll<HTMLElement>('[role^="menuitem"]')]
    .filter((item) => !item.matches(':disabled, [aria-disabled="true"]') && item.getClientRects().length > 0);
}

function onMenuKey(event: KeyboardEvent): void {
  if (event.defaultPrevented || event.altKey || event.ctrlKey || event.metaKey) return;
  const down = event.key === "ArrowDown";
  const up = event.key === "ArrowUp";
  const trigger = closestFrom(event.target, "button[popovertarget]");
  const panel = trigger
    ? document.getElementById(trigger.getAttribute("popovertarget") ?? "")
    : closestFrom(event.target, MENU);
  if (!panel?.matches(MENU)) return;

  if (!panel.matches(":popover-open")) {
    if (!trigger || (!down && !up)) return;
    event.preventDefault();
    trigger.click();
    if (panel.matches(":popover-open")) positionOpenPanel(panel, up);
    return;
  }

  if (event.key === "Escape" || event.key === "Tab") {
    panel.hidePopover();
    findAnchor(panel)?.focus({ preventScroll: true });
    if (event.key === "Escape") event.preventDefault();
    return;
  }

  const items = menuItems(panel);
  if (!items.length) return;
  const current = items.findIndex((item) => item.contains(event.target as Node));
  let index: number;
  if (event.key === "Home") index = 0;
  else if (event.key === "End") index = items.length - 1;
  else if (down) index = (current + 1) % items.length;
  else if (up) index = current <= 0 ? items.length - 1 : current - 1;
  else return;
  event.preventDefault();
  items[index]?.focus({ preventScroll: true });
}

function place(panel: HTMLElement): void {
  const anchor = findAnchor(panel);
  if (anchor === null) {
    return;
  }

  const a = anchor.getBoundingClientRect();
  const p = panel.getBoundingClientRect();
  const viewportWidth = document.documentElement.clientWidth;
  const viewportHeight = document.documentElement.clientHeight;
  const side = panel.dataset["npSide"];
  if (side === "left" || side === "right") {
    const left = side === "left" ? a.left - GAP - p.width : a.right + GAP;
    if (side === "left" ? left >= EDGE : left + p.width <= viewportWidth - EDGE) {
      panel.style.left = `${Math.round(left)}px`;
      panel.style.top = `${Math.round(clamp(a.top, EDGE, viewportHeight - p.height - EDGE))}px`;
      panel.dataset["placement"] = side;
      return;
    }
  }

  let top = a.bottom + GAP;
  let placement = "bottom";
  const above = a.top - GAP - p.height;
  if (top + p.height > viewportHeight - EDGE && above >= EDGE) {
    top = above;
    placement = "top";
  }

  const alignEnd = panel.dataset["npAlign"] === "end";
  let left = alignEnd ? a.right - p.width : a.left;

  left = clamp(left, EDGE, viewportWidth - p.width - EDGE);
  top = clamp(top, EDGE, viewportHeight - p.height - EDGE);

  panel.style.left = `${Math.round(left)}px`;
  panel.style.top = `${Math.round(top)}px`;
  panel.dataset["placement"] = placement;
}

function clamp(value: number, min: number, max: number): number {
  return max < min ? min : Math.min(Math.max(value, min), max);
}

function findAnchor(panel: HTMLElement): HTMLElement | null {
  const id = panel.dataset["npAnchor"];
  if (id !== undefined && id.length > 0) {
    const byId = document.getElementById(id);
    if (byId !== null) {
      return byId;
    }
  }

  if (panel.id.length > 0) {
    return document.querySelector<HTMLElement>(`[popovertarget="${CSS.escape(panel.id)}"]`);
  }

  return null;
}
