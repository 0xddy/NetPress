import type { Node } from "prosemirror-model";
import type { Command } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import type { MediaInfo } from "../media/service";
import { findById } from "../serialize/ids";
import { setBlockMarkup } from "./blocks";

export const mediaTextWidthPreviewEvent = "npe:media-text-width-preview";

export interface MediaTextWidthPreview {
  readonly id: string;
  readonly width: number | null;
}

const SOURCE_FIELDS = ["mediaId", "mediaUrl", "mediaType", "useFeaturedImage"] as const;
export const MEDIA_TEXT_FIELDS = [
  ...SOURCE_FIELDS,
  "mediaAlt",
  "mediaPosition",
  "mediaWidth",
  "mediaSizeSlug",
  "mediaLink",
  "linkDestination",
  "href",
  "linkTarget",
  "rel",
  "linkClass",
  "isStackedOnMobile",
  "verticalAlignment",
  "imageFill",
  "focalPoint",
  "allowedBlocks",
] as const;
const fields = new Set<string>(MEDIA_TEXT_FIELDS);

/** 按稳定区块ID回写媒体设置，迟到选择不能覆盖已替换的媒体或新的绑定来源。 */
export function setMediaTextAttrs(
  id: string,
  patch: Readonly<Record<string, unknown>>,
  expected?: Node,
): Command {
  return (state, dispatch, view) => {
    if (view?.isDestroyed || view?.editable === false) return false;
    const found = findById(state.doc, id);
    if (!found || found.node.type.name !== "core_media_text") return false;
    const { node, pos } = found;
    if (
      expected &&
      (expected.attrs.id !== id ||
        SOURCE_FIELDS.some((name) => node.attrs[name] !== expected.attrs[name]))
    )
      return false;
    const bindings = bindingsOf(node);
    if (Object.keys(patch).some((key) => !fields.has(key) || !(key in node.attrs) || bindings[key]))
      return false;
    if (dispatch)
      dispatch(
        setBlockMarkup(closeHistory(state.tr), pos, { ...node.attrs, ...patch }).scrollIntoView(),
      );
    return true;
  };
}

/** 媒体库与上传共用同一组来源、链接和替代文本更新；正文始终保留。 */
export function setMediaTextMedia(id: string, info: MediaInfo, expected?: Node): Command {
  return (state, dispatch, view) => {
    const node = findById(state.doc, id)?.node;
    if (!node || !/^(image|video)\//.test(info.mimeType)) return false;
    const video = info.mimeType.startsWith("video/");
    const destination = video ? null : (node.attrs.linkDestination ?? "none");
    return setMediaTextAttrs(
      id,
      {
        mediaId: info.id,
        mediaUrl: (!video && info.variants?.large?.url) || info.url,
        mediaType: video ? "video" : "image",
        mediaAlt: info.alt ?? "",
        mediaLink: info.attachmentUrl ?? null,
        useFeaturedImage: false,
        focalPoint: null,
        linkDestination: destination,
        href:
          video || destination === "none"
            ? null
            : destination === "media"
              ? info.url
              : destination === "attachment"
                ? (info.attachmentUrl ?? null)
                : node.attrs.href,
      },
      expected,
    )(state, dispatch, view);
  };
}

/** 原生特色图切换清空静态来源和链接，避免把前一张图片误当成当前文章特色图。 */
export function toggleMediaTextFeatured(id: string): Command {
  return (state, dispatch, view) => {
    const node = findById(state.doc, id)?.node;
    if (!node) return false;
    return setMediaTextAttrs(id, {
      imageFill: false,
      mediaType: "image",
      mediaId: null,
      mediaUrl: "",
      mediaAlt: "",
      mediaLink: null,
      linkDestination: null,
      linkTarget: null,
      linkClass: null,
      rel: null,
      href: null,
      useFeaturedImage: node.attrs.useFeaturedImage !== true,
    })(state, dispatch, view);
  };
}
