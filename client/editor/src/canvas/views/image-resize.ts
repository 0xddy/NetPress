import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { EditorView } from "prosemirror-view";
import { imageAspectRatio } from "../../schema/dimensions";
import { findById } from "../../serialize/ids";
import { setImageDimensions } from "../image-dimensions";
import "./image-resize.css";

/** 普通图片与绑定预览共用的比例锁定手柄；拖动只预览，结束后提交一次历史。 */
export function attachImageResize(
  view: EditorView,
  expected: Node,
  root: HTMLElement,
  img: HTMLImageElement,
): () => void {
  const id = String(expected.attrs.id);
  const located = findById(view.state.doc, id);
  if (
    !located ||
    !view.editable ||
    expected.attrs.align === "wide" ||
    expected.attrs.align === "full"
  )
    return () => {};
  const parent = view.state.doc.resolve(located.pos).parent;
  if (parent.type.name === "core_gallery" || ["flex", "grid"].includes(parent.attrs.layout?.type))
    return () => {};
  if (
    !setImageDimensions(expected, { width: null, height: null, aspectRatio: null })(
      view.state,
      undefined,
      view,
    )
  )
    return () => {};
  const overlay = document.createElement("div");
  overlay.className = "npe-image-resize";
  overlay.contentEditable = "false";
  root.classList.add("npe-image-resizable");
  root.append(overlay);
  let disposed = false;
  let cancelDrag: (() => void) | undefined;
  const viewport = window.matchMedia?.("(min-width: 782px)");
  const canResize = () => (viewport?.matches ?? window.innerWidth >= 782) &&
    setImageDimensions(expected, { width: null, height: null, aspectRatio: null })(view.state, undefined, view);
  const align = expected.attrs.align;
  // 初次构造节点时 root 尚未挂载；挂载后的测量还会按实际继承方向校正。
  const horizontalSide = () => {
    const rtl = getComputedStyle(root.isConnected ? root : view.dom).direction === "rtl";
    return align === "right" || (rtl && align !== "left") ? "left" : "right";
  };
  const sides = align === "center" ? ["left", "right", "bottom"] : [horizontalSide(), "bottom"];
  const handles: HTMLButtonElement[] = [];
  const measure = () => {
    if (disposed) return;
    const horizontal = handles[0];
    if (align !== "center" && horizontal) {
      const side = horizontalSide();
      horizontal.className = `npe-image-resize__handle npe-image-resize__handle--${side}`;
      horizontal.dataset.side = side;
    }
    const rect = img.getBoundingClientRect(),
      bounds = root.getBoundingClientRect();
    overlay.style.left = `${rect.left - bounds.left - root.clientLeft + root.scrollLeft}px`;
    overlay.style.top = `${rect.top - bounds.top - root.clientTop + root.scrollTop}px`;
    overlay.style.width = `${rect.width}px`;
    overlay.style.height = `${rect.height}px`;
    overlay.hidden = !canResize() || !rect.width || !rect.height || !img.naturalWidth;
    const shape = geometry();
    for (const handle of handles) {
      const divisor = handle.dataset.side === "bottom" ? shape.ratio : 1;
      handle.setAttribute("aria-valuemin", String(Math.round(shape.min / divisor)));
      handle.setAttribute("aria-valuemax", String(Math.round(shape.max / divisor)));
      handle.setAttribute(
        "aria-valuenow",
        String(Math.round(handle.dataset.side === "bottom" ? rect.height : rect.width)),
      );
    }
  };
  const geometry = () => {
    const rect = img.getBoundingClientRect();
    const explicitRatio = imageAspectRatio(expected.attrs.aspectRatio)?.split("/").map(Number);
    const natural = img.naturalWidth / img.naturalHeight;
    const ratio = explicitRatio
      ? explicitRatio[0]! / (explicitRatio[1] ?? 1)
      : rect.width / rect.height || natural || 1;
    const min = img.naturalWidth < img.naturalHeight ? 20 : 20 * ratio;
    const container = root.clientWidth || view.dom.clientWidth;
    const max = Math.max(min, container || rect.width * 2.5);
    return { rect, ratio, natural, min, max, container };
  };
  const commit = (width: number, shape: ReturnType<typeof geometry>) => {
    if (disposed || !view.editable || !img.isConnected) return;
    const live = findById(view.state.doc, id);
    if (!live || live.node.attrs !== expected.attrs) return;
    const maximum =
      shape.container > 0 &&
      img.naturalWidth >= shape.container &&
      Math.abs(width - shape.container) < 10;
    const patch = maximum
      ? { width: null, height: null }
      : {
          width: `${Math.round(width)}px`,
          height: "auto",
          aspectRatio: shape.ratio === shape.natural ? null : String(shape.ratio),
        };
    setImageDimensions(expected, patch, true)(view.state, view.dispatch, view);
  };
  for (const side of sides) {
    const handle = document.createElement("button");
    handle.type = "button";
    handle.className = `npe-image-resize__handle npe-image-resize__handle--${side}`;
    handle.dataset.side = side;
    handle.setAttribute("role", "slider");
    handle.setAttribute("aria-label", side === "bottom" ? __("Spacer.Height") : __("Common.Width"));
    handle.setAttribute("aria-orientation", side === "bottom" ? "vertical" : "horizontal");
    handle.addEventListener("mousedown", (event) => {
      event.preventDefault();
      event.stopPropagation();
    });
    handle.addEventListener("pointerdown", (event) => {
      if (event.button !== 0 || disposed || !view.editable || !canResize()) return;
      const side = handle.dataset.side;
      event.preventDefault();
      event.stopPropagation();
      cancelDrag?.();
      const shape = geometry();
      if (!shape.rect.width || !shape.rect.height) return;
      handle.setPointerCapture(event.pointerId);
      const previous = img.getAttribute("style");
      let width = shape.rect.width;
      let changed = false;
      const stop = () => {
        window.removeEventListener("pointermove", move);
        window.removeEventListener("pointerup", up);
        window.removeEventListener("pointercancel", cancel);
        window.removeEventListener("keydown", escape);
        if (handle.hasPointerCapture(event.pointerId))
          handle.releasePointerCapture(event.pointerId);
        cancelDrag = undefined;
        if (previous === null) img.removeAttribute("style");
        else img.setAttribute("style", previous);
        measure();
      };
      const move = (next: PointerEvent) => {
        if (next.pointerId !== event.pointerId) return;
        // WordPress 居中图片的所有手柄均按双倍位移缩放，包括底部手柄。
        const delta =
          (side === "bottom"
            ? (next.clientY - event.clientY) * shape.ratio
            : (next.clientX - event.clientX) * (side === "left" ? -1 : 1)) *
          (align === "center" ? 2 : 1);
        width = Math.max(shape.min, Math.min(shape.max, Math.round(shape.rect.width + delta)));
        changed = width !== shape.rect.width;
        img.style.width = `${width}px`;
        img.style.height = `${width / shape.ratio}px`;
        measure();
      };
      const cancel = () => stop();
      const escape = (key: KeyboardEvent) => {
        if (key.key === "Escape") {
          key.preventDefault();
          cancel();
        }
      };
      const up = (next: PointerEvent) => {
        if (next.pointerId !== event.pointerId) return;
        move(next);
        stop();
        if (changed) commit(width, shape);
      };
      cancelDrag = cancel;
      window.addEventListener("pointermove", move);
      window.addEventListener("pointerup", up);
      window.addEventListener("pointercancel", cancel);
      window.addEventListener("keydown", escape);
    });
    handle.addEventListener("keydown", (event) => {
      if (disposed || !view.editable || !canResize()) return;
      if (!["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "Home", "End"].includes(event.key))
        return;
      event.preventDefault();
      event.stopPropagation();
      const shape = geometry();
      const delta =
        (event.key === "ArrowLeft" || event.key === "ArrowUp" ? -1 : 1) *
        (event.shiftKey ? 10 : 1) *
        (side === "bottom" ? shape.ratio : 1);
      const width =
        event.key === "Home"
          ? shape.min
          : event.key === "End"
            ? shape.max
            : Math.max(shape.min, Math.min(shape.max, shape.rect.width + delta));
      commit(width, shape);
    });
    handles.push(handle);
    overlay.append(handle);
  }
  img.addEventListener("load", measure);
  // 进入手机断点时撤销尚未提交的预览，重新放大视口后可直接继续编辑。
  const viewportChanged = () => {
    if (!canResize()) cancelDrag?.();
    measure();
  };
  viewport?.addEventListener("change", viewportChanged);
  const observer = typeof ResizeObserver === "undefined" ? undefined : new ResizeObserver(measure);
  observer?.observe(img);
  observer?.observe(root);
  queueMicrotask(measure);
  return () => {
    cancelDrag?.();
    disposed = true;
    observer?.disconnect();
    img.removeEventListener("load", measure);
    viewport?.removeEventListener("change", viewportChanged);
    overlay.remove();
    root.classList.remove("npe-image-resizable");
  };
}
