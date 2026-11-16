// 原生 popover 的定位。挂载：[popover][data-np-anchor]（下拉菜单、气泡），可选 data-np-align="end" 右对齐。
// 锚点取 data-np-anchor 指的按钮 id，没有就找 [popovertarget="<本元素 id>"]。打开时放在锚点下方 6px，
// 越界就翻到上方或贴边，并把实际方向写进 data-placement（箭头靠 CSS 认这个属性）。窗口 resize / scroll 时重算。

import { closestFrom } from "./util";

/** 浮层与锚点的间距。 */
const GAP = 6;

/** 离视口边的最小留白。 */
const EDGE = 8;

const open = new Set<HTMLElement>();
let installed = false;

/** 装上定位行为（幂等；只在 document / window 上挂一次）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  // toggle 不冒泡，用捕获阶段在 document 上收
  document.addEventListener("toggle", onToggle, true);
  window.addEventListener("resize", repositionAll, { passive: true });
  window.addEventListener("scroll", repositionAll, { passive: true, capture: true });
}

function onToggle(event: Event): void {
  const panel = closestFrom(event.target, "[popover][data-np-anchor]");
  if (panel === null) {
    return;
  }

  const state = (event as Event & { newState?: unknown }).newState;
  if (state === "open") {
    open.add(panel);
    place(panel);
    return;
  }

  open.delete(panel);
}

function repositionAll(): void {
  for (const panel of [...open]) {
    if (panel.isConnected && panel.matches(":popover-open")) {
      place(panel);
      continue;
    }

    open.delete(panel);
  }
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
  if (panel.dataset["npSide"] === "left" && a.left - GAP - p.width >= EDGE) {
    panel.style.left = `${Math.round(a.left - GAP - p.width)}px`;
    panel.style.top = `${Math.round(clamp(a.top, EDGE, viewportHeight - p.height - EDGE))}px`;
    panel.dataset["placement"] = "left";
    return;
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
