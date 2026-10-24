/**
 * 画布命令：键盘行为里 ProseMirror 缺省没有、但编辑区块时要有的几条。
 */
import { splitBlock } from "prosemirror-commands";
import type { Schema } from "prosemirror-model";
import { NodeSelection, TextSelection, type Command } from "prosemirror-state";
import { nodeName } from "../schema/schema";

/**
 * 在标题末尾按回车：新块是段落，不是再来一个标题（光标不在末尾时按缺省拆分、保留类型）。
 */
export function splitHeadingToParagraph(schema: Schema): Command {
  const paragraph = schema.nodes[nodeName("core/paragraph")]!;
  const heading = schema.nodes[nodeName("core/heading")];
  return (state, dispatch, view) => {
    const { $from, empty } = state.selection;
    if (!heading || !empty || $from.parent.type !== heading) return false;
    if ($from.parentOffset !== $from.parent.content.size) return false;
    return splitBlock(
      state,
      dispatch &&
        ((tr) => {
          // 拆完光标在新块里：把那一块变成段落（id 由补 id 插件给）
          const pos = tr.selection.from;
          tr.setBlockType(pos, pos, paragraph);
          dispatch(tr.scrollIntoView());
        }),
      view,
    );
  };
}

/** Esc：选中光标所在的顶层区块（节点选区），工具栏与移动操作都针对它；再按一次回到块里的文字。 */
export function toggleTopLevelBlockSelection(): Command {
  return (state, dispatch) => {
    const { selection } = state;
    if (selection instanceof NodeSelection && selection.$from.depth === 0) {
      if (dispatch) {
        const inside = TextSelection.near(state.doc.resolve(selection.from + 1), 1);
        dispatch(state.tr.setSelection(inside));
      }
      return true;
    }
    if (selection.$from.depth === 0) return false;
    const pos = selection.$from.before(1);
    if (dispatch) dispatch(state.tr.setSelection(NodeSelection.create(state.doc, pos)));
    return true;
  };
}
