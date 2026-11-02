/** 装饰图状态只作用于该图片区块，启用时一次清除可访问文案与交互。 */
import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import { blockTarget } from "./blocks";

export function setImageDecorative(value: boolean): Command {
  return (state, dispatch, view) => {
    const target = blockTarget(state);
    if (!target || target.node.type.name !== "core_image" || view?.editable === false) return false;
    if (
      target.node.attrs.lock?.editing === true ||
      target.node.attrs.templateLock === "contentOnly"
    )
      return false;
    const bindings = bindingsOf(target.node);
    const clear = value || target.node.attrs.isDecorative === true;
    if (
      bindings.isDecorative ||
      (clear && ["alt", "caption", "link"].some((name) => bindings[name]))
    )
      return false;
    if (dispatch) {
      const attrs = {
        ...target.node.attrs,
        isDecorative: value ? true : null,
        ...(clear ? { alt: "", link: "" } : {}),
      };
      const tr = closeHistory(state.tr);
      if (clear && target.node.content.size)
        tr.delete(target.pos + 1, target.pos + target.node.nodeSize - 1);
      tr.setNodeMarkup(target.pos, undefined, attrs);
      tr.setSelection(NodeSelection.create(tr.doc, target.pos));
      dispatch(tr);
    }
    return true;
  };
}
