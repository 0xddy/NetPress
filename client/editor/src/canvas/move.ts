/**
 * 区块移动的位移动画（照 WordPress 的 useMovingAnimation）：移动前记下每个顶层区块的位置，
 * 移动后把它们先按差值挪回原处，再用弹簧（mass 5、tension 2000、friction 200）收回 0。
 * 区块多于 200 个、正在打字、或系统要求减少动效时不做（同 WP 的三个开关）。
 */
import type { Command } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { moveBlocks } from "./blocks";

/** 超过这么多个区块就不做动画（同 WP 的 BLOCK_ANIMATION_THRESHOLD）。 */
export const ANIMATION_THRESHOLD = 200;

/** 弹簧参数（同 WP：mass 5、tension 2000、friction 200）。 */
const MASS = 5;
const TENSION = 2000;
const FRICTION = 200;

/** 一帧最多按这么长算（切后台回来时别跳一大步）。 */
const MAX_STEP = 1 / 30;

/** 停下来的阈值：位移与速度都小于它就归零。 */
const REST = 0.5;

/** 系统要求减少动效吗。 */
function reduceMotion(): boolean {
  return typeof window.matchMedia === "function"
    ? window.matchMedia("(prefers-reduced-motion: reduce)").matches
    : false;
}

/** 顶层区块的 id → 当前纵向位置。 */
function capture(view: EditorView): Map<string, number> {
  const tops = new Map<string, number>();
  view.state.doc.forEach((node, offset) => {
    const id = node.attrs.id;
    if (typeof id !== "string" || id === "") return;
    const dom = view.nodeDOM(offset);
    if (dom instanceof HTMLElement) tops.set(id, dom.getBoundingClientRect().top);
  });
  return tops;
}

/** 一个元素的弹簧归位。 */
function spring(element: HTMLElement, offset: number): void {
  let x = offset;
  let v = 0;
  let last = 0;
  const step = (now: number) => {
    const dt = last === 0 ? 1 / 60 : Math.min((now - last) / 1000, MAX_STEP);
    last = now;
    // 显式欧拉：a = (-k·x - c·v) / m
    const a = (-TENSION * x - FRICTION * v) / MASS;
    v += a * dt;
    x += v * dt;
    if (Math.abs(x) < REST && Math.abs(v) < REST) {
      element.style.transform = "";
      element.style.willChange = "";
      return;
    }
    element.style.transform = `translate3d(0, ${x.toFixed(2)}px, 0)`;
    requestAnimationFrame(step);
  };
  element.style.willChange = "transform";
  element.style.transform = `translate3d(0, ${x.toFixed(2)}px, 0)`;
  requestAnimationFrame(step);
}

/** 按移动前的位置把动画补上（移动已经做完、DOM 已经更新）。 */
export function animateMove(view: EditorView, before: Map<string, number>): void {
  if (before.size === 0) return;
  view.state.doc.forEach((node, offset) => {
    const id = node.attrs.id;
    if (typeof id !== "string") return;
    const was = before.get(id);
    if (was === undefined) return;
    const dom = view.nodeDOM(offset);
    if (!(dom instanceof HTMLElement)) return;
    const offsetY = was - dom.getBoundingClientRect().top;
    if (Math.abs(offsetY) < 1) return;
    spring(dom, offsetY);
  });
}

/** 这次移动要不要做动画。 */
function shouldAnimate(view: EditorView): boolean {
  if (reduceMotion()) return false;
  if (view.state.doc.childCount > ANIMATION_THRESHOLD) return false;
  if (typeof requestAnimationFrame !== "function") return false;
  // 正在打字（外壳给画布外层挂 is-typing）：不做
  return view.dom.closest(".is-typing") === null;
}

/**
 * 上移 / 下移并带位移动画；没有视图（单测、键盘以外的调用）时退回纯命令。
 * ProseMirror 的 dispatch 是同步更新 DOM 的，所以命令返回后量到的就是移动后的位置。
 */
export function moveBlocksAnimated(dir: -1 | 1): Command {
  const move = moveBlocks(dir);
  return (state, dispatch, view) => {
    if (!view || !dispatch || !shouldAnimate(view)) return move(state, dispatch, view);
    const before = capture(view);
    if (!move(state, dispatch, view)) return false;
    animateMove(view, before);
    return true;
  };
}
