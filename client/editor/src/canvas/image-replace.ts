import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import { imageAttrsFrom, type MediaInfo } from "../media/service";
import { EXTRA_ATTRS, imageSource } from "../schema/schema";
import { findById } from "../serialize/ids";
import { safeAddress } from "./figure-html";

export type ImageReplacement =
  | { readonly kind: "media"; readonly item: MediaInfo }
  | { readonly kind: "url"; readonly url: string }
  | { readonly kind: "reset" };

/** 媒体窗口或上传返回时，仍以打开菜单的图片为目标；已删除的区块不再写入。 */
export function replaceImage(id: string, replacement: ImageReplacement): Command {
  return (state, dispatch) => {
    const target = findById(state.doc, id);
    if (!target || target.node.type.name !== "core_image") return false;
    const { node, pos } = target;
    const bindings = bindingsOf(node);
    if (bindings.src || bindings.media) return false;
    const attrs = { ...node.attrs };
    let patch: Record<string, unknown>;
    if (replacement.kind === "media") {
      patch = imageAttrsFrom(replacement.item);
      patch.alt = attrs.alt || replacement.item.alt;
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
      patch = { src: "", media: null, width: null, height: null, size: null, alt: null };
    }
    for (const [name, value] of Object.entries(patch)) {
      if (name in attrs && !bindings[name]) attrs[name] = value;
    }
    if (attrs[EXTRA_ATTRS]?.url !== undefined) {
      const extra = { ...attrs[EXTRA_ATTRS] };
      delete extra.url;
      attrs[EXTRA_ATTRS] = Object.keys(extra).length ? extra : null;
    }
    if (dispatch) {
      const tr = closeHistory(state.tr).setNodeMarkup(pos, undefined, attrs);
      if (replacement.kind === "reset" && !bindings.caption && node.content.size)
        tr.delete(pos + 1, pos + 1 + node.content.size);
      if (state.selection instanceof NodeSelection && state.selection.from === pos)
        tr.setSelection(NodeSelection.create(tr.doc, pos));
      dispatch(tr);
    }
    return true;
  };
}
