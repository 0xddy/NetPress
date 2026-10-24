/**
 * 节点视图表：节点名 → 构造器。图片在 image.ts；图集 / 视频 / 嵌入各一个文件，结构照 image.ts；
 * 插件区块（以及任何带编辑模块的原子区块）走 plugin.tsx。
 */
import type { BlockDefinition } from "../../schema/definitions";
import { nodeName } from "../../schema/schema";
import type { Codec } from "../../serialize/json";
import { embedView } from "./embed";
import { galleryView } from "./gallery";
import { imageView } from "./image";
import { pluginView, usesPluginView } from "./plugin";
import type { NodeViewMap, ViewContext } from "./types";
import { videoView } from "./video";

export { EMBED_EDIT_EVENT, type NodeViewMap, type PluginSupport, type ViewContext } from "./types";

/** 建节点视图表；给了 codec 与定义才登记插件区块的视图。 */
export function createNodeViews(
  context: ViewContext,
  codec?: Codec,
  definitions: readonly BlockDefinition[] = [],
): NodeViewMap {
  const views: NodeViewMap = {
    [nodeName("core/image")]: imageView(context),
    [nodeName("core/gallery")]: galleryView(context),
    [nodeName("core/video")]: videoView(context),
    [nodeName("core/embed")]: embedView(context),
  };
  if (!codec) return views;
  for (const definition of definitions) {
    const name = nodeName(definition.name);
    if (!(name in views) && usesPluginView(definition))
      views[name] = pluginView(context, codec, definition);
  }
  return views;
}
