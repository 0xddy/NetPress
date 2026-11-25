// 原生 popover 的定位。挂载：[popover][data-np-anchor]（下拉菜单、气泡），可选 data-np-align="end" 右对齐。
// 锚点取 data-np-anchor 指的按钮 id，没有就找 [popovertarget="<本元素 id>"]。data-np-side 可优先选 left 或 right，
// 默认放在锚点下方 6px，越界就翻到上方或贴边。实际方向写进 data-placement，窗口 resize / scroll 时重算。

import { closestFrom } from "./util";

/** 浮层与锚点的间距。 */
const GAP = 6;

/** 离视口边的最小留白。 */
const EDGE = 8;

/** 悬浮触发浮层的打开/关闭延迟（ms）。 */
const HOVER_OPEN_DELAY = 120;
const HOVER_CLOSE_DELAY = 180;

const PANEL = "[popover][data-np-anchor]";
const MENU = ".np-dropdown[data-np-menu-keys]";
const open = new Set<HTMLElement>();
const hoverOpened = new WeakSet<HTMLElement>();
const openTimers = new WeakMap<HTMLElement, number>();
const closeTimers = new WeakMap<HTMLElement, number>();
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
    document.addEventListener("pointerover", onHoverOver);
    document.addEventListener("pointerout", onHoverOut);
    document.addEventListener("click", onHoverClick, true);
    document.addEventListener("blazor:enhancedload", closeHoverPanels);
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
  hoverOpened.delete(panel);
  clearTimer(openTimers, panel);
  clearTimer(closeTimers, panel);
  dynamicPanelSize?.unobserve(panel);
  delete panel.dataset["placement"];
}

function clearTimer(timers: WeakMap<HTMLElement, number>, panel: HTMLElement): void {
  const id = timers.get(panel);
  if (id !== undefined) {
    window.clearTimeout(id);
    timers.delete(panel);
  }
}

function hoverTarget(target: EventTarget | null): { panel: HTMLElement; fromTrigger: boolean } | null {
  const insidePanel = closestFrom(target, `${PANEL}[data-np-hover]`);
  if (insidePanel !== null) {
    return { panel: insidePanel, fromTrigger: false };
  }

  const trigger = closestFrom(target, "button[popovertarget]:not([popovertargetaction='hide'])");
  if (trigger === null) {
    return null;
  }

  const id = trigger.getAttribute("popovertarget") ?? "";
  const targetPanel = id.length > 0 ? document.getElementById(id) : null;
  if (targetPanel !== null && targetPanel.matches(`${PANEL}[data-np-hover]`)) {
    return { panel: targetPanel, fromTrigger: true };
  }

  return null;
}

function onHoverOver(event: Event): void {
  if (event instanceof PointerEvent && event.pointerType === "touch") {
    return;
  }

  const hit = hoverTarget(event.target);
  if (hit === null) {
    return;
  }

  clearTimer(closeTimers, hit.panel);
  if (!hit.fromTrigger || hit.panel.matches(":popover-open")) {
    return;
  }

  clearTimer(openTimers, hit.panel);
  const timer = window.setTimeout(() => {
    openTimers.delete(hit.panel);
    if (hit.panel.isConnected && !hit.panel.matches(":popover-open")) {
      hoverOpened.add(hit.panel);
      hit.panel.showPopover();
    }
  }, HOVER_OPEN_DELAY);
  openTimers.set(hit.panel, timer);
}

function onHoverOut(event: Event): void {
  if (event instanceof PointerEvent && event.pointerType === "touch") {
    return;
  }

  const hit = hoverTarget(event.target);
  if (hit === null) {
    return;
  }

  const related = event instanceof MouseEvent ? event.relatedTarget : null;
  if (hoverTarget(related)?.panel === hit.panel) {
    return;
  }

  clearTimer(openTimers, hit.panel);
  if (!hoverOpened.has(hit.panel) || !hit.panel.matches(":popover-open")) {
    return;
  }

  clearTimer(closeTimers, hit.panel);
  const timer = window.setTimeout(() => {
    closeTimers.delete(hit.panel);
    if (hit.panel.isConnected && hoverOpened.has(hit.panel) && hit.panel.matches(":popover-open")) {
      hit.panel.hidePopover();
    }
  }, HOVER_CLOSE_DELAY);
  closeTimers.set(hit.panel, timer);
}

function onHoverClick(event: MouseEvent): void {
  const hit = hoverTarget(event.target);
  if (hit === null || !hit.fromTrigger) {
    return;
  }

  clearTimer(openTimers, hit.panel);
  clearTimer(closeTimers, hit.panel);
  if (hoverOpened.has(hit.panel) && hit.panel.matches(":popover-open")) {
    // 悬浮状态下点击触发按钮转为固定打开，避免刚悬浮打开就被原生切换关掉。
    event.preventDefault();
    hoverOpened.delete(hit.panel);
  }
}

function closeHoverPanels(): void {
  for (const panel of document.querySelectorAll<HTMLElement>(`${PANEL}[data-np-hover]`)) {
    clearTimer(openTimers, panel);
    clearTimer(closeTimers, panel);
    if (hoverOpened.has(panel) && panel.matches(":popover-open")) {
      panel.hidePopover();
    }
    hoverOpened.delete(panel);
  }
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
