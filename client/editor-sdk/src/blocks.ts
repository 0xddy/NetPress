/**
 * 存储格式的类型：JSON 区块树（docs/design/18-blocks-editor.html「存储格式：JSON 区块树」）。
 */

/** 区块属性：按区块的 schema 校验，服务端为准。 */
export type BlockAttributes = Record<string, unknown>;

/** 可见性：false 从发布内容省略；viewport 中为 false 的设备保留标记但隐藏。 */
export type BlockVisibility = false | { readonly viewport?: Readonly<Record<string, boolean>> };

/** 属性绑定：属性的值由数据源在渲染时给（`{ source: "core/field", args: { key: "venue" } }`）。 */
export interface BlockBinding {
  readonly source: string;
  readonly args?: Readonly<Record<string, unknown>>;
}

/** 一个区块：稳定 id、类型、属性、可选子区块、可选属性绑定。 */
export interface Block<TAttrs extends BlockAttributes = BlockAttributes> {
  readonly id: string;
  readonly type: string;
  /** 编辑器显示名称；不改变区块类型与正文。 */
  readonly name?: string;
  readonly visibility?: BlockVisibility;
  /** 属性结构的版本；没有表示 1。 */
  readonly v?: number;
  readonly attrs?: TAttrs;
  /** 服务端保存时标记属性需要检查；修正后再次保存会清除。 */
  readonly needsReview?: boolean;
  readonly children?: readonly Block[];
  /** 属性名 → 数据源；与原始属性分开存储，解除绑定后恢复原值。 */
  readonly bindings?: Readonly<Record<string, BlockBinding>>;
  /** 以这个区块为锚点时不再自动插的钩子区块（区块钩子；WordPress 的 `metadata.ignoredHookedBlocks`）。 */
  readonly ignoredHookedBlocks?: readonly string[];
}

/** 区块树根：版本号 + 顶层区块。 */
export interface BlockTree {
  readonly v: 1;
  readonly blocks: readonly Block[];
  /** 整篇正文作为锚点（`core/post-content`）时不再自动插的钩子区块。 */
  readonly ignoredHookedBlocks?: readonly string[];
}

/** 生成区块 id：短、URL 安全、足够唯一（修订对比与锚点用）。 */
export function newBlockId(): string {
  const bytes = new Uint8Array(6);
  crypto.getRandomValues(bytes);
  return Array.from(bytes, (b) => b.toString(36).padStart(2, "0"))
    .join("")
    .slice(0, 8);
}
