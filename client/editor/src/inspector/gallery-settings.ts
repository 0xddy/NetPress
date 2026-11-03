/** 图库设置同步到真实图片子块，地址只来自媒体服务。 */
import type { Node } from "prosemirror-model";
import type { Command } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockMarkup } from "../canvas/blocks";
import type { MediaInfo } from "../media/service";
import { findById } from "../serialize/ids";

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
