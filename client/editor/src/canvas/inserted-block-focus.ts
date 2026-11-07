import { NodeSelection, Plugin } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { findById } from "../serialize/ids";

/** 由区块的画布控件标记可承接新插入焦点的字段。 */
export function insertFocusTarget(view: EditorView): HTMLElement | null {
  const selection = view.state.selection;
  if (!(selection instanceof NodeSelection)) return null;
  const host = view.nodeDOM(selection.from);
  return host instanceof HTMLElement ? host.querySelector<HTMLElement>("[data-npe-insert-focus]") : null;
}

/** 仅首次插入时进入控件。点击已有区块、只读镜像或撤销不主动转移焦点。 */
export function insertedBlockFocusPlugin(): Plugin {
  return new Plugin({
    view() {
      return {
        update(view, previous) {
          const selection = view.state.selection;
          if (!view.editable || !(selection instanceof NodeSelection)) return;
          const first = insertFocusTarget(view);
          const id = selection.node.attrs.id;
          if (!first || typeof id !== "string" || findById(previous.doc, id)) return;
          first.ownerDocument.defaultView?.requestAnimationFrame(() => {
            if (!view.isDestroyed && view.state.selection.eq(selection) && first.isConnected)
              first.focus({ preventScroll: true });
          });
        },
      };
    },
  });
}
