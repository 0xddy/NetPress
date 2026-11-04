import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import { BEFORE_BODY_HISTORY } from "../bindings/field-edits";
import { bindingControl, stageBindingValue, type BindingControlHost } from "../bindings/control";
import { imageAttrsFrom, type MediaInfo } from "../media/service";
import { EXTRA_ATTRS, imageSource } from "../schema/schema";
import { findById } from "../serialize/ids";
import { safeAddress } from "./figure-html";
import { closeImageCaption } from "./image-caption";

export type ImageReplacement =
  | { readonly kind: "media"; readonly item: MediaInfo }
  | { readonly kind: "url"; readonly url: string; readonly size?: string }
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
    if (bindings.src && !source?.editable()) return false;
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
    const adding =
      !attrs.media && (bindings.src ? source?.isOmitted() === true : !imageSource(attrs));
    const addingMedia = replacement.kind === "media" && adding;
    let patch: Record<string, unknown>;
    if (replacement.kind === "media") {
      patch = imageAttrsFrom(replacement.item);
      if (bindings.src && (typeof patch.src !== "string" || !safeAddress(patch.src))) return false;
      patch.alt =
        bindings.src || addingMedia ? replacement.item.alt : attrs.alt || replacement.item.alt;
      if (addingMedia) {
        // 在空态挑选新附件时保留作者的布局，不沿用上一张图片的超链接。
        delete patch.width;
        delete patch.height;
        patch.link ??= "";
        patch.size = replacement.item.display?.size ?? "full";
      } else if (bindings.src) {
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
      const input = replacement.url.trim();
      const url =
        input && !input.startsWith("/") && !/^[a-z][a-z0-9+.-]*:/i.test(input)
          ? `https://${input}`
          : input;
      if (!safeAddress(url)) return false;
      if (url === (bindings.src ? source?.read() : imageSource(attrs))) return true;
      // 直接输入网址保留作者宽高、替代文本与链接，采用编辑页的默认尺寸。
      patch = { src: url, media: null, size: replacement.size ?? "large" };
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
      const separate =
        (replacement.kind === "reset" || replacement.kind === "url" || addingMedia) &&
        tr.steps.length > 0;
      const body = separate ? closeHistory(state.tr) : tr;
      if (replacement.kind === "reset") {
        closeImageCaption(tr);
        closeImageCaption(body);
      }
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
