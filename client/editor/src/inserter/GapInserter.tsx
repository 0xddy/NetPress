/**
 * 区块之间的插入点（E2）：鼠标停在两个顶层区块之间时出现一条线和「+」，点了在这一位置打开插入器。
 */
import { useEffect, useState } from "preact/hooks";
import { Icon } from "../ui/icon";
import { px } from "../ui/position";
import type { EditorStore } from "../ui/store";

/** 离边界多近算「停在之间」。 */
const REACH = 9;

export interface GapInserterProps {
  readonly store: EditorStore;
  readonly container: HTMLElement | null;
  /** 点了「+」：插入位置与面板锚点。 */
  readonly onOpen: (at: number, anchor: { top: number; left: number }) => void;
}

interface Gap {
  readonly pos: number;
  readonly top: number;
  readonly left: number;
  readonly width: number;
}

/** 找鼠标所在的区块间隙。 */
export function findGap(store: EditorStore, container: HTMLElement, clientY: number): Gap | null {
  const { view } = store.canvas;
  const base = container.getBoundingClientRect();
  const doc = view.state.doc;
  let previousBottom: number | null = null;
  let pos = 0;
  let found: Gap | null = null;
  doc.forEach((node, offset) => {
    if (found) return;
    const dom = view.nodeDOM(offset);
    if (dom instanceof HTMLElement) {
      const rect = dom.getBoundingClientRect();
      if (previousBottom !== null) {
        const middle = (previousBottom + rect.top) / 2;
        if (Math.abs(clientY - middle) <= REACH)
          found = {
            pos: offset,
            top: middle - base.top,
            left: rect.left - base.left,
            width: rect.width,
          };
      }
      previousBottom = rect.bottom;
    }
    pos = offset + node.nodeSize;
  });
  void pos;
  return found;
}

/** 区块之间的「+」。 */
export function GapInserter({ store, container, onOpen }: GapInserterProps) {
  const [gap, setGap] = useState<Gap | null>(null);

  useEffect(() => {
    if (!container) return;
    let frame = 0;
    const onMove = (event: MouseEvent) => {
      if (frame) return;
      frame = requestAnimationFrame(() => {
        frame = 0;
        if ((event.target as Element | null)?.closest(".npe-gap")) return;
        setGap(findGap(store, container, event.clientY));
      });
    };
    const onLeave = () => setGap(null);
    container.addEventListener("mousemove", onMove);
    container.addEventListener("mouseleave", onLeave);
    return () => {
      container.removeEventListener("mousemove", onMove);
      container.removeEventListener("mouseleave", onLeave);
      if (frame) cancelAnimationFrame(frame);
    };
  }, [store, container]);

  if (!gap) return null;
  return (
    <div class="npe-gap" style={{ top: px(gap.top), left: px(gap.left), width: px(gap.width) }}>
      <button
        type="button"
        class="np-icon-btn np-icon-btn--sm npe-gap__btn"
        aria-label="在这里插入"
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => {
          onOpen(gap.pos, { top: gap.top + 14, left: gap.left });
          setGap(null);
        }}
      >
        <Icon name="plus" size={14} />
      </button>
    </div>
  );
}
