import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import type { CropAsset } from "../media/image-editor";
import { variantOf } from "../media/service";
import { EXTRA_ATTRS } from "../schema/schema";
import { findById } from "../serialize/ids";
import { parseInline, serializeInline } from "../serialize/inline";

/** 用户自定义的区块说明/替代文字保留，原来随附件显示的值才跟随更新。 */
export function syncEditedImage(id: string, source: CropAsset, saved: CropAsset): Command {
  return (state, dispatch) => {
    const target = findById(state.doc, id);
    if (!target || target.node.type.name !== "core_image" || target.node.attrs.media !== source.id)
      return false;
    const { node, pos } = target;
    const bindings = bindingsOf(node);
    if (bindings.src || bindings.media) return false;
    const attrs = { ...node.attrs };
    if (source.id !== saved.id) {
      const requestedSize = typeof attrs.size === "string" ? attrs.size : undefined;
      const prior = variantOf(source, requestedSize);
      const next = variantOf(saved, requestedSize);
      attrs.media = saved.id;
      attrs.src = next.url;
      if (requestedSize && requestedSize !== "full" && !saved.variants?.[requestedSize])
        attrs.size = "full";
      if (!bindings.width && attrs.width === prior.width) attrs.width = next.width ?? null;
      if (!bindings.height && attrs.height === prior.height) attrs.height = next.height ?? null;
      if (!bindings.link && !attrs.isDecorative) {
        if (attrs.link === source.url) attrs.link = saved.url;
        else if (source.link && attrs.link === source.link) attrs.link = saved.link ?? "";
      }
      if (attrs[EXTRA_ATTRS]?.url !== undefined) {
        const extra = { ...attrs[EXTRA_ATTRS] };
        delete extra.url;
        attrs[EXTRA_ATTRS] = Object.keys(extra).length ? extra : null;
      }
    }
    if (
      !attrs.isDecorative &&
      !bindings.alt &&
      source.alt !== saved.alt &&
      (!attrs.alt || attrs.alt === source.alt)
    )
      attrs.alt = saved.alt;
    let content = node.content;
    if (!attrs.isDecorative && !bindings.caption && source.caption !== saved.caption) {
      const current = serializeInline(state.schema, content);
      if (!current || current === (source.caption ?? ""))
        content = parseInline(state.schema, saved.caption ?? "", node);
    }
    const next = node.type.create(attrs, content, node.marks);
    if (dispatch && !node.eq(next)) {
      const tr = closeHistory(state.tr).replaceWith(pos, pos + node.nodeSize, next);
      if (state.selection instanceof NodeSelection && state.selection.from === pos)
        tr.setSelection(NodeSelection.create(tr.doc, pos));
      dispatch(tr);
    }
    return true;
  };
}
