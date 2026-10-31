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
  readonly maxLength?: number | null;
  readonly pattern?: string | null;
  readonly required?: boolean;
  /** array 的元素类型。 */
  readonly items?: AttributeType | null;
  /** ref 的目标：content:{类型} / term:{分类法} / user。 */
  readonly to?: string | null;
  /** richtext 但不清洗、不按富文本编辑（代码的源码）：控件给多行文本。 */
  readonly plain?: boolean;
}

/** 内容模型的种类（与服务端 BlockContentKind 一致，GET /blocks 用小写）。 */
export type ContentKind = "none" | "inline" | "textblocks" | "blocks";

/**
 * 内容模型：决定区块在 ProseMirror 里的节点形状。
 * - inline：文本区块，某个 richtext 属性就是节点的行内内容；
 * - textblocks：第一段文字是某个 richtext 属性，后面跟子区块（列表项、引用）；
 * - blocks：容器，内容是子区块；
 * - none：原子节点（图片、分隔线、插件区块）。
 */
export interface ContentModel {
  readonly kind: ContentKind;
  /** inline / textblocks：作为内容的 richtext 属性名。 */
  readonly attribute?: string | null;
  /** textblocks / blocks：允许的子区块类型；空表示任意。 */
  readonly allowed?: readonly string[] | null;
}

/** 内容属性名（没有为 null）。 */
export function contentAttribute(content: ContentModel): string | null {
  return content.attribute ?? null;
}

/** 允许的子区块类型（空 = 任意，返回 undefined）。 */
export function allowedChildren(content: ContentModel): readonly string[] | undefined {
  return content.allowed && content.allowed.length > 0 ? content.allowed : undefined;
}

/** 通用能力（服务端 BlockSupports）：声明了的，检查器自动给控件，渲染与画布都包上 class。 */
export interface BlockSupportsModel {
  /** 允许的对齐：left / center / right / wide / full；空表示不支持。 */
  readonly align?: readonly string[];
  readonly backgroundColor?: boolean;
  readonly textColor?: boolean;
  readonly padding?: boolean;
  /** top / bottom。 */
  readonly margin?: readonly string[];
  readonly anchor?: boolean;
  readonly className?: boolean;
  /** false：不进插入器与斜杠菜单（同步样板的 core/pattern-ref 由「样板」页签插）；没有表示 true。 */
  readonly inserter?: boolean;
}

/** 区块样式（主题 / 插件登记的 is-style-*）。 */
export interface BlockStyleModel {
  readonly name: string;
  readonly label: string;
}

/** 变体：预设的属性组合。 */
export interface BlockVariationModel {
  readonly name: string;
  readonly title: string;
  readonly attributes: Readonly<Record<string, unknown>>;
  readonly icon?: string | null;
  readonly description?: string | null;
}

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
  /** 通用能力；没有表示什么都不支持（自定义类仍可用）。 */
  readonly supports?: BlockSupportsModel;
  /** 登记的样式变体。 */
  readonly styles?: readonly BlockStyleModel[];
  readonly variations?: readonly BlockVariationModel[];
  /** 可选的显示说明与扩展元数据，宿主通过 GET /blocks 提供。 */
  readonly description?: string | null;
  readonly keywords?: readonly string[];
  readonly version?: number;
  readonly editor?: string | null;
  readonly editorStyle?: string | null;
  readonly render?: "none" | "liquid" | "renderer";
  readonly pluginId?: string;
  /** 区块钩子：锚点区块名 → 位置（`core/post-content` 是整篇正文）。 */
  readonly blockHooks?: Readonly<Record<string, "before" | "after" | "firstChild" | "lastChild">>;
}

const richtext = (title: string): AttributeSchema => ({ type: "richtext", title, default: "" });

