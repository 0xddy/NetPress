/**
 * 缺省追加器（照 WordPress 的 block-editor-default-block-appender）：文档末尾那一行的「+」。
 * - 末尾本来就是个空段落：「+」贴在那一行的右端（占位「输入 / 来选择一个区块」由画布的装饰画）；
 * - 末尾不是空段落：文档下面另起一行，灰字占位 + 右端的「+」，点一下就在末尾起一个段落。
 * 「+」开快速插入器；它的「浏览全部」交给外壳去开左侧的完整插入器。
 */
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { TextSelection, type Command } from "prosemirror-state";
import { __, WpIcon } from "@netpress/editor-sdk";
import { isEmptyParagraph } from "../canvas/blocks";
import { canInsertChildren, canRemoveBlock } from "../canvas/locks";
import { QuickInserter } from "../inserter/QuickInserter";
import { nodeName } from "../schema/schema";
import { px, relativeRect } from "../ui/position";
import { useEditorState, type EditorStore } from "../ui/store";

export interface DefaultAppenderProps {
  readonly store: EditorStore;
  readonly container: HTMLElement | null;
  /** 「浏览全部」：开左侧插入器（插入点仍是末尾）。 */
  readonly onBrowseAll: (at: number) => void;
  readonly announce: (text: string) => void;
}

interface Spot {
  /** 插到哪：末尾的空段落前，或文档末尾。 */
  readonly at: number;
  /** 末尾本来就是空段落（不另画占位行）。 */
  readonly inline: boolean;
  readonly top: number;
  readonly left: number;
  readonly width: number;
  readonly height: number;
}

/** 在末尾起一个空段落并把光标放进去。 */
function appendParagraph(): Command {
  return (state, dispatch) => {
    const type = state.schema.nodes[nodeName("core/paragraph")];
    if (!type || !canInsertChildren(state, null)) return false;
    if (dispatch) {
      const at = state.doc.content.size;
      const tr = state.tr.insert(at, type.create());
      tr.setSelection(TextSelection.create(tr.doc, at + 1));
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}

/** 末尾多出来的空段落（插入之后留下的）收掉。 */
function dropTrailingEmpty(): Command {
  return (state, dispatch) => {
    const doc = state.doc;
    if (doc.childCount < 2) return false;
    const last = doc.lastChild;
    if (!last || !isEmptyParagraph(last)) return false;
    if (!canRemoveBlock(state, doc.content.size - last.nodeSize)) return false;
    dispatch?.(state.tr.delete(doc.content.size - last.nodeSize, doc.content.size));
    return true;
  };
}

/** 缺省追加器。 */
export function DefaultAppender({ store, container, onBrowseAll, announce }: DefaultAppenderProps) {
  const state = useEditorState(store);
  const { view } = store.canvas;
  const [spot, setSpot] = useState<Spot | null>(null);
  const [open, setOpen] = useState(false);
  const button = useRef<HTMLButtonElement>(null);

  useLayoutEffect(() => {
    if (!container) {
      setSpot(null);
      return;
    }
    const measure = () => {
      const doc = view.state.doc;
      const last = doc.lastChild;
      if (!last || doc.childCount === 0) {
        setSpot(null);
        return;
      }
      const lastPos = doc.content.size - last.nodeSize;
      const dom = view.nodeDOM(lastPos);
      if (!(dom instanceof HTMLElement)) {
        setSpot(null);
        return;
      }
      const rect = relativeRect(dom, container);
      const inline = isEmptyParagraph(last);
      const next: Spot = {
        at: inline ? lastPos : doc.content.size,
        inline,
        top: rect.top + container.scrollTop - container.clientTop + (inline ? 0 : rect.height),
        left: rect.left + container.scrollLeft - container.clientLeft,
        width: rect.width,
        height: rect.height,
      };
      setSpot((current) =>
        current &&
        current.at === next.at &&
        current.inline === next.inline &&
        current.top === next.top &&
        current.left === next.left &&
        current.width === next.width &&
        current.height === next.height
          ? current
          : next,
      );
    };
    measure();
    // 容器宽度或文档高度变化时重测；短页容器恒高，字体加载后的行高变化要看文档。
    const observer = typeof ResizeObserver !== "undefined" ? new ResizeObserver(measure) : null;
    observer?.observe(container);
    observer?.observe(view.dom);
    return () => observer?.disconnect();
  }, [state, container, view]);

  if (!spot || !view.editable || !canInsertChildren(state, null)) return null;

  const closeQuick = (inserted: boolean) => {
    setOpen(false);
    if (inserted && spot.inline) dropTrailingEmpty()(view.state, view.dispatch);
  };
  const toggleQuick = () => {
    if (open) {
      closeQuick(false);
      button.current?.focus({ preventScroll: true });
      return;
    }
    const { state } = view;
    if (spot.inline) {
      // 插入位置由 at 指定，打开面板时保留空段落内的文字光标。
      const caret = TextSelection.create(state.doc, spot.at + 1);
      if (!state.selection.eq(caret)) view.dispatch(state.tr.setSelection(caret));
    }
    setOpen(true);
  };

  const toggle = (
    <>
      <button
        ref={button}
        type="button"
        class={`npe-appender__btn ${open ? "is-pressed" : ""}`}
        aria-label={__("ListView.AddBlock")}
        aria-haspopup="dialog"
        aria-expanded={open}
        onMouseDown={(event) => event.preventDefault()}
        onClick={toggleQuick}
      >
        <WpIcon name="plus" size={24} />
      </button>
      {open && (
        <QuickInserter
          store={store}
          at={spot.at}
          anchor={button.current}
          onClose={closeQuick}
          onBrowseAll={() => {
            onBrowseAll(spot.at);
            setOpen(false);
          }}
          announce={announce}
        />
      )}
    </>
  );

  if (spot.inline)
    return (
      <div
        class="npe-appender is-inline"
        style={{
          top: px(spot.top),
          left: px(spot.left),
          width: px(spot.width),
          height: px(spot.height),
        }}
      >
        {toggle}
      </div>
    );
  return (
    <div
      class="npe-appender"
      style={{ top: px(spot.top), left: px(spot.left), width: px(spot.width) }}
    >
      <button
        type="button"
        class="npe-appender__line"
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => {
          appendParagraph()(view.state, view.dispatch);
          view.focus();
        }}
      >
        {__("Decorations.TypeToChooseABlock")}
      </button>
      {toggle}
    </div>
  );
}
