/**
 * 存储格式的类型：JSON 区块树（docs/design/18-blocks-editor.html「存储格式：JSON 区块树」）。
 */

/** 区块属性：按区块的 schema 校验，服务端为准。 */
export type BlockAttributes = Record<string, unknown>;

/** 一个区块：稳定 id、类型、属性、可选子区块。 */
export interface Block<TAttrs extends BlockAttributes = BlockAttributes> {
  readonly id: string;
  readonly type: string;
  /** 属性结构的版本；没有表示 1。 */
  readonly v?: number;
  readonly attrs?: TAttrs;
  readonly children?: readonly Block[];
}

/** 区块树根：版本号 + 顶层区块。 */
export interface BlockTree {
  readonly v: 1;
  readonly blocks: readonly Block[];
}

/** 生成区块 id：短、URL 安全、足够唯一（修订对比与锚点用）。 */
export function newBlockId(): string {
  const bytes = new Uint8Array(6);
  crypto.getRandomValues(bytes);
  return Array.from(bytes, (b) => b.toString(36).padStart(2, "0"))
    .join("")
    .slice(0, 8);
}
