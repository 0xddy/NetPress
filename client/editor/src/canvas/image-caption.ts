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

/** 图片和嵌入共用说明的临时开态；保留既有图片 API。 */
function captioned(node: Node): boolean {
  return node.type.name === "core_image" || node.type.name === "core_embed";
}

const key = new PluginKey<string | null>("image-caption");

/** 重置图片及主动移除说明会结束显式打开状态，不传给后续添加的图片。 */
export function closeImageCaption(transaction: Transaction): Transaction {
  return transaction.setMeta(key, null);
}

/** 记住作者主动打开的说明。浏览器恢复光标或上传完成都不能自动打开空说明。 */
export function imageCaptionPlugin(): Plugin<string | null> {
  return new Plugin<string | null>({
    key,
    state: {
      init: () => null,
      apply(tr, previous) {
        const { selection } = tr;
        if (tr.getMeta(key) === null) return null;
        // 作者主动打开的空说明在点回同一图片时仍显示，离开区块才收起。
        if (selection instanceof NodeSelection)
          return captioned(selection.node) &&
            !selection.node.attrs.isDecorative &&
            selection.node.attrs.id === previous
            ? previous
            : null;
        const node = selection.$from.parent;
        if (
          !(selection instanceof TextSelection) ||
          !captioned(node) ||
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
    !captioned(node) ||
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
    captioned(node) &&
    ((state.selection instanceof NodeSelection && state.selection.node === node) ||
      (state.selection instanceof TextSelection &&
        state.selection.$from.parent === node &&
        state.selection.$to.parent === node)) &&
    typeof node.attrs.id === "string" &&
    key.getState(state) === node.attrs.id
  );
}

export function toggleImageCaption(id: string): Command {
  return toggleCaption(id, "core_image");
}

/** 嵌入使用同一说明选区、撤销和空态生命周期。 */
export function toggleEmbedCaption(id: string): Command {
  return toggleCaption(id, "core_embed");
}

function toggleCaption(id: string, type: string): Command {
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    if (
      !target ||
      (type === "core_embed" && view?.editable === false) ||
      target.node.type.name !== type ||
      target.node.attrs.isDecorative ||
      bindingsOf(target.node).caption
    )
      return false;
    const dom = view?.nodeDOM(target.pos);
    if (
      !target.node.content.size &&
      dom instanceof HTMLElement &&
      dom.dataset.bindingImageEmpty === "true"
    )
      return false;
    if (dispatch) {
      const { pos, node } = target;
      if (node.content.size || editingImageCaption(state, node)) {
        const tr = node.content.size
          ? closeHistory(state.tr).delete(pos + 1, pos + 1 + node.content.size)
          : state.tr;
        closeImageCaption(tr).setSelection(NodeSelection.create(tr.doc, pos));
        dispatch(tr);
      } else {
        dispatch(state.tr.setMeta(key, id).setSelection(TextSelection.create(state.doc, pos + 1)));
      }
    }
    return true;
  };
}
