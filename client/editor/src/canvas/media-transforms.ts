/** WordPress 的图片、视频、封面及媒体与文字的直接变换。 */
import { Fragment, type Node, type NodeType } from "prosemirror-model";
import { EXTRA_ATTRS, NAME_ATTR, VISIBILITY_ATTR, nodeName } from "../schema/schema";
import { newId } from "../serialize/ids";
import { captionedNode } from "../serialize/json";

const COVER = "core/cover";
const MEDIA_TEXT = "core/media-text";
const IMAGE = "core/image";
const VIDEO = "core/video";

export function isMediaLayout(source: Node): boolean {
  return source.type.name === "core_cover" || source.type.name === "core_media_text";
}

export function directMediaTransformNames(source: Node): readonly string[] {
  const a = source.attrs;
  switch (source.type.name) {
    case "core_image":
    case "core_video":
      return [COVER, MEDIA_TEXT];
    case "core_media_text":
      return a.mediaUrl || a.mediaId
        ? [COVER, a.mediaType === "video" ? VIDEO : IMAGE]
        : [COVER, IMAGE, VIDEO];
    case "core_cover":
      // 原生图文的保存结构只承载本地图片和视频。
      if (a.backgroundType === "embed-video") return [];
      if (a.useFeaturedImage) return [MEDIA_TEXT];
      if (a.src || a.media)
        return [MEDIA_TEXT, a.backgroundType === "video" ? VIDEO : IMAGE];
      return a.overlayColor || a.customOverlayColor || a.overlayGradient || a.customOverlayGradient
        ? [MEDIA_TEXT] : [MEDIA_TEXT, IMAGE, VIDEO];
    default:
      return [];
  }
}

export function directMediaReplacement(source: Node, target: NodeType, allocate: boolean): Node | null {
  const a = source.attrs;
  const fromCover = source.type.name === "core_cover";
  const fromMediaText = source.type.name === "core_media_text";
  const mediaType = fromCover ? a.backgroundType : fromMediaText ? a.mediaType :
    source.type.name === "core_video" ? "video" : "image";
  const media = fromMediaText ? a.mediaId : a.media;
  const src = (fromMediaText ? a.mediaUrl : a.src) || "";
  const alt = (fromMediaText ? a.mediaAlt : a.alt) || "";
  const id = a.id ?? (allocate ? newId() : null);
  const retained = { id, anchor: a.anchor, lock: a.lock, [NAME_ATTR]: a[NAME_ATTR], [VISIBILITY_ATTR]: a[VISIBILITY_ATTR] };

  if (target.name === "core_image" || target.name === "core_video") {
    const caption = fromCover ? a[EXTRA_ATTRS]?.title : null;
    const layout = fromCover ? { align: a.align } : {};
    const leaf = target.name === "core_image"
      ? { alt, ...(fromCover ? { duotone: a.duotone, duotonePreset: a.duotonePreset } : {}) }
      : { playsInline: false, keepEmptyFrame: !src && !media };
    return captionedNode(target, { ...retained, ...layout, ...leaf, media, src },
      typeof caption === "string" ? caption : "");
  }

  const paragraph = target.schema.nodes[nodeName("core/paragraph")];
  const layoutSource = fromCover || fromMediaText;
  let content = layoutSource ? source.content : undefined;
  if (!content?.size) {
    if (!paragraph) return null;
    const caption = target.name === "core_cover" && !layoutSource;
    const text = paragraph.createChecked(
      { id: allocate ? newId() : null, ...(caption ? { align: "center", fontSize: "large" } : {}) },
      caption ? source.content : undefined,
    );
    content = Fragment.from(text);
  }

  if (target.name === "core_media_text") {
    const colors = fromCover ? {
      backgroundColor: a.overlayColor,
      customBackgroundColor: a.customOverlayGradient ? null : a.customOverlayColor,
      gradient: a.overlayGradient,
      customGradient: a.customOverlayGradient,
      textColor: a.textColor,
      customTextColor: a.customTextColor,
      align: a.align,
      useFeaturedImage: a.useFeaturedImage,
      templateLock: a.templateLock,
    } : {};
    return target.createChecked({
      ...retained, ...colors, mediaId: media, mediaUrl: src, mediaAlt: alt, mediaType,
    }, content);
  }

  const appearance = fromMediaText ? {
    overlayColor: a.backgroundColor,
    customOverlayColor: a.customGradient ? null : a.customBackgroundColor,
    overlayGradient: a.gradient,
    customOverlayGradient: a.customGradient,
    textColor: a.textColor,
    customTextColor: a.customTextColor,
    focalPoint: a.focalPoint,
    useFeaturedImage: a.useFeaturedImage,
    templateLock: a.templateLock,
  } : { duotone: a.duotone, duotonePreset: a.duotonePreset };
  return target.createChecked({
    ...retained, ...appearance,
    align: a.align, media, src, alt, backgroundType: mediaType ?? "image",
    dimRatio: fromMediaText && !src && !media && !a.useFeaturedImage ? 100 : 50,
  }, content);
}
