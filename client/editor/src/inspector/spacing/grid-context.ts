import { useLayoutEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { blockTarget, definitionOf } from "../../canvas/blocks";
import type { EditorStore } from "../../ui/store";
import { projectViewportStyles, type StyleViewport } from "../../schema/viewport-styles";
import { layoutRecord } from "../layout/group-layout";

/** 跨度作用于直接父网格；计算轨道随画布宽度变化，不改写保存的跨度。 */
export function useGridContext(store: EditorStore | undefined, node: Node, viewport?: StyleViewport | null) {
  const state = store?.canvas.view.state;
  const target = state && blockTarget(state);
  const parent = target?.node === node ? target.parent : undefined;
  const layout = parent && viewport
    ? { ...layoutRecord(parent.attrs.layout), ...layoutRecord(projectViewportStyles(parent.attrs, viewport).layout) }
    : parent?.attrs.layout;
  const grid = !!(
    parent &&
    store &&
    definitionOf(store.canvas.codec, parent.type)?.name === "core/group" &&
    layout?.type === "grid"
  );
  const parentPos = grid && target && state ? state.doc.resolve(target.pos).before() : null;
  const [measured, setMeasured] = useState<{ element: Element; columns: number } | null>(null);
  const dom = parentPos !== null ? store?.canvas.view.nodeDOM(parentPos) : null;
  const element = dom?.nodeType === 1 ? (dom as Element) : null;
  useLayoutEffect(() => {
    if (!grid || !element) return;
    const measure = () => {
      const tracks =
        element.ownerDocument.defaultView?.getComputedStyle(element).gridTemplateColumns;
      // 浏览器将 repeat() 展开成像素轨道；忽略可选的网格线名称。
      const columns =
        tracks && tracks !== "none" && !tracks.includes("repeat(")
          ? tracks
              .replace(/\[[^\]]*\]/g, "")
              .trim()
              .split(/\s+/)
              .filter(Boolean).length
          : 0;
      setMeasured((current) =>
        columns > 0
          ? current?.element === element && current.columns === columns
            ? current
            : { element, columns }
          : null,
      );
    };
    measure();
    const observer = typeof ResizeObserver !== "undefined" ? new ResizeObserver(measure) : null;
    observer?.observe(element);
    element.ownerDocument.defaultView?.addEventListener("resize", measure);
    return () => {
      observer?.disconnect();
      element.ownerDocument.defaultView?.removeEventListener("resize", measure);
    };
  }, [grid, element, state?.doc]);
  if (!grid) return undefined;
  const fallback =
    typeof layout.columnCount === "number" && layout.columnCount > 0
      ? layout.columnCount
      : undefined;
  return { columns: measured?.element === element ? measured.columns : fallback };
}
