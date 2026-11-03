import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import {
  NodeSelection,
  Plugin,
  PluginKey,
  TextSelection,
  type Command,
  type EditorState,
  type Transaction,
} from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import { findById } from "../serialize/ids";

const key = new PluginKey<string | null>("image-caption");

/** 记住作者主动打开的说明。浏览器恢复光标或上传完成都不能自动打开空说明。 */
export function imageCaptionPlugin(): Plugin<string | null> {
  return new Plugin<string | null>({
    key,
    state: {
      init: () => null,
      apply(tr, previous) {
        const { selection } = tr;
        const node = selection.$from.parent;
        if (
          !(selection instanceof TextSelection) ||
          node.type.name !== "core_image" ||
          node !== selection.$to.parent ||
          node.attrs.isDecorative
        )
          return null;
        const id = node.attrs.id;
        if (typeof id !== "string" || !id) return null;
        return node.content.size || previous === id || tr.getMeta(key) === id ? id : null;
      },
    },
    appendTransaction: (_transactions, _previous, state) => leaveHiddenImageCaption(state),
  });
}

/** 初次打开正文或浏览器重置光标时，把隐藏说明中的选区移回图片。 */
export function leaveHiddenImageCaption(state: EditorState): Transaction | null {
  const { selection } = state;
  const node = selection.$from.parent;
  if (
    !(selection instanceof TextSelection) ||
    node !== selection.$to.parent ||
    node.type.name !== "core_image" ||
    node.content.size ||
    bindingsOf(node).caption ||
    editingImageCaption(state, node)
  )
    return null;
  return state.tr.setSelection(NodeSelection.create(state.doc, selection.$from.before()));
}

/** 空说明的编辑态不会进入文档。 */
export function editingImageCaption(state: EditorState, node: Node): boolean {
  return (
    node.type.name === "core_image" &&
    state.selection instanceof TextSelection &&
    state.selection.$from.parent === node &&
    state.selection.$to.parent === node &&
    typeof node.attrs.id === "string" &&
    key.getState(state) === node.attrs.id
  );
}

export function toggleImageCaption(id: string): Command {
  return (state, dispatch) => {
    const target = findById(state.doc, id);
    if (
      !target ||
      target.node.type.name !== "core_image" ||
      target.node.attrs.isDecorative ||
      bindingsOf(target.node).caption
    )
      return false;
    if (dispatch) {
      const { pos, node } = target;
      if (node.content.size || editingImageCaption(state, node)) {
        const tr = node.content.size
          ? closeHistory(state.tr).delete(pos + 1, pos + 1 + node.content.size)
          : state.tr;
        tr.setSelection(NodeSelection.create(tr.doc, pos));
        dispatch(tr);
      } else {
        dispatch(state.tr.setMeta(key, id).setSelection(TextSelection.create(state.doc, pos + 1)));
      }
    }
    return true;
  };
}
