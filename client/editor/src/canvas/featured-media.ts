import { __ } from "@netpress/editor-sdk";
import type { EditorView } from "prosemirror-view";
import type { MediaService } from "../media/service";
import { findById } from "../serialize/ids";
import { blockEditingMode } from "./editing-mode";
import { safeInlineImageSource } from "./figure-html";
import { queryContext } from "./query";

/** 宿主文章的特色图状态（本地媒体 ID 与外部图片地址互斥）。 */
export interface FeaturedImageState {
  readonly mediaId: number | null;
  readonly url: string | null;
  readonly alt: string | null;
}

export const EMPTY_FEATURED_IMAGE: FeaturedImageState = {
  mediaId: null,
  url: null,
  alt: null,
};

export const MAX_FEATURED_ALT_LENGTH = 500;

export function hasFeaturedImage(state: FeaturedImageState | null | undefined): boolean {
  return !!state && (state.mediaId !== null || !!state.url);
}

export function featuredImageKey(state: FeaturedImageState | null | undefined): string {
  return state ? JSON.stringify([state.mediaId, state.url, state.alt]) : "null";
}

export function safeFeaturedUrl(value: string): string | null {
  const trimmed = value.trim();
  return safeInlineImageSource(trimmed) ? trimmed : null;
}

interface FeaturedMediaContext {
  readonly media: MediaService;
  readonly featuredMediaId?: (() => number | null) | undefined;
  readonly setFeaturedMediaId?: ((id: number | null) => void) | undefined;
  readonly featuredImage?: (() => FeaturedImageState) | undefined;
  readonly setFeaturedImage?: ((next: FeaturedImageState) => void) | undefined;
}

function readState(context: FeaturedMediaContext): FeaturedImageState {
  return (
    context.featuredImage?.() ?? {
      mediaId: context.featuredMediaId?.() ?? null,
      url: null,
      alt: null,
    }
  );
}

function writeMedia(context: FeaturedMediaContext, id: number): void {
  if (context.setFeaturedImage) {
    context.setFeaturedImage({ mediaId: id, url: null, alt: null });
  } else {
    context.setFeaturedMediaId?.(id);
  }
}

/** 特色图是宿主文章的元数据，循环项和锁定区块只负责显示。 */
export function editableFeaturedBlock(view: EditorView, id: string) {
  if (view.isDestroyed || !view.editable) return null;
  const target = findById(view.state.doc, id);
  if (
    target?.node.type.name !== "core_post_featured_image" ||
    queryContext(view.state, target.pos) ||
    blockEditingMode(view.state, target.pos) !== "default"
  )
    return null;
  return target;
}

export async function chooseFeaturedMedia(
  context: FeaturedMediaContext,
  canEdit: () => boolean,
  file?: File,
) {
  if (
    (!context.setFeaturedImage && !context.setFeaturedMediaId) ||
    !canEdit() ||
    (file ? !context.media.canUpload : !context.media.canPick)
  )
    return;
  const before = featuredImageKey(readState(context));
  if (file && !file.type.startsWith("image/")) throw new Error(__("ImageReplace.Unavailable"));
  const item = file
    ? await context.media.upload(file)
    : (
        await context.media.pick({
          mime: "image/",
          title: __("PostSummary.FeaturedImage"),
          button: __("PostSummary.SetFeaturedImage"),
        })
      )?.[0];
  if (!item || !canEdit() || featuredImageKey(readState(context)) !== before) return;
  if (!item.mimeType.startsWith("image/")) throw new Error(__("ImageReplace.Unavailable"));
  writeMedia(context, item.id);
}
