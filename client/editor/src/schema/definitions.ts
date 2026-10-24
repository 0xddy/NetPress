/**
 * 区块定义（编辑器需要的那一半）。第 2 周起由 `GET /api/v1/blocks` 提供，这里是核心区块的本地镜像，
 * 用于第 1 周的技术验证与离线测试；形状与服务端 BlockDefinition 保持一致。
 */

/** 属性类型：JSON Schema 子集 + CMS 专用类型。 */
export type AttributeType =
  | "string"
  | "integer"
  | "number"
  | "boolean"
  | "enum"
  | "array"
  | "object"
  | "richtext"
  | "media"
  | "ref"
  | "color"
  | "url";

/** 一个属性的 schema。 */
export interface AttributeSchema {
  readonly type: AttributeType;
  readonly title?: string;
  readonly default?: unknown;
  /** enum 的取值。 */
  readonly values?: readonly string[];
  readonly min?: number;
  readonly max?: number;
}

/**
 * 内容模型：决定区块在 ProseMirror 里的节点形状。
 * - inline：文本区块，某个 richtext 属性就是节点的行内内容；
 * - textblocks：第一段文字是某个 richtext 属性，后面跟子区块（列表项、引用）；
 * - blocks：容器，内容是子区块；
 * - none：原子节点（图片、分隔线、插件区块）。
 */
export type ContentModel =
  | { readonly kind: "inline"; readonly attribute: string }
  | { readonly kind: "textblocks"; readonly attribute: string; readonly allowed: readonly string[] }
  | { readonly kind: "blocks"; readonly allowed?: readonly string[] }
  | { readonly kind: "none" };

/** 区块定义。 */
export interface BlockDefinition {
  readonly name: string;
  readonly title: string;
  readonly category: string;
  readonly icon: string;
  readonly attributes: Readonly<Record<string, AttributeSchema>>;
  readonly content: ContentModel;
  /** 只能出现在这些父区块里（列只能在多列里、列表项只能在列表里）。 */
  readonly parent?: readonly string[];
}

const richtext = (title: string): AttributeSchema => ({ type: "richtext", title, default: "" });

/** 核心区块（第 1 周验证用的子集，属性与 18 / 38 一致）。 */
export const CORE_BLOCKS: readonly BlockDefinition[] = [
  {
    name: "core/paragraph",
    title: "段落",
    category: "text",
    icon: "paragraph",
    attributes: {
      text: richtext("文字"),
      align: { type: "enum", title: "对齐", values: ["left", "center", "right"], default: "left" },
    },
    content: { kind: "inline", attribute: "text" },
  },
  {
    name: "core/heading",
    title: "标题",
    category: "text",
    icon: "heading",
    attributes: {
      text: richtext("文字"),
      level: { type: "integer", title: "级别", default: 2, min: 1, max: 6 },
      align: { type: "enum", title: "对齐", values: ["left", "center", "right"], default: "left" },
    },
    content: { kind: "inline", attribute: "text" },
  },
  {
    name: "core/list",
    title: "列表",
    category: "text",
    icon: "list",
    attributes: {
      ordered: { type: "boolean", title: "有序", default: false },
      start: { type: "integer", title: "起始", default: 1, min: 0 },
    },
    content: { kind: "blocks", allowed: ["core/list-item"] },
  },
  {
    name: "core/list-item",
    title: "列表项",
    category: "text",
    icon: "list",
    attributes: { text: richtext("文字") },
    content: { kind: "textblocks", attribute: "text", allowed: ["core/list"] },
    parent: ["core/list"],
  },
  {
    name: "core/quote",
    title: "引用",
    category: "text",
    icon: "quote",
    attributes: {
      text: richtext("文字"),
      citation: { type: "richtext", title: "出处", default: "" },
    },
    content: { kind: "textblocks", attribute: "text", allowed: ["core/paragraph", "core/list"] },
  },
  {
    name: "core/code",
    title: "代码",
    category: "text",
    icon: "code",
    attributes: {
      text: { type: "string", title: "代码", default: "" },
      language: { type: "string", title: "语言", default: "" },
    },
    content: { kind: "inline", attribute: "text" },
  },
  {
    name: "core/image",
    title: "图片",
    category: "media",
    icon: "image",
    attributes: {
      media: { type: "media", title: "媒体" },
      src: { type: "url", title: "地址", default: "" },
      alt: { type: "string", title: "替代文本", default: "" },
      caption: { type: "richtext", title: "说明", default: "" },
      width: { type: "integer", title: "宽" },
      height: { type: "integer", title: "高" },
      align: {
        type: "enum",
        title: "对齐",
        values: ["left", "center", "right", "wide", "full"],
        default: "left",
      },
    },
    content: { kind: "none" },
  },
  {
    name: "core/separator",
    title: "分隔线",
    category: "design",
    icon: "minus",
    attributes: {},
    content: { kind: "none" },
  },
  {
    name: "core/html",
    title: "HTML",
    category: "text",
    icon: "code",
    attributes: { html: { type: "string", title: "HTML", default: "" } },
    content: { kind: "none" },
  },
  {
    name: "core/columns",
    title: "多列",
    category: "design",
    icon: "columns",
    attributes: {
      verticalAlign: {
        type: "enum",
        title: "垂直对齐",
        values: ["top", "center", "bottom"],
        default: "top",
      },
    },
    content: { kind: "blocks", allowed: ["core/column"] },
  },
  {
    name: "core/column",
    title: "栏",
    category: "design",
    icon: "columns",
    attributes: { width: { type: "string", title: "宽度", default: "" } },
    content: { kind: "blocks" },
    parent: ["core/columns"],
  },
  {
    name: "core/group",
    title: "分组",
    category: "design",
    icon: "group",
    attributes: {
      tagName: {
        type: "enum",
        title: "标签",
        values: ["div", "section", "aside", "header", "footer"],
        default: "div",
      },
    },
    content: { kind: "blocks" },
  },
];

/** 按名字索引。 */
export function indexDefinitions(
  definitions: readonly BlockDefinition[],
): ReadonlyMap<string, BlockDefinition> {
  return new Map(definitions.map((d) => [d.name, d]));
}
