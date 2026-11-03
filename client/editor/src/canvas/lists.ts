/**
 * 列表的工具栏命令（第 7 周）：有序 / 无序切换、缩进 / 减少缩进（嵌套列表）。
 */
import { NodeSelection, type Command } from "prosemirror-state";
import { liftListItem, sinkListItem } from "prosemirror-schema-list";
import { nodeName } from "../schema/schema";
import type { Codec } from "../serialize/json";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockMarkup } from "./blocks";
import { canChangeBlocks, canInsertChildren, canRemoveBlock } from "./locks";

/** 当前列表切成有序 / 无序（同类型只改属性，内容不动）。 */
export function setListOrdered(codec: Codec, ordered: boolean): Command {
  return (state, dispatch) => {
    const target = blockTarget(state);
    const list = codec.schema.nodes[nodeName("core/list")];
    if (!target || !list) return false;
    const pos =
      target.node.type === list
        ? target.pos
        : target.parent.type === list
          ? state.doc.resolve(target.pos).before()
          : null;
    const node = pos === null ? null : state.doc.nodeAt(pos);
    if (!node || pos === null || node.attrs.ordered === ordered || bindingsOf(node).ordered)
      return false;
    dispatch?.(setBlockMarkup(state.tr, pos, { ...node.attrs, ordered }));
    return true;
  };
}

/** 光标所在的列表项往里缩一级（变成上一项的子列表）。 */
export function indentListItem(codec: Codec): Command {
  const item = codec.schema.nodes[nodeName("core/list-item")];
  return item ? sinkListItem(item) : () => false;
}

/** 光标所在的列表项往外提一级。 */
export function outdentListItem(codec: Codec): Command {
  const item = codec.schema.nodes[nodeName("core/list-item")];
  const list = codec.schema.nodes[nodeName("core/list")];
  if (!item || !list) return () => false;
  return (state, dispatch, view) => {
    const target = blockTarget(state);
    if (target?.node.type === list && state.selection instanceof NodeSelection) {
      const pos = state.doc.resolve(target.pos);
      if (
        pos.depth < 2 ||
        pos.parent.type !== item ||
        pos.node(pos.depth - 1).type !== list ||
        !target.node.lastChild ||
        !canRemoveBlock(state.doc, target.pos) ||
        !canInsertChildren(state.doc, pos.before(pos.depth - 1)) ||
        !canChangeBlocks(state.doc, target.pos + 1, target.end - 1, "move")
      )
        return false;
      if (dispatch) {
        const tr = state.tr.delete(target.pos, target.end);
        const afterParent = tr.mapping.map(pos.after(pos.depth), -1);
        tr.insert(afterParent, target.node.content);
        const last = afterParent + target.node.content.size - target.node.lastChild.nodeSize;
        dispatch(tr.setSelection(NodeSelection.create(tr.doc, last)).scrollIntoView());
      }
      return true;
    }
    const from = state.selection.$from;
    for (let depth = from.depth; depth > 0; depth--)
      if (from.node(depth).type === list) {
        if (from.node(depth - 1).type !== item) return false;
        return liftListItem(item)(state, dispatch, view);
      }
    return false;
  };
}
