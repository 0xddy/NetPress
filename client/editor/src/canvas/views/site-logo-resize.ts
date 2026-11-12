import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import type { EditorView } from "prosemirror-view";
import { blockTarget, setBlockMarkup } from "../blocks";
import { siteLogoHasResizableAlignment, siteLogoResizeQuery, siteLogoSizeEditable, siteLogoWidthBounds } from "../site-logo";
import { el } from "./chrome";
import "./image-resize.css";

/** 站点标志的尺寸属于当前区块，拖动只更新预览，松手才提交宽度。 */
export function attachSiteLogoResize(view: EditorView, expected: Node, frame: HTMLElement, img: HTMLImageElement) {
  const win = frame.ownerDocument.defaultView;
  if (!win || !siteLogoHasResizableAlignment(expected)) return () => {};
  const viewport = win.matchMedia?.(siteLogoResizeQuery);
  const layer = el("span", "npe-site-logo-resize");
  layer.hidden = true;
  frame.append(layer);
  let cancelDrag: (() => void) | undefined;

  const shape = () => siteLogoWidthBounds(img.naturalWidth, img.naturalHeight);
  const canResize = () => {
    const target = blockTarget(view.state);
    return !view.isDestroyed && view.editable && frame.isConnected && (viewport?.matches ?? win.innerWidth >= 782) &&
      target?.node === expected && siteLogoSizeEditable(view.state, target.pos, expected);
  };
  const commit = (width: number) => {
    const target = blockTarget(view.state);
    if (!target || !canResize() || width === expected.attrs.width) return;
    view.dispatch(setBlockMarkup(closeHistory(view.state.tr), target.pos, { ...expected.attrs, width }));
  };
  const align = expected.attrs.align;
  const horizontalSide = () => {
    const rtl = win.getComputedStyle(frame.isConnected ? frame : view.dom).direction === "rtl";
    return align === "right" || (rtl && align !== "left") ? "left" : "right";
  };
  const handles = (align === "center" ? ["left", "right", "bottom"] : [horizontalSide(), "bottom"]).map((side) => {
    const handle = el("button");
    handle.type = "button";
    handle.dataset.side = side;
    handle.setAttribute("role", "slider");
    handle.setAttribute("aria-label", side === "bottom" ? __("Spacer.Height") : __("SiteLogo.Width"));
    handle.setAttribute("aria-orientation", side === "bottom" ? "vertical" : "horizontal");
    layer.append(handle);
    return handle;
  });
  const sync = () => {
    const bounds = shape();
    layer.hidden = !bounds || !canResize();
    if (!bounds) return;
    if (align !== "center") handles[0]!.dataset.side = horizontalSide();
    const rect = img.getBoundingClientRect();
    for (const handle of handles) {
      const side = handle.dataset.side;
      const divisor = side === "bottom" ? bounds.ratio : 1;
      handle.className = `npe-site-logo-resize__handle npe-image-resize__handle npe-image-resize__handle--${side}`;
      handle.setAttribute("aria-valuemin", String(Math.floor(bounds.min / divisor)));
      handle.setAttribute("aria-valuemax", String(Math.ceil(bounds.max / divisor)));
      handle.setAttribute("aria-valuenow", String(Math.round(side === "bottom" ? rect.height : rect.width)));
    }
  };
  for (const handle of handles) {
    handle.onmousedown = (event) => { event.preventDefault(); event.stopPropagation(); };
    handle.onpointerdown = (event) => {
      const bounds = shape();
      if (event.button !== 0 || !event.isPrimary || !bounds || !canResize()) return;
      event.preventDefault();
      event.stopPropagation();
      cancelDrag?.();
      const { pointerId, clientX, clientY } = event;
      const side = handle.dataset.side;
      const previous = img.style.width;
      const start = Math.round(img.getBoundingClientRect().width);
      let width = start;
      handle.setPointerCapture(pointerId);
      const stop = () => {
        cancelDrag = undefined;
        handle.removeEventListener("pointermove", move);
        handle.removeEventListener("pointerup", finish);
        handle.removeEventListener("pointercancel", stop);
        handle.removeEventListener("lostpointercapture", stop);
        win.removeEventListener("keydown", escape, true);
        if (handle.hasPointerCapture(pointerId)) handle.releasePointerCapture(pointerId);
        img.style.width = previous;
        sync();
      };
      const move = (next: PointerEvent) => {
        if (next.pointerId !== pointerId) return;
        if (!canResize()) { stop(); return; }
        const delta = side === "bottom" ? (next.clientY - clientY) * bounds.ratio :
          (next.clientX - clientX) * (side === "left" ? -1 : 1);
        width = delta === 0 ? start : Math.max(bounds.min, Math.min(bounds.max, Math.round(start + delta)));
        img.style.width = `${width}px`;
        sync();
      };
      const finish = (next: PointerEvent) => {
        if (next.pointerId !== pointerId) return;
        move(next);
        stop();
        if (width !== start) commit(width);
      };
      const escape = (key: KeyboardEvent) => {
        if (key.key !== "Escape") return;
        key.preventDefault();
        key.stopPropagation();
        stop();
      };
      cancelDrag = stop;
      handle.addEventListener("pointermove", move);
      handle.addEventListener("pointerup", finish);
      handle.addEventListener("pointercancel", stop);
      handle.addEventListener("lostpointercapture", stop);
      win.addEventListener("keydown", escape, true);
    };
    handle.onkeydown = (event) => {
      const bounds = shape();
      if (!bounds || !canResize() || !["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "Home", "End"].includes(event.key)) return;
      event.preventDefault();
      event.stopPropagation();
      const delta = (["ArrowLeft", "ArrowUp"].includes(event.key) ? -1 : 1) *
        (event.shiftKey ? 10 : 1) * (handle.dataset.side === "bottom" ? bounds.ratio : 1);
      const width = Math.round(img.getBoundingClientRect().width + delta);
      commit(event.key === "Home" ? bounds.min : event.key === "End" ? bounds.max : Math.max(bounds.min, Math.min(bounds.max, width)));
    };
  }
  const viewportChanged = () => { if (!canResize()) cancelDrag?.(); sync(); };
  const observer = typeof ResizeObserver === "undefined" ? undefined : new ResizeObserver(sync);
  observer?.observe(frame);
  img.addEventListener("load", sync);
  viewport?.addEventListener("change", viewportChanged);
  queueMicrotask(sync);
  return () => {
    cancelDrag?.();
    observer?.disconnect();
    img.removeEventListener("load", sync);
    viewport?.removeEventListener("change", viewportChanged);
    layer.remove();
  };
}
