/**
 * 节点视图（NodeView）的公共契约：画布里由编辑器自己画的区块——图片、图集、视频、嵌入、插件区块、同步样板——都按这里的上下文拿依赖。
 * 节点视图只做「这一块怎么画、空态 / 上传中 / 找不到怎么显示、块内的按钮做什么」；
 * 改文档一律走 view.dispatch（setNodeMarkup / delete），不自己攒状态。
 */
import type { BlockEditContext, PreviewClient, PreviewTemplatePart } from "@netpress/editor-sdk";
import type { NodeViewConstructor } from "prosemirror-view";
import type { MediaService } from "../../media/service";
import type { SiteIdentityStore } from "../../site-identity";
import type { PatternService } from "../../patterns/service";
import type { ModuleRegistry } from "../../plugins/modules";
import type { PostTextEditor } from "../../post-text";
import type { PostDiscussionEditor } from "../../post-discussion";
import type { RelatedDiscussions } from "../../related-discussions";
import type { QueryFieldDrafts } from "../../bindings/query-field-drafts";
import type { FeaturedImageState } from "../featured-media";
import type { createBindingModules } from "../../plugins/binding-modules";

export interface TemplatePartPreviews {
  get(slug: string): PreviewTemplatePart | undefined;
  subscribe(slug: string, listener: () => void): (() => void) | undefined;
}

/** 插件区块要的三样：服务端预览客户端、编辑模块注册表、给编辑模块看的宿主信息。没有宿主（验证页、测试）时没有。 */
export interface PluginSupport {
  readonly bindingModules?: ReturnType<typeof createBindingModules>;
  readonly preview: PreviewClient;
  readonly modules: ModuleRegistry;
  readonly host: BlockEditContext;
  readonly templatePartPreviews?: TemplatePartPreviews;
}

/** 节点视图拿到的依赖。 */
export interface ViewContext {
  readonly insidePatternInstance?: boolean | undefined;
  readonly regionNavigation?: boolean | undefined;
  readonly postText?: PostTextEditor | undefined;
  readonly discussion?: PostDiscussionEditor | undefined;
  /** 模板编辑器仅向查询后代提供外层文章端口，不影响无文章上下文的表单。 */
  readonly queryDiscussion?: PostDiscussionEditor | undefined;
  readonly relatedDiscussions?: RelatedDiscussions | undefined;
  readonly siteIdentity?: SiteIdentityStore | undefined;
  readonly bindingForm?: HTMLFormElement | null | undefined;
  readonly queryFieldDrafts?: QueryFieldDrafts | undefined;
  readonly featuredMediaId?: (() => number | null) | undefined;
  readonly setFeaturedMediaId?: ((id: number | null) => void) | undefined;
  readonly featuredImage?: (() => FeaturedImageState) | undefined;
  readonly setFeaturedImage?: ((next: FeaturedImageState) => void) | undefined;
  readonly media: MediaService;
  /** 读屏播报（上传成功 / 失败、换了图）。 */
  readonly announce: (text: string) => void;
  /** 画布事件总线：工具栏与节点视图之间不经过文档的消息（见 EMBED_EDIT_EVENT）。 */
  readonly events: EventTarget;
  /** 插件区块的依赖；没有时插件区块画成静态占位。 */
  readonly plugins?: PluginSupport | undefined;
  /** 样板服务（同步样板的小标要样板的名字）；没有时小标只写编号。 */
  readonly patterns?: PatternService | undefined;
}

/** 工具栏「更换地址」→ 嵌入的节点视图打开地址表单。detail: { pos: 节点位置 }。 */
export const EMBED_EDIT_EVENT = "npe:embed-edit";
/** 嵌入解析状态变化时同步该块的工具栏。 */
export const EMBED_STATE_EVENT = "npe:embed-state";

/** 工具栏与侧栏打开自定义 HTML 代码弹窗；detail: { pos: 节点位置 }。 */
export const HTML_EDIT_EVENT = "npe:html-edit";

/** 节点名 → 视图构造器。 */
export type NodeViewMap = Record<string, NodeViewConstructor>;
