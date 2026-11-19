/**
 * 旧外壳（ui/EditorShell.tsx）里的浮动插入器：新的区块库（InserterLibrary）照 WordPress 放在左侧次栏里，
 * 旧路径只要还能编译、还能用，所以这里把区块库装进一个贴着锚点的浮层。新外壳不要用这个，直接用 InserterLibrary。
 */
import { useEffect, useRef, useState } from "preact/hooks";
import type { InserterTab } from "../app/ui";
import { clampLeft, px } from "../ui/position";
import type { EditorStore } from "../ui/store";
import { InserterLibrary, INSERTER_WIDTH } from "./InserterLibrary";

export { INSERTER_WIDTH };

export interface InserterProps {
  readonly store: EditorStore;
  /** 插在这个文档位置（区块之间的「+」）；没有就按当前区块算。 */
  readonly at?: number | undefined;
  /** 面板左上角（相对容器）。 */
  readonly anchor: { readonly top: number; readonly left: number };
  readonly container: HTMLElement | null;
  readonly onClose: () => void;
  readonly announce: (text: string) => void;
}

/** 浮动插入器（旧外壳）。 */
export function Inserter({ store, at, anchor, container, onClose, announce }: InserterProps) {
  const [tab, setTab] = useState<InserterTab>("blocks");
  const root = useRef<HTMLDivElement>(null);

  // 旧外壳里是浮层：点外面关掉
  useEffect(() => {
    const onDown = (event: MouseEvent) => {
      // 全屏样板浏览通过 portal 挂在 body，仍归插入器处理（含自己的遮罩）。
      if (event.target instanceof Element && event.target.closest(".npe-c-modal")?.querySelector(".npe-pattern-explorer")) return;
      if (!root.current?.contains(event.target as Node)) onClose();
    };
    document.addEventListener("mousedown", onDown, true);
    return () => document.removeEventListener("mousedown", onDown, true);
  }, [onClose]);

  const width = container ? container.clientWidth : INSERTER_WIDTH + 8;
  return (
    <div
      ref={root}
      class="npe-ins-floating"
      style={{
        position: "absolute",
        top: px(anchor.top),
        left: px(clampLeft(anchor.left, INSERTER_WIDTH, width)),
        height: "520px",
      }}
    >
      <InserterLibrary
        store={store}
        at={at}
        tab={tab}
        onTab={setTab}
        onClose={onClose}
        announce={announce}
      />
    </div>
  );
}
