/**
 * 区块之间的插入点（照 WordPress 的 block-editor-block-list__insertion-point）：鼠标停在两个顶层区块之间时，
 * 出来一条 4px 的主题色横线（从中间展开，延迟 0.5s）和中间一个 24×24 圆形「+」（缩放出现，延迟 0.4s）。
 * 点「+」在这个位置开快速插入器；它的「浏览全部」交给外壳去开左侧的完整插入器。
 * 旧外壳（验证页）仍走 onOpen：直接开左侧插入器。
 */
import { useEffect, useRef, useState } from "preact/hooks";
import { __, WpIcon } from "@netpress/editor-sdk";
import { px } from "../ui/position";
import type { EditorStore } from "../ui/store";
import { QuickInserter } from "./QuickInserter";

/** 离边界多近算「停在之间」。 */
const REACH = 9;

export interface GapInserterProps {
  readonly store: EditorStore;
  readonly container: HTMLElement | null;
  /** 旧外壳：点「+」直接在这个位置开左侧插入器。 */
  readonly onOpen?: ((at: number, anchor: { top: number; left: number }) => void) | undefined;
  /** 新外壳：点「+」开快速插入器，里面的「浏览全部」走这个。 */
  readonly onBrowseAll?: ((at: number) => void) | undefined;
  readonly announce?: ((text: string) => void) | undefined;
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
  let found: Gap | null = null;
  doc.forEach((_node, offset) => {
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
  });
  return found;
}

/** 区块之间的「+」。 */
export function GapInserter({ store, container, onOpen, onBrowseAll, announce }: GapInserterProps) {
  const [gap, setGap] = useState<Gap | null>(null);
  const [open, setOpen] = useState<Gap | null>(null);
  const button = useRef<HTMLButtonElement>(null);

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

  const shown = open ?? gap;
  if (!shown) return null;
  const click = () => {
    if (onBrowseAll) {
      setOpen(shown);
      return;
    }
    onOpen?.(shown.pos, { top: shown.top + 14, left: shown.left });
    setGap(null);
  };
  return (
    <div
      class={`npe-gap ${open ? "is-open" : ""}`}
      style={{ top: px(shown.top), left: px(shown.left), width: px(shown.width) }}
    >
      <span class="npe-gap__line" aria-hidden="true"></span>
      <button
        ref={button}
        type="button"
        class={`npe-gap__btn ${open ? "is-pressed" : ""}`}
        aria-label={__("GapInserter.AddABlockBetweenBlocks")}
        aria-haspopup="dialog"
        aria-expanded={open !== null}
        onMouseDown={(event) => event.preventDefault()}
        onClick={click}
      >
        <WpIcon name="plus" size={24} />
      </button>
      {open && onBrowseAll && (
        <QuickInserter
          store={store}
          at={open.pos}
          anchor={button.current}
          onClose={() => {
            setOpen(null);
            setGap(null);
          }}
          onBrowseAll={() => {
            onBrowseAll(open.pos);
            setOpen(null);
            setGap(null);
          }}
          announce={announce ?? (() => {})}
        />
      )}
    </div>
  );
}
