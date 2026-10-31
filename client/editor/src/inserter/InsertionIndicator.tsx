/**
 * 插入线（照 WordPress 的 block-list__insertion-point-indicator）：鼠标停在插入器的一项上时，画布里新区块要去的地方
 * 出一条 4 高、圆角 2 的主题色横线，宽同相邻区块，从中间展开（scaleX 0→1、透明度 0→1，300ms）。
 * 位置按 insertionPoint 算：两个区块之间取中线；只有前一块就贴在它下面，只有后一块就贴在它上面。
 * 画在画布的 .npe-body 里（随画布一起滚）；没有就画在编辑区的父元素里。
 */
import { createPortal } from "preact";
import { useLayoutEffect, useState } from "preact/hooks";
import type { EditorView } from "prosemirror-view";
import { insertionPoint } from "../canvas/blocks";
import type { EditorStore } from "../ui/store";

/** 线的位置（相对宿主元素）。 */
export interface IndicatorBox {
  readonly top: number;
  readonly left: number;
  readonly width: number;
}

/** 只有一边有区块时，线离那一块的距离。 */
const EDGE_GAP = 6;
/** 线高的一半。 */
const HALF = 2;

function rectOf(view: EditorView, pos: number): DOMRect | null {
  const dom = view.nodeDOM(pos);
  return dom instanceof HTMLElement ? dom.getBoundingClientRect() : null;
}

/** 算插入线的位置；放不出来给 null。 */
export function indicatorBox(
  view: EditorView,
  host: HTMLElement,
  at: number | undefined,
): IndicatorBox | null {
  const state = view.state;
  let point;
  try {
    point = insertionPoint(state, at);
  } catch {
    return null;
  }
  const $from = state.doc.resolve(point.from);
  const before = $from.nodeBefore ? rectOf(view, point.from - $from.nodeBefore.nodeSize) : null;
  const after = $from.nodeAfter ? rectOf(view, point.from) : null;
  const base = host.getBoundingClientRect();
  let y: number;
  let edge: DOMRect;
  if (before && after) {
    y = (before.bottom + after.top) / 2;
    edge = after;
  } else if (before) {
    y = before.bottom + EDGE_GAP;
    edge = before;
  } else if (after) {
    y = after.top - EDGE_GAP;
    edge = after;
  } else {
    // 空容器：画在容器中间
    const parent = $from.depth > 0 ? rectOf(view, $from.before()) : null;
    if (!parent) return null;
    y = parent.top + parent.height / 2;
    edge = parent;
  }
  return { top: y - HALF - base.top, left: edge.left - base.left, width: edge.width };
}

export interface InsertionIndicatorProps {
  readonly store: EditorStore;
  readonly at: number | undefined;
}

/** 插入线。 */
export function InsertionIndicator({ store, at }: InsertionIndicatorProps) {
  const { view } = store.canvas;
  const host = view.dom.closest<HTMLElement>(".npe-body") ?? view.dom.parentElement;
  const [box, setBox] = useState<IndicatorBox | null>(null);
  useLayoutEffect(() => {
    if (!host) return;
    setBox(indicatorBox(view, host, at));
  }, [view, host, at]);
  if (!host || !box) return null;
  return createPortal(
    <div
      class="npe-ins-indicator"
      aria-hidden="true"
      style={{ top: `${box.top}px`, left: `${box.left}px`, width: `${box.width}px` }}
    />,
    host,
  );
}
