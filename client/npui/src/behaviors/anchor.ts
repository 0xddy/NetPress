// 原生 popover 的定位。挂载：[popover][data-np-anchor]（下拉菜单、气泡），可选 data-np-align="end" 右对齐。
// 锚点取 data-np-anchor 指的按钮 id，没有就找 [popovertarget="<本元素 id>"]。data-np-side 可优先选 left 或 right，
// 默认放在锚点下方 6px，越界就翻到上方或贴边。实际方向写进 data-placement，窗口 resize / scroll 时重算。

import { closestFrom } from "./util";

/** 浮层与锚点的间距。 */
const GAP = 6;

/** 离视口边的最小留白。 */
const EDGE = 8;

const open = new Set<HTMLElement>();
// 取色器切换颜色格式后可能改变弹层高度。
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
    if (panel.hasAttribute("data-np-style-color-picker")) {
      dynamicPanelSize?.observe(panel);
    }
    return;
  }

  open.delete(panel);
  dynamicPanelSize?.unobserve(panel);
}

function repositionAll(): void {
  for (const panel of [...open]) {
    if (panel.isConnected && panel.matches(":popover-open")) {
      place(panel);
      continue;
    }

    open.delete(panel);
    dynamicPanelSize?.unobserve(panel);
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
