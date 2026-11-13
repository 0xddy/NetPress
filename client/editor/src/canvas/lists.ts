/**
 * 列表的工具栏命令（第 7 周）：有序 / 无序切换、缩进 / 减少缩进（嵌套列表）。
 */
import { Fragment, type Node, type NodeType } from "prosemirror-model";
import { joinTextblockBackward } from "prosemirror-commands";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, TextSelection, type Command } from "prosemirror-state";
import { liftListItem, sinkListItem } from "prosemirror-schema-list";
import { nodeName } from "../schema/schema";
import type { Codec } from "../serialize/json";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockMarkup } from "./blocks";
import { canChangeBlocks, canInsertChildren, canRemoveBlock } from "./locks";
import { allowsBlockTypes } from "./allowed-blocks";
import { newId } from "../serialize/ids";

/** 文字项首退格先合并正文，避免通用连接命令把下一项包成新的子列表。 */
export function joinListItemTextBackward(itemType: NodeType): Command {
  return (state, dispatch, view) => {
    const cursor = state.selection instanceof TextSelection ? state.selection.$cursor : null;
    if (!cursor || cursor.parentOffset !== 0 || cursor.depth < 2) return false;
    const depth = cursor.depth - 1;
    const item = cursor.node(depth);
    const index = cursor.index(depth - 1);
    if (item.type !== itemType || cursor.index(depth) !== 0 || index === 0) return false;
    const previous = cursor.node(depth - 1).child(index - 1);
    if (
      previous.type !== itemType ||
      previous.childCount !== 1 ||
      item.childCount !== 1 ||
      !previous.firstChild?.isTextblock ||
      !item.firstChild?.isTextblock ||
      bindingsOf(previous).text ||
      bindingsOf(item).text
    )
      return false;
    return joinTextblockBackward(state, dispatch, view);
  };
}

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
        !canRemoveBlock(state, target.pos) ||
        !canInsertChildren(state, pos.before(pos.depth - 1)) ||
        !canChangeBlocks(state, target.pos + 1, target.end - 1, "move")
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

/** 绑定空项退出时只改变结构，字段值仍供其他绑定区块使用。 */
export function exitEmptyBoundListItem(pos: number): Command {
  return (state, dispatch, view) => {
    const { doc } = state;
    const $item = doc.resolve(pos);
    const item = $item.nodeAfter;
    const list = $item.parent;
    if (item?.type.name !== "core_list_item" || list.type.name !== "core_list" || item.firstChild?.content.size) return false;
    if ($item.depth > 1 && $item.node($item.depth - 1).type === item.type) {
      if (!canChangeBlocks(state, pos, pos + item.nodeSize, "move")) return false;
      const inside = state.apply(state.tr.setSelection(TextSelection.create(doc, pos + 2)).setMeta("addToHistory", false));
      return liftListItem(item.type)(inside, dispatch && (tr => dispatch(closeHistory(tr))), view);
    }

    const listPos = $item.before();
    const $list = doc.resolve(listPos);
    const paragraph = state.schema.nodes[nodeName("core/paragraph")]!;
    const parentPos = $list.depth ? $list.before() : null;
    if (!canRemoveBlock(state, pos) || !canInsertChildren(state, parentPos, [paragraph, list.type]) ||
        !allowsBlockTypes($list.parent, [paragraph])) return false;
    const index = $item.index();
    const leading: Node[] = [], trailing: Node[] = [];
    list.forEach((child, _offset, childIndex) => {
      if (childIndex < index) leading.push(child);
      if (childIndex > index) trailing.push(child);
    });
    for (let i = item.childCount - 1; i > 0; i--) {
      const nested = item.child(i);
      const promoted: Node[] = [];
      nested.forEach(child => promoted.push(child));
      trailing.unshift(...promoted);
    }
    const head = leading.length ? list.copy(Fragment.fromArray(leading)) : null;
    const tail = trailing.length ? list.type.create({ ...list.attrs, ...(head && { id: newId(), anchor: null }) }, trailing) : null;
    const next = paragraph.createAndFill();
    if (!next) return false;
    const replacement = Fragment.fromArray([...(head ? [head] : []), next, ...(tail ? [tail] : [])]);
    const parentIndex = $list.index();
    if (!$list.parent.canReplace(parentIndex, parentIndex + 1, replacement)) return false;
    if (dispatch) {
      const tr = closeHistory(state.tr.replaceWith(listPos, listPos + list.nodeSize, replacement));
      dispatch(tr.setSelection(TextSelection.create(tr.doc, listPos + (head?.nodeSize ?? 0) + 1)).scrollIntoView());
    }
    return true;
  };
}
