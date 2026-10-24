/**
 * 按钮组的工具栏命令（第 7 周）：在当前按钮后面（或按钮组末尾）再加一个按钮，光标进新按钮。
 */
import { TextSelection, type Command } from "prosemirror-state";
import { nodeName } from "../schema/schema";
import type { Codec } from "../serialize/json";

/** 加一个按钮。光标在某个按钮里就加在它后面；选中整个按钮组就加在末尾。 */
export function addButton(codec: Codec): Command {
  return (state, dispatch) => {
    const buttons = codec.schema.nodes[nodeName("core/buttons")];
    const button = codec.schema.nodes[nodeName("core/button")];
    if (!buttons || !button) return false;
    const $from = state.selection.$from;
    let at: number | null = null;
    for (let depth = $from.depth; depth >= 0; depth--) {
      const node = $from.node(depth);
      if (node.type === button) {
        at = $from.after(depth);
        break;
      }
      if (node.type === buttons) {
        at = $from.end(depth);
        break;
      }
    }
    if (at === null) {
      // 节点选区选中了按钮组 / 按钮
      const node = state.doc.nodeAt(state.selection.from);
      if (node?.type === buttons) at = state.selection.from + node.nodeSize - 1;
      else if (node?.type === button) at = state.selection.to;
    }
    if (at === null) return false;
    if (dispatch) {
      const fresh = button.createAndFill()!;
      const tr = state.tr.insert(at, fresh);
      tr.setSelection(TextSelection.create(tr.doc, at + 1));
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}
