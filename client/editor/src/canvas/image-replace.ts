import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import { BEFORE_BODY_HISTORY } from "../bindings/field-edits";
import { bindingControl, stageBindingValue, type BindingControlHost } from "../bindings/control";
import { imageAttrsFrom, type MediaInfo } from "../media/service";
import { EXTRA_ATTRS, imageSource } from "../schema/schema";
import { findById } from "../serialize/ids";
import { safeAddress } from "./figure-html";

export type ImageReplacement =
  | { readonly kind: "media"; readonly item: MediaInfo }
  | { readonly kind: "url"; readonly url: string }
  | { readonly kind: "reset" };

/** 媒体窗口或上传返回时，仍以打开菜单的图片为目标；已删除的区块不再写入。 */
export function replaceImage(
  id: string,
  replacement: ImageReplacement,
  host?: BindingControlHost,
): Command {
  return (state, dispatch) => {
    const target = findById(state.doc, id);
    if (!target || target.node.type.name !== "core_image") return false;
    const { node, pos } = target;
    const bindings = bindingsOf(node);
    if (bindings.media) return false;
    const source =
      bindings.src && host
        ? bindingControl(host, node, () => findById(host.view.state.doc, id)?.pos, "src")
        : undefined;
    if (bindings.src && (!source?.editable() || replacement.kind === "url")) return false;
    const altSource =
      bindings.src && bindings.alt && replacement.kind !== "url" && host
        ? bindingControl(host, node, () => findById(host.view.state.doc, id)?.pos, "alt")
        : undefined;
    if (
      bindings.src &&
      bindings.alt &&
      replacement.kind !== "url" &&
      (!altSource || (altSource.hasSetter && !altSource.editable()))
    )
      return false;
    const attrs = { ...node.attrs };
    let patch: Record<string, unknown>;
    if (replacement.kind === "media") {
      patch = imageAttrsFrom(replacement.item);
      if (bindings.src && (typeof patch.src !== "string" || !safeAddress(patch.src))) return false;
      patch.alt = bindings.src ? replacement.item.alt : attrs.alt || replacement.item.alt;
      if (bindings.src) {
        // 媒体固有尺寸不是作者的显式布局；更换来源地址不能凭空新增宽高。
        if (attrs.width == null) delete patch.width;
        if (attrs.height == null) delete patch.height;
        patch.size = replacement.item.display?.size ?? "full";
      }
      if (attrs.isDecorative === true) {
        patch.alt = "";
        patch.link = "";
      }
    } else if (replacement.kind === "url") {
      const url = replacement.url.trim();
      if (!safeAddress(url)) return false;
      if (url === imageSource(attrs)) return true;
      patch = { src: url, media: null, width: null, height: null };
    } else {
      patch = { src: "", media: null, alt: null };
    }
    for (const [name, value] of Object.entries(patch)) {
      if (name in attrs && !bindings[name]) attrs[name] = value;
    }
    if (altSource?.hasSetter === false) {
      // WP 媒体替换仍更新只读 alt 的独立回退，当前来源值与绑定元数据保持原样。
      attrs.alt = patch.alt;
    }
    if (!bindings.src && attrs[EXTRA_ATTRS]?.url !== undefined) {
      const extra = { ...attrs[EXTRA_ATTRS] };
      delete extra.url;
      attrs[EXTRA_ATTRS] = Object.keys(extra).length ? extra : null;
    }
    const tr = closeHistory(state.tr);
    if (
      bindings.src &&
      !stageBindingValue(
        tr,
        host?.bindingForm,
        source,
        replacement.kind === "reset" ? undefined : String(patch.src ?? ""),
      )
    )
      return false;
    if (
      altSource?.hasSetter &&
      !stageBindingValue(
        tr,
        host?.bindingForm,
        altSource,
        replacement.kind === "reset" ? undefined : String(patch.alt ?? ""),
      )
    )
      return false;
    if (dispatch) {
      const separate = replacement.kind === "reset" && tr.steps.length > 0;
      const body = separate ? closeHistory(state.tr) : tr;
      body.setNodeMarkup(pos, undefined, attrs);
      if (replacement.kind === "reset" && !bindings.caption && node.content.size)
        body.delete(pos + 1, pos + 1 + node.content.size);
      if (state.selection instanceof NodeSelection && state.selection.from === pos)
        body.setSelection(NodeSelection.create(body.doc, pos));
      if (separate && !body.doc.eq(state.doc)) dispatch(body.setMeta(BEFORE_BODY_HISTORY, tr));
      else dispatch(separate ? tr : body);
    }
    return true;
  };
}
