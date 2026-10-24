/**
 * 节点视图表：节点名 → 构造器。图片在 image.ts；图集 / 视频 / 嵌入各一个文件，结构照 image.ts。
 */
import { nodeName } from "../../schema/schema";
import { embedView } from "./embed";
import { galleryView } from "./gallery";
import { imageView } from "./image";
import type { NodeViewMap, ViewContext } from "./types";
import { videoView } from "./video";

export { EMBED_EDIT_EVENT, type NodeViewMap, type ViewContext } from "./types";

/** 建节点视图表。 */
export function createNodeViews(context: ViewContext): NodeViewMap {
  return {
    [nodeName("core/image")]: imageView(context),
    [nodeName("core/gallery")]: galleryView(context),
    [nodeName("core/video")]: videoView(context),
    [nodeName("core/embed")]: embedView(context),
  };
}
