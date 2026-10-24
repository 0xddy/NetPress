/**
 * NetPress 编辑器 SDK（阶段 1：只有存储格式的类型与 defineBlockEditor 的签名）。
 * 存储格式见 docs/design/18-blocks-editor.html「存储格式：JSON 区块树」。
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

/** 编辑模块收到的参数。 */
export interface BlockEditProps<TAttrs extends BlockAttributes> {
  readonly attrs: TAttrs;
  readonly setAttrs: (patch: Partial<TAttrs>) => void;
  /** 服务端渲染的预览（POST /api/v1/blocks/render，带防抖）。 */
  readonly preview: () => unknown;
}

/** 区块的 JS 编辑模块。没有它时，编辑界面由属性 schema 自动生成。 */
export interface BlockEditorDefinition<TAttrs extends BlockAttributes> {
  readonly edit: (props: BlockEditProps<TAttrs>) => unknown;
}

/** 声明一个区块编辑模块。阶段 7 由编辑器加载并挂到画布。 */
export function defineBlockEditor<TAttrs extends BlockAttributes>(
  definition: BlockEditorDefinition<TAttrs>,
): BlockEditorDefinition<TAttrs> {
  return definition;
}

/** 生成区块 id：短、URL 安全、足够唯一（修订对比与锚点用）。 */
export function newBlockId(): string {
  const bytes = new Uint8Array(6);
  crypto.getRandomValues(bytes);
  return Array.from(bytes, (b) => b.toString(36).padStart(2, "0"))
    .join("")
    .slice(0, 8);
}
