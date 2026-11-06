import type { RefObject } from "preact";
import { useLayoutEffect, useState } from "preact/hooks";
import type { EditorStore } from "../../ui/store";
import { noteBlocks } from "../../canvas/editor-notes";
import type { NoteAnchor } from "../../canvas/editor-notes";

/** 选中线程固定在原区块旁，其余线程按实际卡片高度向上、下避让。 */
export function useFloatingBoard(store: EditorStore, panel: RefObject<HTMLElement | null>, ids: readonly number[], selected: number | null,
  anchor: NoteAnchor | null, enabled: boolean, documentVersion: unknown): Readonly<Record<string, number>> {
  const [positions, setPositions] = useState<Record<string, number>>({});
  useLayoutEffect(() => {
    if (!enabled || !panel.current) return;
    const lane = panel.current;
    let frame = 0;
    const measure = () => {
      const top = lane.getBoundingClientRect().top;
      const entries = [...ids, ...(anchor ? ["new" as const] : [])].flatMap(id => {
        let pos: number | undefined;
        if (id === "new") store.state.doc.descendants((node, at) => { if (node.attrs.id === anchor?.blockId) pos = at; });
        else pos = noteBlocks(store, id)[0]?.pos;
        const element = pos === undefined ? null : store.canvas.view.nodeDOM(pos);
        const card = lane.querySelector<HTMLElement>(`[data-note-thread="${id}"]`);
        if (!(element instanceof HTMLElement) || !card) return [];
        const marker = id === "new" ? null : element.querySelector<HTMLElement>(`mark.wp-note[data-id="${id}"]`);
        let rect = (marker ?? element).getBoundingClientRect();
        if (id === "new") {
          const selection = element.ownerDocument.getSelection();
          if (selection?.rangeCount && selection.anchorNode && element.contains(selection.anchorNode)) {
            const range = selection.getRangeAt(0); if (typeof range.getBoundingClientRect === "function") rect = range.getBoundingClientRect();
          }
        }
        return [{ id, top: rect.top - top - 16, height: card.getBoundingClientRect().height }];
      }).sort((a, b) => a.top - b.top);
      const pivot = Math.max(0, entries.findIndex(entry => entry.id === (anchor ? "new" : selected)));
      const result: Record<string, number> = {};
      const first = entries[pivot];
      if (first) {
        result[first.id] = first.top;
        for (let index = pivot + 1; index < entries.length; index++) {
          const entry = entries[index]!; const before = entries[index - 1]!;
          result[entry.id] = Math.max(entry.top, result[before.id]! + before.height + 20);
        }
        for (let index = pivot - 1; index >= 0; index--) {
          const entry = entries[index]!; const after = entries[index + 1]!;
          result[entry.id] = Math.min(entry.top, result[after.id]! - entry.height - 20);
        }
      }
      setPositions(old => JSON.stringify(old) === JSON.stringify(result) ? old : result);
    };
    const schedule = () => { cancelAnimationFrame(frame); frame = requestAnimationFrame(measure); };
    const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(schedule);
    observer?.observe(store.canvas.view.dom); observer?.observe(lane);
    lane.querySelectorAll<HTMLElement>("[data-note-thread]").forEach(card => observer?.observe(card));
    window.addEventListener("scroll", schedule, true); window.addEventListener("resize", schedule);
    schedule();
    return () => { cancelAnimationFrame(frame); observer?.disconnect(); window.removeEventListener("scroll", schedule, true); window.removeEventListener("resize", schedule); };
  }, [store, panel, ids.join(","), selected, anchor, enabled, documentVersion]);
  return positions;
}
