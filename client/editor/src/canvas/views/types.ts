/**
 * 节点视图（NodeView）的公共契约：画布里由编辑器自己画的区块——图片、图集、视频、嵌入——都按这里的上下文拿依赖。
 * 节点视图只做「这一块怎么画、空态 / 上传中 / 找不到怎么显示、块内的按钮做什么」；
 * 改文档一律走 view.dispatch（setNodeMarkup / delete），不自己攒状态。
 */
import type { NodeViewConstructor } from "prosemirror-view";
import type { MediaService } from "../../media/service";

/** 节点视图拿到的依赖。 */
export interface ViewContext {
  readonly media: MediaService;
  /** 读屏播报（上传成功 / 失败、换了图）。 */
  readonly announce: (text: string) => void;
  /** 画布事件总线：工具栏与节点视图之间不经过文档的消息（见 EMBED_EDIT_EVENT）。 */
  readonly events: EventTarget;
}

/** 工具栏「更换地址」→ 嵌入的节点视图打开地址表单。detail: { pos: 节点位置 }。 */
export const EMBED_EDIT_EVENT = "npe:embed-edit";

/** 节点名 → 视图构造器。 */
export type NodeViewMap = Record<string, NodeViewConstructor>;
