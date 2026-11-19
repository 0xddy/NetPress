/** 图库父工具栏与新图插入共用链接补丁；图片子块始终保存自己的设置。 */
import { imageSource } from "../schema/schema";

export type GalleryLinkMode = "none" | "media" | "attachment" | "lightbox";

export function galleryImageLinkAttrs(
  mode: unknown,
  attrs: Readonly<Record<string, unknown>>,
  media?: { readonly url: string; readonly attachmentUrl?: string | undefined } | null,
  themeLightboxEnabled = false,
): Record<string, unknown> {
  const destination = mode === "media" || mode === "attachment" ? mode : "none";
  const link =
    destination === "media"
      ? media?.url || imageSource(attrs)
      : destination === "attachment"
        ? media?.attachmentUrl ||
          (attrs.linkDestination === "attachment" && typeof attrs.link === "string"
            ? attrs.link
            : "")
        : "";
  const lightbox =
    mode === "lightbox"
      ? themeLightboxEnabled
        ? null
        : { enabled: true }
      : mode === "media" || mode === "attachment"
        ? themeLightboxEnabled
          ? { enabled: false }
          : null
        : null;
  return { link, linkDestination: destination, lightbox };
}
