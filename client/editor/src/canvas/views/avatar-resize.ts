/** 头像始终按正方形缩放；拖动只投影到当前图片，结束才生成一次历史。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { EditorView } from "prosemirror-view";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../../bindings/service";
import { findById } from "../../serialize/ids";
import { blockTarget, setBlockAttrs } from "../blocks";
import { blockEditingMode } from "../editing-mode";
import "./avatar.css";

export const avatarSize = (value: unknown) => Math.max(24, Math.min(240, Math.round(Number(value) || 96)));

export function attachAvatarResize(view: EditorView, expected: Node, root: HTMLElement, img: HTMLImageElement): () => void {
  const overlay = document.createElement("div");
  overlay.className = "npe-avatar-resize";
  root.append(overlay);
  let disposed = false;
  let cancelDrag: (() => void) | undefined;
  const allowed = () => {
    const target = findById(view.state.doc, String(expected.attrs.id));
    return !disposed && !view.isDestroyed && view.editable && img.isConnected && target?.node === expected &&
      blockEditingMode(view.state, target.pos) === "default" && blockTarget(view.state)?.node === expected && !bindingsOf(expected).size;
  };
  const measure = () => {
    if (disposed) return;
    const box = img.getBoundingClientRect(), bounds = root.getBoundingClientRect();
    overlay.style.cssText = `left:${box.left - bounds.left}px;top:${box.top - bounds.top}px;width:${box.width}px;height:${box.height}px`;
    overlay.hidden = !allowed();
    const side = getComputedStyle(root.isConnected ? root : view.dom).direction === "rtl" ? "left" : "right";
    horizontal.dataset.side = side;
    horizontal.className = `npe-avatar-resize__handle npe-avatar-resize__handle--${side}`;
    for (const handle of [horizontal, bottom]) handle.setAttribute("aria-valuenow", String(avatarSize(expected.attrs.size)));
  };
  const commit = (size: number) => {
    if (!allowed() || size === expected.attrs.size) return;
    setBlockAttrs({ size })(view.state, tr => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const handle = (side: string) => {
    const button = document.createElement("button");
    button.type = "button";
    button.className = `npe-avatar-resize__handle npe-avatar-resize__handle--${side}`;
    button.dataset.side = side;
    button.setAttribute("role", "slider");
    button.setAttribute("aria-label", __("Avatar.Resize"));
    button.setAttribute("aria-valuemin", "24"); button.setAttribute("aria-valuemax", "240");
    button.setAttribute("aria-orientation", side === "bottom" ? "vertical" : "horizontal");
    button.onmousedown = event => { event.preventDefault(); event.stopPropagation(); };
    button.onpointerdown = event => {
      if (event.button !== 0 || !allowed()) return;
      event.preventDefault(); event.stopPropagation(); cancelDrag?.();
      const original = img.getAttribute("style");
      const start = avatarSize(expected.attrs.size);
      const direction = button.dataset.side;
      let size = start;
      button.setPointerCapture?.(event.pointerId);
      const stop = () => {
        window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", up);
        window.removeEventListener("pointercancel", cancel); window.removeEventListener("keydown", escape);
        if (button.hasPointerCapture?.(event.pointerId)) button.releasePointerCapture(event.pointerId);
        if (original === null) img.removeAttribute("style"); else img.setAttribute("style", original);
        cancelDrag = undefined; measure();
      };
      const move = (next: PointerEvent) => {
        if (next.pointerId !== event.pointerId) return;
        if (!allowed()) { stop(); return; }
        const delta = direction === "bottom" ? next.clientY - event.clientY : (next.clientX - event.clientX) * (direction === "left" ? -1 : 1);
        size = avatarSize(start + delta);
        img.style.width = img.style.height = `${size}px`; measure();
      };
      const up = (next: PointerEvent) => { if (next.pointerId !== event.pointerId) return; move(next); stop(); commit(size); };
      const cancel = (next: PointerEvent) => { if (next.pointerId === event.pointerId) stop(); };
      const escape = (next: KeyboardEvent) => { if (next.key === "Escape") { next.preventDefault(); stop(); } };
      cancelDrag = stop;
      window.addEventListener("pointermove", move); window.addEventListener("pointerup", up);
      window.addEventListener("pointercancel", cancel); window.addEventListener("keydown", escape);
    };
    button.onkeydown = event => {
      if (!allowed() || !["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "Home", "End"].includes(event.key)) return;
      event.preventDefault(); event.stopPropagation();
      commit(event.key === "Home" ? 24 : event.key === "End" ? 240 : avatarSize(avatarSize(expected.attrs.size) +
        (["ArrowLeft", "ArrowUp"].includes(event.key) ? -1 : 1) * (event.shiftKey ? 10 : 1)));
    };
    overlay.append(button); return button;
  };
  const horizontal = handle("right"), bottom = handle("bottom");
  const observer = typeof ResizeObserver === "undefined" ? undefined : new ResizeObserver(measure);
  observer?.observe(img); observer?.observe(root);
  img.addEventListener("load", measure); window.addEventListener("resize", measure);
  queueMicrotask(measure);
  return () => { cancelDrag?.(); disposed = true; observer?.disconnect(); img.removeEventListener("load", measure); window.removeEventListener("resize", measure); for (const button of [horizontal, bottom]) { button.onpointerdown = null; button.onmousedown = null; button.onkeydown = null; } overlay.remove(); };
}
