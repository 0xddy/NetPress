/**
 * 位置动画沿用 WordPress 的临界阻尼弹簧（质量 5、刚度 2000、阻尼 200）。
 * 以区块 ID 对照事务前后的画布坐标，只给实际发生位移的元素播放动画。
 */
import type { Command } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { moveBlocks } from "./blocks";

export const ANIMATION_THRESHOLD = 200;

interface Position {
  readonly x: number;
  readonly y: number;
}

const running = new WeakMap<HTMLElement, { cancel(): void }>();

/** 区段上方的操作层需要在移动动画结束前跟随它的显示位置。 */
export function isBlockMoving(element: HTMLElement): boolean {
  return running.has(element);
}

/** 同参考站逐显示帧取整，避免 Web Animations 在两帧间插值出小数像素。 */
export function animatePosition(element: HTMLElement, x: number, y: number): () => void {
  running.get(element)?.cancel();
  x = Math.round(x);
  y = Math.round(y);
  // 加法合成保留区块作者的 translate；暂停时间轴，由 rAF 更新整数位移。
  const initial = { translate: `${x}px ${y}px` };
  const animation = element.animate([initial, initial], {
    duration: 1,
    composite: "add",
    fill: "both",
  });
  animation.pause();
  animation.currentTime = 0;
  const effect = animation.effect as KeyframeEffect;
  const start = performance.now();
  let frame = 0;
  const controller = {
    cancel() {
      cancelAnimationFrame(frame);
      animation.cancel();
      if (running.get(element) === controller) running.delete(element);
    },
  };
  const tick = (now: number) => {
    const t = Math.max(0, now - start) / 1000;
    // mass=5、tension=2000、friction=200 是临界阻尼，解析解无时间步长误差。
    const factor = (1 + 20 * t) * Math.exp(-20 * t);
    const dx = Math.round(x * factor);
    const dy = Math.round(y * factor);
    if (dx === 0 && dy === 0) {
      controller.cancel();
      return;
    }
    const value = { translate: `${dx}px ${dy}px` };
    effect.setKeyframes([value, value]);
    frame = requestAnimationFrame(tick);
  };
  running.set(element, controller);
  tick(start);
  return () => controller.cancel();
}

/** 画布与列表共用全篇区块数、打字和减少动态效果的限制。 */
export function canAnimateMove(view: EditorView): boolean {
  if (
    typeof HTMLElement.prototype.animate !== "function" ||
    view.composing ||
    view.dom.closest(".is-typing") ||
    window.matchMedia?.("(prefers-reduced-motion: reduce)").matches
  )
    return false;
  let count = 0;
  view.state.doc.descendants((node) => {
    if (typeof node.attrs.id === "string") count++;
    return count <= ANIMATION_THRESHOLD && !node.isTextblock;
  });
  return count <= ANIMATION_THRESHOLD;
}

/** 先统计区块，再读取布局；超出数量限制时跳过整篇文档的测量。 */
function elements(view: EditorView): Map<string, HTMLElement> | null {
  const positions = new Map<string, number>();
  view.state.doc.descendants((node, pos) => {
    if (typeof node.attrs.id === "string" && positions.size <= ANIMATION_THRESHOLD)
      positions.set(node.attrs.id, pos);
    return positions.size <= ANIMATION_THRESHOLD && !node.isTextblock;
  });
  if (positions.size > ANIMATION_THRESHOLD) return null;
  const found = new Map<string, HTMLElement>();
  for (const [id, pos] of positions) {
    const element = view.nodeDOM(pos);
    if (element instanceof HTMLElement) found.set(id, element);
  }
  return found;
}

function position(element: HTMLElement, origin: DOMRect): Position {
  const rect = element.getBoundingClientRect();
  return { x: rect.left - origin.left, y: rect.top - origin.top };
}

export function captureMove(view: EditorView): Map<string, Position> | null {
  if (!canAnimateMove(view)) return null;
  const blocks = elements(view);
  if (!blocks) return null;
  const before = new Map<string, Position>();
  const origin = view.dom.getBoundingClientRect();
  for (const [id, element] of blocks) before.set(id, position(element, origin));
  // 连续移动从屏幕上当下的位置起步，测完再取消上一次动画。
  for (const element of blocks.values()) running.get(element)?.cancel();
  return before;
}

export function animateMove(view: EditorView, before: Map<string, Position> | null): void {
  if (!before?.size) return;
  const blocks = elements(view);
  if (!blocks) return;
  const origin = view.dom.getBoundingClientRect();
  const deltas = new Map<HTMLElement, Position>();
  for (const [id, element] of blocks) {
    const was = before.get(id);
    if (!was) continue;
    const now = position(element, origin);
    deltas.set(element, { x: was.x - now.x, y: was.y - now.y });
  }
  for (const [element, delta] of deltas) {
    // 孩子已随父块一起移动；只补它相对新父块的额外位移。
    let parent = element.parentElement;
    while (parent && parent !== view.dom && !deltas.has(parent)) parent = parent.parentElement;
    const inherited = parent && deltas.get(parent);
    const x = delta.x - (inherited?.x ?? 0);
    const y = delta.y - (inherited?.y ?? 0);
    if (Math.abs(x) < 1 && Math.abs(y) < 1) continue;
    animatePosition(element, x, y);
  }
}

/** 工具栏和快捷键移动与拖放使用同一组测量和动效。 */
export function moveBlocksAnimated(dir: -1 | 1): Command {
  const move = moveBlocks(dir);
  return (state, dispatch, view) => {
    if (!view || !dispatch) return move(state, dispatch, view);
    return move(
      state,
      (tr) => {
        const before = captureMove(view);
        dispatch(tr);
        animateMove(view, before);
      },
      view,
    );
  };
}
