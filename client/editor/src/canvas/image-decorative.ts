/** 装饰图状态只作用于该图片区块，启用时一次清除可访问文案与交互。 */
import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import { bindingControl, stageBindingValue, type BindingControlHost } from "../bindings/control";
import { BEFORE_BODY_HISTORY } from "../bindings/field-edits";
import { findById } from "../serialize/ids";
import { blockTarget } from "./blocks";
import { closeImageCaption } from "./image-caption";

export function setImageDecorative(value: boolean, host?: BindingControlHost): Command {
  return (state, dispatch, view) => {
    const target = blockTarget(state);
    if (
      !target ||
      target.node.type.name !== "core_image" ||
      view?.editable === false ||
      host?.view.editable === false
    )
      return false;
    if (
      target.node.attrs.lock?.editing === true ||
      target.node.attrs.templateLock === "contentOnly"
    )
      return false;
    const bindings = bindingsOf(target.node);
    const source =
      host && bindings.alt
        ? bindingControl(
            host,
            target.node,
            () => findById(host.view.state.doc, String(target.node.attrs.id))?.pos,
            "alt",
          )
        : undefined;
    if (
      bindings.isDecorative ||
      (bindings.alt && !source?.editable()) ||
      (value &&
        ["caption", "link", "linkDestination", "linkTarget", "rel"].some((name) => bindings[name]))
    )
      return false;
    const fields = closeHistory(state.tr);
    if (value && bindings.alt && !stageBindingValue(fields, host?.bindingForm, source, ""))
      return false;
    if (dispatch) {
      const attrs = {
        ...target.node.attrs,
        isDecorative: value ? true : null,
        ...(value
          ? {
              ...(!bindings.alt ? { alt: "" } : {}),
              link: "",
              linkDestination: null,
              linkTarget: null,
              rel: null,
            }
          : {}),
      };
      const tr = closeHistory(state.tr);
      if (value) closeImageCaption(tr);
      if (value && target.node.content.size)
        tr.delete(target.pos + 1, target.pos + target.node.nodeSize - 1);
      tr.setNodeMarkup(target.pos, undefined, attrs);
      tr.setSelection(NodeSelection.create(tr.doc, target.pos));
      if (!tr.doc.eq(state.doc))
        dispatch(fields.steps.length ? tr.setMeta(BEFORE_BODY_HISTORY, fields) : tr);
      else if (fields.steps.length) dispatch(fields);
    }
    return true;
  };
}
