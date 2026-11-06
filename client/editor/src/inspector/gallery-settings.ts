/** 图库设置同步到真实图片子块，地址只来自媒体服务。 */
import type { Node } from "prosemirror-model";
import type { Command } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockMarkup } from "../canvas/blocks";
import type { MediaInfo } from "../media/service";
import { findById } from "../serialize/ids";
import { newId } from "../serialize/ids";
import { imageAttrsFrom } from "../media/service";
import { parseInline } from "../serialize/inline";
import { canInsertChildren, canRemoveBlock } from "../canvas/locks";
import { galleryImageLinkAttrs } from "../toolbar/gallery-links";

export function attachedGallery(node: Node): boolean {
  return node.attrs.dynamicContent?.source === "core/attached-media";
}

/** 模式转换使用一个事务，保留总说明与原父属性。 */
export function gallerySourceCommand(id: string, source: unknown, media?: readonly MediaInfo[], expected?: Node, lightbox = false): Command {
  return (state, dispatch, view) => {
    const found = findById(state.doc, id);
    if (view?.editable === false || !found || found.node.type.name !== "core_gallery" || (expected && found.node !== expected) ||
      Object.keys(bindingsOf(found.node)).length > 0 || !canRemoveBlock(state.doc, found.pos) || !canInsertChildren(state.doc, found.pos) ||
      galleryImages(found.node).some(({ node, offset }) => Object.keys(bindingsOf(node)).length > 0 || !canRemoveBlock(state.doc, found.pos + 1 + offset))) return false;
    const caption = found.node.lastChild;
    if (!caption || !state.schema.nodes.core_image) return false;
    const images = (media ?? []).filter(info => info.mimeType.startsWith("image/")).map(info => {
      const attrs = { ...imageAttrsFrom(info), id: newId(), alt: info.alt,
        ...galleryImageLinkAttrs(found.node.attrs.linkTo, imageAttrsFrom(info), info, lightbox),
        ...galleryImageSettingsAttrs(found.node.attrs, info),
        ...(found.node.attrs.aspectRatio && found.node.attrs.aspectRatio !== "auto" ? { scale: "cover" } : {}) };
      const type = state.schema.nodes.core_image!;
      return type.create(attrs, parseInline(state.schema, info.caption ?? "", type.create(attrs)));
    });
    dispatch?.(closeHistory(state.tr).replaceWith(found.pos, found.pos + found.node.nodeSize,
      found.node.type.create({ ...found.node.attrs, dynamicContent: source }, [...images, caption])));
    return true;
  };
}

/** 列表直接走服务端排序，不能在最新一页上倒序冒充最早一页。 */
export async function attachedGalleryMedia(apiBase: string, contentId: number, node: Node, signal?: AbortSignal): Promise<readonly MediaInfo[]> {
  const args = node.attrs.dynamicContent?.args;
  const query = new URLSearchParams({ attachedTo: String(contentId), mime: "image/", orderBy: args?.orderBy === "title" ? "title" : "date", order: args?.order === "asc" ? "asc" : "desc", pageSize: "100" });
  const response = await fetch(`${apiBase}/media?${query}`, { credentials: "same-origin", ...(signal ? { signal } : {}) });
  if (!response.ok) throw new Error("Gallery.AttachedImagesFailed");
  const page = await response.json() as { items?: MediaInfo[] };
  if (!Array.isArray(page.items)) throw new Error("Gallery.AttachedImagesFailed");
  return page.items.map(info => ({ ...info, ...((info as MediaInfo & { link?: string }).link ? { attachmentUrl: (info as MediaInfo & { link: string }).link } : {}) }));
}

export interface GalleryImageSettings {
  readonly sizeSlug?: string;
  readonly aspectRatio?: string;
  readonly linkTarget?: string | null;
}

/** 新图继承父设置也用此补丁；不存在的档保留旧地址、尺寸与档名。 */
export function galleryImageSettingsAttrs(
  settings: GalleryImageSettings,
  media?: MediaInfo | null,
  attrs: Readonly<Record<string, unknown>> = {},
): Record<string, unknown> {
  const patch: Record<string, unknown> = {};
  if (settings.sizeSlug !== undefined && media) {
    const chosen = settings.sizeSlug === "full" ? media : media.variants?.[settings.sizeSlug];
    if (chosen?.url)
      Object.assign(patch, { size: settings.sizeSlug, src: chosen.url, width: null, height: null });
  }
  if (settings.aspectRatio !== undefined)
    patch.aspectRatio = settings.aspectRatio === "auto" ? null : settings.aspectRatio;
  if (settings.linkTarget !== undefined) {
    patch.linkTarget = settings.linkTarget === "_blank" ? "_blank" : null;
    // WP 图库只去除 noopener；作者其他关系和中间空白原样保留。
    const rel = typeof attrs.rel === "string" ? attrs.rel : null;
    const stripped = rel?.replace(/\bnoopener\b/gi, "");
    patch.rel = stripped !== rel ? stripped?.trim() || null : rel;
  }
  return patch;
}

export function galleryImages(node: Node): { node: Node; offset: number }[] {
  const images: { node: Node; offset: number }[] = [];
  node.forEach((child, offset) => {
    if (child.type.name === "core_image") images.push({ node: child, offset });
  });
  return images;
}

/** 父子更新必须一起成功，绑定字段不允许部分写入。 */
export function gallerySettingsCommand(
  id: string,
  patch: Readonly<Record<string, unknown>>,
  media: ReadonlyMap<number, MediaInfo | null> = new Map(),
  snapshot?: Node,
): Command {
  return (state, dispatch) => {
    const found = findById(state.doc, id);
    if (
      !found ||
      found.node.type.name !== "core_gallery" ||
      blockTarget(state)?.node.attrs.id !== id ||
      (snapshot && !found.node.eq(snapshot)) ||
      Object.keys(patch).some((key) => bindingsOf(found.node)[key])
    )
      return false;
    const settings: GalleryImageSettings = {
      ...(typeof patch.sizeSlug === "string" ? { sizeSlug: patch.sizeSlug } : {}),
      ...(typeof patch.aspectRatio === "string" ? { aspectRatio: patch.aspectRatio } : {}),
      ...("linkTarget" in patch
        ? { linkTarget: patch.linkTarget === "_blank" ? "_blank" : null }
        : {}),
    };
    const children = galleryImages(found.node);
    const keys = [
      ...(settings.sizeSlug !== undefined
        ? ["size", "src", "url", "media", "width", "height"]
        : []),
      ...(settings.aspectRatio !== undefined ? ["aspectRatio"] : []),
      ...(settings.linkTarget !== undefined ? ["linkTarget", "rel"] : []),
    ];
    if (children.some(({ node }) => keys.some((key) => bindingsOf(node)[key]))) return false;
    if (dispatch) {
      const tr = closeHistory(state.tr);
      for (const { node, offset } of children) {
        const childPatch = galleryImageSettingsAttrs(
          settings,
          media.get(node.attrs.media as number),
          node.attrs,
        );
        if (Object.keys(childPatch).length)
          setBlockMarkup(tr, found.pos + 1 + offset, { ...node.attrs, ...childPatch });
      }
      setBlockMarkup(tr, found.pos, { ...found.node.attrs, ...patch });
      dispatch(tr);
    }
    return true;
  };
}
