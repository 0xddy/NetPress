import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { useLayoutEffect, useMemo, useRef, useState } from "preact/hooks";
import { definitionOf, selectBlockAt } from "../../canvas/blocks";
import { canInsertChildren, lockAt } from "../../canvas/locks";
import { isBlockMoving } from "../../canvas/move";
import { moveTransaction } from "../../list-view/drag";
import { useEditorState } from "../../ui/store";
import { px } from "../../ui/position";
import { Button } from "../components/Button";
import { useApp } from "../services";
import { sectionRoot } from "./section-root";

interface Section {
  node: Node;
  pos: number;
  x: number;
  y: number;
  width: number;
  height: number;
}

/** 区段控制层在画布之外接收输入，浏览区段时无法误改正文或文章标题。 */
export function SectionOverview({
  frame,
  host,
  selected,
  onSelect,
}: {
  frame: HTMLElement;
  host: HTMLElement;
  selected: string | null;
  onSelect: (id: string | null) => void;
}) {
  const app = useApp();
  const { view, codec } = app.store.canvas;
  const state = useEditorState(app.store);
  const [sections, setSections] = useState<Section[]>([]);
  const dragged = useRef<string | null>(null);
  const root = useMemo(() => sectionRoot(state.doc), [state.doc]);
  const rootPos = root?.pos;
  useLayoutEffect(() => {
    if (rootPos === undefined || !frame.parentElement) return;
    const viewport = frame.parentElement;
    const initialWidth = viewport.clientWidth;
    const inert = host.inert;
    host.inert = true;
    let nextFrame = 0;
    const measure = () => {
      cancelAnimationFrame(nextFrame);
      const width = viewport.clientWidth;
      if (!width) return;
      const original = Math.max(initialWidth, width);
      frame.style.setProperty("--npe-overview-width", original + "px");
      frame.style.setProperty(
        "--npe-overview-scale",
        String((Math.min(750, width) - 80) / original),
      );
      const origin = frame.getBoundingClientRect();
      const current = view.state.doc.nodeAt(rootPos);
      const rows: Section[] = [];
      let moving = false;
      current?.forEach((node, offset) => {
        const pos = rootPos + 1 + offset;
        const element = view.nodeDOM(pos);
        if (!(element instanceof HTMLElement)) return;
        moving ||= isBlockMoving(element);
        const rect = element.getBoundingClientRect();
        rows.push({
          pos,
          node,
          x: rect.left - origin.left,
          y: rect.top - origin.top,
          width: rect.width,
          height: rect.height,
        });
      });
      setSections(rows);
      if (moving) nextFrame = requestAnimationFrame(measure);
    };
    measure();
    if (!nextFrame) nextFrame = requestAnimationFrame(measure);
    const observer = new ResizeObserver(measure);
    observer.observe(viewport);
    observer.observe(host);
    return () => {
      observer.disconnect();
      cancelAnimationFrame(nextFrame);
      host.inert = inert;
      frame.style.removeProperty("--npe-overview-width");
      frame.style.removeProperty("--npe-overview-scale");
    };
  }, [frame, host, rootPos, state.doc, view]);
  useLayoutEffect(() => {
    if (selected && root && !root.node.content.content.some((node) => node.attrs.id === selected))
      onSelect(null);
  }, [selected, root, onSelect]);
  if (!root) return null;

  const select = (section: Section) => {
    selectBlockAt(section.pos)(view.state, view.dispatch);
    onSelect(section.node.attrs.id);
    app.ui.set({ sidebarTab: "block" });
  };
  const edit = (section: Section) => {
    select(section);
    app.ui.set({ zoomedOut: false, sidebarTab: "block" });
    requestAnimationFrame(() => view.focus());
  };
  const drop = (event: DragEvent, target: Section, index: number) => {
    const sourceId = dragged.current ?? (view.dragging ? selected : null);
    const source = sections.find((item) => item.node.attrs.id === sourceId);
    dragged.current = null;
    if (!source || !view.editable) return;
    event.preventDefault();
    const rect = (event.currentTarget as HTMLElement).getBoundingClientRect();
    const after = event.clientY >= rect.top + rect.height / 2;
    const from = source.pos;
    const tr = moveTransaction(
      view.state,
      { from, to: from + source.node.nodeSize, nodes: [source.node], first: 0, rows: new Set() },
      {
        parentPos: root.pos,
        index: index + Number(after),
        at: target.pos + (after ? target.node.nodeSize : 0),
        depth: 1,
        nestIn: -1,
        gapBefore: index,
      },
    );
    if (tr) view.dispatch(tr);
  };
  const active = sections.find((section) => section.node.attrs.id === selected);
  return (
    <>
      {sections.map((section, index) => (
        <button
          type="button"
          key={section.node.attrs.id}
          class="npe-overview-section"
          style={{
            left: px(section.x),
            top: px(section.y),
            width: px(section.width),
            height: px(section.height),
          }}
          aria-label={definitionOf(codec, section.node.type)?.title ?? section.node.type.name}
          aria-pressed={section.node.attrs.id === selected}
          draggable={view.editable && !lockAt(state.doc, section.pos).move}
          onClick={() => select(section)}
          onDblClick={() => edit(section)}
          onDragStart={(event) => {
            select(section);
            dragged.current = section.node.attrs.id;
            if (event.dataTransfer) {
              event.dataTransfer.effectAllowed = "move";
              event.dataTransfer.setData("application/x-netpress-section", section.node.attrs.id);
            }
          }}
          onDragOver={(event) => {
            if (dragged.current || (view.dragging && selected)) event.preventDefault();
          }}
          onDrop={(event) => drop(event, section, index)}
          onDragEnd={() => {
            dragged.current = null;
          }}
        />
      ))}
      {(active || !sections.length) && view.editable && canInsertChildren(state.doc, root.pos) && (
        <Button
          class="npe-overview-pattern"
          icon="plus"
          size="compact"
          variant="primary"
          label={__("Zoom.AddPattern")}
          style={
            active
              ? { top: px(active.y + active.height), left: px(active.x + active.width / 2) }
              : undefined
          }
          onClick={() =>
            app.ui.set({
              secondary: "inserter",
              inserterTab: "patterns",
              insertAt: active ? active.pos + active.node.nodeSize : root.pos + 1,
            })
          }
        />
      )}
    </>
  );
}
