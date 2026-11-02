/** 文本快捷键与输入规则沿用区块身份、锁和数据，类型变换遵守移除锁。 */
import { setBlockType } from "prosemirror-commands";
import { InputRule } from "prosemirror-inputrules";
import type { Attrs, Node, NodeType } from "prosemirror-model";
import type { Command } from "prosemirror-state";
import { canJoin, findWrapping } from "prosemirror-transform";
import { BINDINGS_ATTR, EXTRA_ATTRS, NAME_ATTR, VISIBILITY_ATTR } from "../schema/schema";
import { canInsertChildren, canRemoveBlock } from "./locks";
import { allowsBlockTypes } from "./allowed-blocks";

/** 多个文本区块分别保留属性；只改变目标类型声明的属性。 */
export function setTextblockType(type: NodeType, attrs: Attrs = {}): Command {
  return (state, dispatch) => {
    const selected: { node: Node; pos: number }[] = [];
    state.doc.nodesBetween(state.selection.from, state.selection.to, (node, pos) => {
      if (node.isTextblock) selected.push({ node, pos });
    });
    if (selected.some(({ node, pos }) => node.type !== type && !canRemoveBlock(state.doc, pos)))
      return false;
    if (
      selected.some(
        ({ node, pos }) =>
          node.type !== type && !allowsBlockTypes(state.doc.resolve(pos).parent, [type]),
      )
    )
      return false;
    return setBlockType(type, attrs)(
      state,
      dispatch
        ? (tr) => {
            for (const { node, pos } of selected) {
              const at = tr.mapping.map(pos, 1);
              if (tr.doc.nodeAt(at)?.type === type)
                tr.setNodeMarkup(at, undefined, { ...node.attrs, ...attrs });
            }
            dispatch(tr);
          }
        : undefined,
    );
  };
}

type RuleAttrs = Attrs | ((match: RegExpMatchArray) => Attrs);

/** 不可转换时返回 null，让 ProseMirror 正常插入空格等触发字符。 */
export function textblockRule(regexp: RegExp, type: NodeType, attrs: RuleAttrs = {}): InputRule {
  return new InputRule(regexp, (state, match, start, end) => {
    const $start = state.doc.resolve(start);
    if (
      !canRemoveBlock(state.doc, $start.before()) ||
      !allowsBlockTypes($start.node(-1), [type]) ||
      !$start.node(-1).canReplaceWith($start.index(-1), $start.indexAfter(-1), type)
    )
      return null;
    const values = typeof attrs === "function" ? attrs(match) : attrs;
    return state.tr
      .delete(start, end)
      .setBlockType(start, start, type, { ...$start.parent.attrs, ...values });
  });
}

/** 输入规则生成的外层引用或列表继承原区块的 ID 和锁，内部段落获得新身份。 */
export function wrappingRule(
  regexp: RegExp,
  type: NodeType,
  attrs: RuleAttrs = {},
  join?: (match: RegExpMatchArray, node: Node) => boolean,
): InputRule {
  return new InputRule(regexp, (state, match, start, end) => {
    const $old = state.doc.resolve(start);
    const pos = $old.before();
    if (
      !canRemoveBlock(state.doc, pos) ||
      !allowsBlockTypes($old.node(-1), [type]) ||
      !canInsertChildren(state.doc, $old.depth > 1 ? $old.before($old.depth - 1) : null)
    )
      return null;
    const original = $old.parent.attrs;
    const values = typeof attrs === "function" ? attrs(match) : attrs;
    const tr = state.tr.delete(start, end);
    // 外层承接区块元数据，内层只保留文本自身的属性。
    tr.setNodeMarkup(pos, undefined, {
      ...original,
      id: null,
      lock: null,
      [BINDINGS_ATTR]: null,
      [NAME_ATTR]: null,
      [VISIBILITY_ATTR]: null,
      [EXTRA_ATTRS]: null,
    });
    const range = tr.doc.resolve(start).blockRange();
    const wrapping = range && findWrapping(range, type, { ...original, ...values });
    if (!wrapping || !range) return null;
    tr.wrap(range, wrapping);
    const before = tr.doc.resolve(pos).nodeBefore;
    // 有自己的锁时不能合并进前一个块，否则会失去这一块的锁定身份。
    if (
      !original.lock &&
      !original[NAME_ATTR] &&
      original[VISIBILITY_ATTR] == null &&
      before &&
      before.type === type &&
      !before.attrs.lock &&
      !before.attrs[NAME_ATTR] &&
      before.attrs[VISIBILITY_ATTR] == null &&
      canRemoveBlock(state.doc, pos - before.nodeSize) &&
      canJoin(tr.doc, pos) &&
      (!join || join(match, before))
    )
      tr.join(pos);
    return tr;
  });
}
