/** 引文与脚注的独立格式栏只转交当前内嵌编辑视图。 */
import { __ } from "@netpress/editor-sdk";
import { createPortal } from "preact";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { QUOTE_FORMAT_EVENT, type QuoteFormatDetail } from "../canvas/quote-format";
import type { EditorStore } from "../ui/store";
import { BlockFormats } from "./BlockFormats";
import { popoverSlot } from "../app/components/popover-slot";
import { useToolbarRoving } from "./ToolbarParts";
import "./quote-format-toolbar.css";

export function QuoteFormatToolbar({
  store,
  enabled,
  announce,
}: {
  readonly store: EditorStore;
  readonly enabled: boolean;
  readonly announce: (text: string) => void;
}) {
  const [target, setTarget] = useState<QuoteFormatDetail | null>(null);
  const [linkRequested, setLinkRequested] = useState(false);
  const [position, setPosition] = useState<{ left: number; top: number } | null>(null);
  const root = useRef<HTMLDivElement>(null);
  const roving = useToolbarRoving(root);
  const owner = store.canvas.view;

  useEffect(() => {
    if (!enabled) {
      setTarget(null);
      setLinkRequested(false);
    }
    const update = (event: Event) => {
      if (!enabled) return;
      const detail = (event as CustomEvent<QuoteFormatDetail>).detail;
      if (detail.action === "close") {
        setTarget((current) => (current?.view === detail.view ? null : current));
        return;
      }
      if (detail.view.isDestroyed || !owner.dom.contains(detail.view.dom)) return;
      setTarget((current) => {
        if (current?.view !== detail.view) setLinkRequested(detail.action === "link");
        return { ...detail };
      });
      if (detail.action === "link") setLinkRequested(true);
    };
    owner.dom.addEventListener(QUOTE_FORMAT_EVENT, update);
    return () => owner.dom.removeEventListener(QUOTE_FORMAT_EVENT, update);
  }, [owner, enabled]);

  useLayoutEffect(() => {
    const cite = target?.view.dom.closest("cite,[data-footnote-editable],[data-richtext-editable]");
    if (!enabled || !cite) {
      setPosition(null);
      return;
    }
    const update = () => {
      if (!cite.isConnected) {
        setTarget(null);
        return;
      }
      const rect = cite.getBoundingClientRect();
      setPosition({
        left: Math.max(8, Math.min(window.innerWidth - 166, rect.left + rect.width / 2 - 79)),
        top: Math.max(8, rect.top - 58),
      });
    };
    update();
    window.addEventListener("scroll", update, true);
    window.addEventListener("resize", update);
    const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(update);
    observer?.observe(cite);
    return () => {
      window.removeEventListener("scroll", update, true);
      window.removeEventListener("resize", update);
      observer?.disconnect();
    };
  }, [enabled, target]);
  useLayoutEffect(() => roving.sync());

  if (!enabled || !target || !position || target.view.isDestroyed) return null;
  return createPortal(
    <div
      ref={root}
      class="npe-wbt npe-quote-format npe-quote-format-toolbar"
      role="toolbar"
      aria-label={
        target.label ?? (target.view.dom.closest("[data-footnote-editable]")
          ? __("Footnotes.Title")
          : __("Common.Citation"))
      }
      style={{ left: `${position.left}px`, top: `${position.top}px` }}
      onKeyDown={(event) => {
        if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k") {
          event.preventDefault();
          event.stopPropagation();
          if (!target.withoutInteractiveFormatting) setLinkRequested(true);
        } else roving.onKeyDown(event);
      }}
    >
      <BlockFormats
        key={`${target.blockId}:${target.view.dom.id}`}
        store={store}
        view={target.view}
        state={target.view.state}
        allowCaret
        withoutInteractiveFormatting={target.withoutInteractiveFormatting ?? false}
        popoverClass="npe-quote-format-toolbar"
        linkRequested={linkRequested}
        onLinkClose={() => setLinkRequested(false)}
        announce={announce}
      />
    </div>,
    popoverSlot(owner.dom),
  );
}
