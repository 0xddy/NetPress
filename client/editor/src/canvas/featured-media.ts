import { __ } from "@netpress/editor-sdk";
import type { EditorView } from "prosemirror-view";
import type { MediaService } from "../media/service";
import { findById } from "../serialize/ids";
import { blockEditingMode } from "./editing-mode";
import { queryContext } from "./query";

interface FeaturedMediaContext {
  readonly media: MediaService;
  readonly featuredMediaId?: (() => number | null) | undefined;
  readonly setFeaturedMediaId?: ((id: number | null) => void) | undefined;
}

/** 特色图是宿主文章的元数据，循环项和锁定区块只负责显示。 */
export function editableFeaturedBlock(view: EditorView, id: string) {
  if (view.isDestroyed || !view.editable) return null;
  const target = findById(view.state.doc, id);
  if (target?.node.type.name !== "core_post_featured_image" || queryContext(view.state, target.pos) ||
    blockEditingMode(view.state, target.pos) !== "default") return null;
  return target;
}

export async function chooseFeaturedMedia(view: EditorView, id: string, context: FeaturedMediaContext, file?: File) {
  if (!context.setFeaturedMediaId || !editableFeaturedBlock(view, id) ||
    (file ? !context.media.canUpload : !context.media.canPick)) return;
  const before = context.featuredMediaId?.();
  if (file && !file.type.startsWith("image/")) throw new Error(__("ImageReplace.Unavailable"));
  const item = file ? await context.media.upload(file) : (await context.media.pick({
    mime: "image/", title: __("PostSummary.FeaturedImage"), button: __("PostSummary.SetFeaturedImage"),
  }))?.[0];
  if (!item || !editableFeaturedBlock(view, id) || context.featuredMediaId?.() !== before) return;
  if (!item.mimeType.startsWith("image/")) throw new Error(__("ImageReplace.Unavailable"));
  context.setFeaturedMediaId(item.id);
}