/** 核心区块的本地镜像（属性、supports 与服务端 CoreBlocks.cs 一致；样式变体由主题 / 插件登记，镜像里没有）。 */
export const CORE_BLOCKS: readonly BlockDefinition[] = [
  {
    name: "core/paragraph",
    title: "段落",
    description: "这是文字内容的基本要素，请以此为基础开始撰写。",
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
    description: "介绍新章节并组织内容，以帮助访问者和搜索引擎了解您的内容结构。",
    category: "text",
    icon: "heading",
    attributes: {
      text: richtext("文字"),
      level: { type: "integer", title: "级别", default: 2, min: 1, max: 6 },
      align: { type: "enum", title: "对齐", values: ["left", "center", "right"], default: "left" },
    },
    content: { kind: "inline", attribute: "text" },
    supports: { anchor: true },
  },
  {
    name: "core/list",
    title: "列表",
    description: "以特定顺序显示的有组织项目集合。",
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
    description: "列表中的单个项目。",
    category: "text",
    icon: "list",
    attributes: { text: richtext("文字") },
    content: { kind: "textblocks", attribute: "text", allowed: ["core/list"] },
    parent: ["core/list"],
  },
  {
    name: "core/quote",
    title: "引用",
    description: "给引文提供视觉强调。「在引用其他人时我们也加强了自己的论述。」——胡里奥·科塔萨尔",
    category: "text",
    icon: "quote",
    attributes: {
      text: richtext("文字"),
      citation: { type: "richtext", title: "出处", default: "" },
    },
    content: { kind: "textblocks", attribute: "text", allowed: ["core/paragraph", "core/list"] },
    supports: { align: ["left", "center", "right", "wide", "full"] },
  },
  {
    name: "core/code",
    title: "代码",
    description: "显示符合间距和制表符的代码片段。",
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
    description: "插入图片用于视觉说明。",
    category: "media",
    icon: "media",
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
        values: ["none", "left", "center", "right", "wide", "full"],
        default: "none",
      },
      link: { type: "url", title: "链接", default: "" },
      // 「附件显示设置」的「尺寸」：没给 src、按 media 取地址时服务端照它选派生档（ImageBlock 的 Size）
      size: {
        type: "enum",
        title: "尺寸",
        values: ["thumbnail", "medium", "large", "full"],
        default: "full",
      },
    },
    content: { kind: "none" },
    supports: { align: ["left", "center", "right", "wide", "full"], anchor: true },
  },
  {
    name: "core/gallery",
    title: "图库",
    description: "在相册中展示多张图片。",
    category: "media",
    icon: "gallery",
    attributes: {
      items: { type: "array", title: "媒体", items: "media", default: [] },
      columns: { type: "integer", title: "列数", default: 3, min: 1, max: 8 },
      caption: richtext("说明"),
    },
    content: { kind: "none" },
  },
  {
    name: "core/video",
    title: "视频",
    description: "嵌入您媒体库中的视频或上传新的视频。",
    category: "media",
    icon: "video",
    attributes: {
      media: { type: "media", title: "媒体" },
      src: { type: "url", title: "地址", default: "" },
      poster: { type: "url", title: "封面", default: "" },
      autoplay: { type: "boolean", title: "自动播放", default: false },
      loop: { type: "boolean", title: "循环", default: false },
      muted: { type: "boolean", title: "静音", default: false },
      controls: { type: "boolean", title: "显示控件", default: true },
    },
    content: { kind: "none" },
  },
  {
    name: "core/embed",
    title: "嵌入",
    description: "添加可显示 Twitter 、 YouTube 等站点嵌入内容的区块。",
    category: "embed",
    icon: "embed",
    attributes: {
      url: { type: "url", title: "地址", default: "" },
      provider: { type: "string", title: "来源", default: "" },
    },
    content: { kind: "none" },
  },
  {
    name: "core/separator",
    title: "分隔符",
    description: "用水平分隔符在点子或章节之间创造分隔符。",
    category: "design",
    icon: "divider",
    attributes: {},
    content: { kind: "none" },
  },
  {
    name: "core/html",
    title: "自定义 HTML",
    description: "添加自定义 HTML 代码并在编辑时进行预览。",
    category: "text",
    icon: "code",
    attributes: { html: { type: "string", title: "HTML", default: "" } },
    content: { kind: "none" },
  },
  {
    name: "core/columns",
    title: "栏目",
    description: "在多列中显示内容，并在每列中添加区块。",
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
    supports: { align: ["wide", "full"] },
  },
  {
    name: "core/column",
    title: "栏目",
    description: "多栏区块中的一栏。",
    category: "design",
    icon: "columns",
    attributes: { width: { type: "string", title: "宽度", default: "" } },
    content: { kind: "blocks" },
    parent: ["core/columns"],
  },
  {
    name: "core/buttons",
    title: "多个按钮",
    description: "使用一组按钮式的链接来提示访客进行操作。",
    category: "design",
    icon: "button",
    attributes: {},
    content: { kind: "blocks", allowed: ["core/button"] },
  },
  {
    name: "core/button",
    title: "按钮",
    description: "通过按钮式的链接来提示访客进行操作。",
    category: "design",
    icon: "button",
    attributes: {
      text: richtext("文字"),
      url: { type: "url", title: "地址", default: "" },
      target: { type: "enum", title: "打开方式", values: ["_self", "_blank"], default: "_self" },
      style: { type: "string", title: "样式", default: "" },
    },
    content: { kind: "inline", attribute: "text" },
    parent: ["core/buttons"],
  },
  {
    name: "core/table",
    title: "表格",
    description: "在行和列中创建结构化内容以显示信息。",
    category: "text",
    icon: "table",
    attributes: {
      rows: { type: "array", title: "行", items: "object", default: [] },
      hasHeader: { type: "boolean", title: "有表头", default: false },
      caption: richtext("说明"),
    },
    content: { kind: "none" },
  },
  {
    name: "core/group",
    title: "组",
    description: "在布局容器里收集区块。",
    category: "design",
    icon: "package",
    attributes: {
      tagName: {
        type: "enum",
        title: "标签",
        values: ["div", "section", "aside", "header", "footer"],
        default: "div",
      },
    },
    content: { kind: "blocks" },
    supports: {
      align: ["wide", "full"],
      backgroundColor: true,
      textColor: true,
      padding: true,
      anchor: true,
    },
  },
];

/** 按名字索引。 */
export function indexDefinitions(
  definitions: readonly BlockDefinition[],
): ReadonlyMap<string, BlockDefinition> {
  return new Map(definitions.map((d) => [d.name, d]));
}
