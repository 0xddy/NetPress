/**
 * 浮层定位的小算术：把元素 / 选区的位置换算成相对某个容器的坐标（容器 position: relative，浮层 absolute）。
 */
import type { EditorView } from "prosemirror-view";

/** 相对容器的矩形。 */
export interface Rect {
  readonly top: number;
  readonly left: number;
  readonly width: number;
  readonly height: number;
}

/** 元素相对容器的矩形。 */
export function relativeRect(element: Element, container: Element): Rect {
  const a = element.getBoundingClientRect();
  const b = container.getBoundingClientRect();
  return { top: a.top - b.top, left: a.left - b.left, width: a.width, height: a.height };
}

/** 文档位置区间相对容器的矩形（行内选区：取两端坐标的包围盒）。 */
export function rangeRect(view: EditorView, from: number, to: number, container: Element): Rect {
  const a = view.coordsAtPos(from);
  const b = view.coordsAtPos(to, -1);
  const c = container.getBoundingClientRect();
  const top = Math.min(a.top, b.top) - c.top;
  const left = Math.min(a.left, b.left) - c.left;
  return {
    top,
    left,
    width: Math.max(a.right, b.right) - c.left - left,
    height: Math.max(a.bottom, b.bottom) - c.top - top,
  };
}

/** 数字 → CSS 长度（Preact 11 不再给数字自动加 px）。 */
export function px(value: number): string {
  return `${Math.round(value)}px`;
}

/** 把浮层的 left 夹在容器宽度里。 */
export function clampLeft(left: number, width: number, containerWidth: number, margin = 4): number {
  return Math.max(margin, Math.min(left, containerWidth - width - margin));
}
