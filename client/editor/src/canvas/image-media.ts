import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { bindingControl, stageBindingValue, type BindingControlHost } from "../bindings/control";
import { BEFORE_BODY_HISTORY } from "../bindings/field-edits";
import { bindingsOf } from "../bindings/service";
import { EXTRA_ATTRS } from "../schema/schema";
import { findById } from "../serialize/ids";
import { closeImageCaption } from "./image-caption";

export type ImageMediaReset = "image" | "alt" | "decorative" | "all";

/** 媒体菜单保留打开时的绑定身份，旧菜单不能写入重绑后的来源。 */
export function resetImageMedia(
  expected: Node,
  part: ImageMediaReset,
  host?: BindingControlHost,
): Command {
  const id = String(expected.attrs.id);
  const signature = JSON.stringify(bindingsOf(expected));
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    if (
      !target ||
      target.node.type.name !== "core_image" ||
      host?.view.editable === false ||
      view?.editable === false ||
      target.node.attrs.lock?.editing === true ||
      target.node.attrs.templateLock === "contentOnly" ||
      JSON.stringify(bindingsOf(target.node)) !== signature
    )
      return false;
    const { node, pos } = target;
    const bindings = bindingsOf(node);
    const source = (name: string, operation: "edit" | "media-reset" = "edit") =>
      host
        ? bindingControl(host, node, () => findById(host.view.state.doc, id)?.pos, name, operation)
        : undefined;
    if (bindings.media) return false;
    if (part === "image" && bindings.src && !source("src")?.editable()) return false;
    if ((part === "all" || part === "decorative") && bindings.isDecorative) return false;
    const attrs = { ...node.attrs };
    const fields = closeHistory(state.tr);
    const resetAttribute = (name: "src" | "alt") => {
      if (bindings[name]) {
        const control = source(name, "media-reset");
        // 未加载的模块不能被当成没有 setter；所有字段先验证再提交正文。
        if (!control) return false;
        if (control.hasSetter)
          return stageBindingValue(fields, host?.bindingForm, control, undefined);
      }
      // 本站省略 alt 会回退媒体库描述；明确重置必须保存空字符串，与 WP 空 alt 一致。
      attrs[name] = name === "alt" ? "" : null;
      if (name === "src" && attrs[EXTRA_ATTRS]?.url !== undefined) {
        const extra = { ...attrs[EXTRA_ATTRS] };
        delete extra.url;
        attrs[EXTRA_ATTRS] = Object.keys(extra).length ? extra : null;
      }
      return true;
    };
    const image = part === "image" || part === "all";
    if (image && !resetAttribute("src")) return false;
    if ((image || part === "alt") && !resetAttribute("alt")) return false;
    if (image) attrs.media = null;
    if (part === "decorative" || part === "all") attrs.isDecorative = null;
    if (dispatch) {
      const body = closeHistory(state.tr);
      body.setNodeMarkup(pos, undefined, attrs);
      if (image) {
        closeImageCaption(body);
        closeImageCaption(fields);
        if (!bindings.caption && node.content.size)
          body.delete(pos + 1, pos + 1 + node.content.size);
      }
      if (state.selection instanceof NodeSelection && state.selection.from === pos)
        body.setSelection(NodeSelection.create(body.doc, pos));
      if (!body.doc.eq(state.doc))
        dispatch(fields.steps.length ? body.setMeta(BEFORE_BODY_HISTORY, fields) : body);
      else if (fields.steps.length) dispatch(fields);
      else if (image) dispatch(closeImageCaption(state.tr));
    }
    return true;
  };
}
