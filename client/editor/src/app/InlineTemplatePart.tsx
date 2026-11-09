import { __, sprintf } from "@netpress/editor-sdk";
import { createPortal } from "preact";
import { useLayoutEffect } from "preact/hooks";
import { NodeSelection } from "prosemirror-state";
import { editedSectionId } from "../canvas/editing-mode";
import { slashKey } from "../inserter/slash";
import { nodeName } from "../schema/schema";
import { Canvas } from "./canvas/Canvas";
import type { NavigationOverlays, OverlaySession } from "./navigation-overlays";

/** 第一次点击选中引用，选中后再次点击或按 Enter 才进入部件。 */
export function useInlineTemplateParts(overlays: NavigationOverlays, enabled: boolean) {
  useLayoutEffect(() => {
    const app = overlays.root;
    const region = app.data.region;
    const parts = region?.parts;
    if (!enabled || !region?.versioned || !parts?.length) return;
    const { view } = app.store.canvas;
    let pending: HTMLElement | null = null;
    const open = (slug: string, anchor: HTMLElement) => {
      if (pending === anchor || overlays.busy) return;
      pending = anchor;
      void overlays.openPart(slug, anchor).catch((error: unknown) => {
        app.notices.notify(error instanceof Error
          ? sprintf(__("Mount.CouldNotOpenTheEditor"), error.message)
          : __("Actions.SavingFailed"), undefined, "template-part-open");
      }).finally(() => { if (pending === anchor) pending = null; });
    };
    const partAt = (target: EventTarget | null) => {
      if (!view.editable || !(target instanceof Element) ||
        target.closest(".npe-plugin__inline, button, input, textarea, select")) return null;
      const reference = target.closest<HTMLElement>('.npe-plugin[data-block="core/template-part"]');
      const anchor = reference?.querySelector<HTMLElement>(":scope > .npe-plugin__inline");
      if (!reference || !anchor) return null;
      const pos = view.posAtDOM(reference, 0);
      const node = view.state.doc.nodeAt(pos);
      if (node?.type.name !== nodeName("core/template-part") || !NodeSelection.isSelectable(node) ||
        !parts.some((part) => part.name === node.attrs.slug)) return null;
      return { pos, reference, anchor, slug: String(node.attrs.slug) };
    };
    const onMouseDown = (event: MouseEvent) => {
      if (event.button !== 0 || !(event.target instanceof Element) ||
        event.target.closest(".npe-plugin__inline")) return;
      if (overlays.inlineAnchor) overlays.close();
      const part = partAt(event.target);
      if (pending && pending !== part?.anchor) {
        overlays.close();
        pending = null;
      }
      if (!part) return;
      event.preventDefault();
      event.stopPropagation();
    };
    const onClick = (event: MouseEvent) => {
      if (event.button !== 0) return;
      const part = partAt(event.target);
      if (!part) return;
      event.preventDefault();
      event.stopPropagation();
      const { selection } = view.state;
      if ((view.hasFocus() || view.dom.ownerDocument.activeElement === part.reference) &&
        selection instanceof NodeSelection && selection.from === part.pos) {
        open(part.slug, part.anchor);
      } else {
        view.focus();
        // 鼠标放开后再同步选区，避免浏览器将文末引用的选区改回正文光标。
        view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, part.pos)));
      }
    };
    const onKey = (event: KeyboardEvent) => {
      const { selection } = view.state;
      const reference = selection instanceof NodeSelection ? view.nodeDOM(selection.from) : null;
      if ((event.target !== view.dom && event.target !== reference) || event.isComposing || !view.editable) return;
      if (pending && event.key !== "Enter") {
        overlays.close();
        pending = null;
        if (event.key === "Escape") {
          event.preventDefault();
          return;
        }
      }
      if (event.key !== "Enter" || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
      if (!(selection instanceof NodeSelection) || selection.node.type.name !== nodeName("core/template-part") ||
        !parts.some((part) => part.name === selection.node.attrs.slug)) return;
      const anchor = reference instanceof HTMLElement
        ? reference.querySelector<HTMLElement>(":scope > .npe-plugin__inline") : null;
      if (!anchor) return;
      event.preventDefault();
      event.stopPropagation();
      open(String(selection.node.attrs.slug), anchor);
    };
    const unsubscribe = app.store.subscribe((transaction) => {
      if (!transaction) return;
      // 浏览器在处理文末原子块的选区时可能短暂把光标移回正文。
      // 取消加载由真实键鼠输入或正文更改决定。
      if (pending && transaction.docChanged) {
        overlays.close();
        pending = null;
      } else if (overlays.inlineAnchor && !overlays.inlineAnchor.isConnected) {
        overlays.close();
      }
    });
    view.dom.addEventListener("mousedown", onMouseDown, true);
    view.dom.addEventListener("click", onClick, true);
    view.dom.addEventListener("keydown", onKey, true);
    return () => {
      view.dom.removeEventListener("mousedown", onMouseDown, true);
      view.dom.removeEventListener("click", onClick, true);
      view.dom.removeEventListener("keydown", onKey, true);
      unsubscribe();
    };
  }, [overlays, enabled]);
}

export function InlineTemplatePart({ overlays, session, anchor, paused }: {
  readonly overlays: NavigationOverlays;
  readonly session: OverlaySession;
  readonly anchor: HTMLElement;
  readonly paused: boolean;
}) {
  useLayoutEffect(() => {
    if (paused || !overlays.focusInlineCanvas) return;
    const frame = requestAnimationFrame(() => session.store.canvas.view.focus());
    return () => cancelAnimationFrame(frame);
  }, [anchor, overlays, paused, session]);
  return createPortal(
    <div data-template-part-inline={session.part?.name} onKeyDownCapture={(event) => {
      const view = session.store.canvas.view;
      if (event.key !== "Escape" || event.target !== view.dom || event.defaultPrevented ||
        event.isComposing || view.composing || view.dragging || slashKey.getState(view.state)?.active ||
        editedSectionId(view.state)) return;
      const ui = session.app.ui.get();
      if (ui.modal || ui.publishPanel || ui.lockBlockId || ui.renameBlockId || ui.visibilityBlockIds) return;
      event.preventDefault();
      event.stopPropagation();
      overlays.close(true);
    }}>
      <Canvas canvasHost={session.host} inlinePart />
    </div>,
    anchor,
  );
}
