/** 拖动只投影宽度，完成后写一次父文档历史。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { EditorView } from "prosemirror-view";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../../bindings/service";
import { findById } from "../../serialize/ids";
import { blockTarget, setBlockAttrs } from "../blocks";

export function attachSearchResize(view: EditorView, expected: Node, root: HTMLElement, inner: HTMLElement): () => void {
  const handle = document.createElement("button");
  handle.type = "button"; handle.className = "npe-search-resize";
  handle.setAttribute("role", "slider"); handle.setAttribute("aria-label", __("SearchBlock.Resize"));
  handle.setAttribute("aria-orientation", "horizontal"); handle.setAttribute("aria-valuemin", "220");
  root.append(handle);
  let disposed = false;
  let cancelDrag: (() => void) | undefined;
  const allowed = () => !disposed && !view.isDestroyed && view.editable && root.isConnected &&
    expected.attrs.buttonPosition !== "button-only" && findById(view.state.doc, String(expected.attrs.id))?.node === expected &&
    blockTarget(view.state)?.node === expected && !bindingsOf(expected).width && !bindingsOf(expected).widthUnit;
  const measure = () => {
    if (disposed) return;
    handle.hidden = !allowed();
    const box = inner.getBoundingClientRect(), bounds = root.getBoundingClientRect();
    // 与原生一致：右对齐时从左边改变宽度，其余布局从右边改变宽度。
    const leftHandle = expected.attrs.align === "right";
    handle.dataset.side = leftHandle ? "left" : "right";
    handle.style.left = `${(leftHandle ? box.left : box.right) - bounds.left}px`;
    handle.style.top = `${box.top - bounds.top + box.height / 2}px`;
    handle.setAttribute("aria-valuenow", String(Math.round(box.width)));
  };
  const commit = (width: number) => {
    if (!allowed() || expected.attrs.width === width && expected.attrs.widthUnit === "px") return;
    setBlockAttrs({ width, widthUnit: "px" })(view.state, tr => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  handle.onmousedown = event => { event.preventDefault(); event.stopPropagation(); };
  handle.onpointerdown = event => {
    if (event.button !== 0 || !allowed()) return;
    event.preventDefault(); event.stopPropagation(); cancelDrag?.();
    const original = inner.style.width;
    const start = inner.getBoundingClientRect().width || Number(expected.attrs.width) || 350;
    const direction = handle.dataset.side === "left" ? -1 : 1;
    let width = Math.max(220, Math.round(start));
    handle.setPointerCapture?.(event.pointerId);
    const stop = () => {
      window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", up);
      window.removeEventListener("pointercancel", cancel); window.removeEventListener("keydown", escape);
      if (handle.hasPointerCapture?.(event.pointerId)) handle.releasePointerCapture(event.pointerId);
      inner.style.width = original; cancelDrag = undefined; measure();
    };
    const move = (next: PointerEvent) => {
      if (next.pointerId !== event.pointerId) return;
      if (!allowed()) { stop(); return; }
      width = Math.max(220, Math.round(start + (next.clientX - event.clientX) * direction));
      inner.style.width = `${width}px`; measure();
    };
    const up = (next: PointerEvent) => { if (next.pointerId !== event.pointerId) return; move(next); stop(); commit(width); };
    const cancel = (next: PointerEvent) => { if (next.pointerId === event.pointerId) stop(); };
    const escape = (next: KeyboardEvent) => { if (next.key === "Escape") { next.preventDefault(); stop(); } };
    cancelDrag = stop;
    window.addEventListener("pointermove", move); window.addEventListener("pointerup", up);
    window.addEventListener("pointercancel", cancel); window.addEventListener("keydown", escape);
  };
  handle.onkeydown = event => {
    if (!allowed() || !["ArrowLeft", "ArrowRight", "Home"].includes(event.key)) return;
    event.preventDefault(); event.stopPropagation();
    const direction = handle.dataset.side === "left" ? -1 : 1;
    commit(event.key === "Home" ? 220 : Math.max(220, Math.round(inner.getBoundingClientRect().width || 350) +
      (event.key === "ArrowLeft" ? -1 : 1) * direction * (event.shiftKey ? 10 : 1)));
  };
  const observer = typeof ResizeObserver === "undefined" ? undefined : new ResizeObserver(measure);
  observer?.observe(inner); observer?.observe(root);
  window.addEventListener("resize", measure); queueMicrotask(measure);
  return () => { cancelDrag?.(); disposed = true; observer?.disconnect(); window.removeEventListener("resize", measure); handle.onpointerdown = handle.onmousedown = handle.onkeydown = null; handle.remove(); };
}
