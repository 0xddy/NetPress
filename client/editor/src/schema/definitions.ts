/**
 * 区块定义（编辑器需要的那一半）。第 2 周起由 `GET /api/v1/blocks` 提供，这里是核心区块的本地镜像，
 * 用于第 1 周的技术验证与离线测试；形状与服务端 BlockDefinition 保持一致。
 */

/** 属性类型：JSON Schema 子集 + CMS 专用类型。 */
import { __, SOCIAL_LINK_SERVICES } from "@netpress/editor-sdk";
import { LIST_STYLES } from "./list";
import { sharedAuthoring } from "./shared-authoring";
import { DEFAULT_TERM_QUERY } from "./terms-query";
import { QUERY_BLOCK_DEFINITIONS } from "./query-definitions";
import { FINITE_BLOCK_DEFINITIONS } from "./finite-definitions";
import { POST_BLOCK_DEFINITIONS } from "./post-definitions";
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
  readonly role?: "content" | "local" | null;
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
  /** 是否在动态属性面板提供绑定入口。 */
  readonly bindable?: boolean;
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

/** 导航容器和独立菜单编辑器使用同一组根区块。 */
export const NAVIGATION_ROOT_BLOCKS = [
  "core/navigation-link", "core/navigation-submenu", "core/page-list", "core/home-link",
  "core/buttons", "core/search", "core/social-links", "core/spacer", "core/icon",
  "core/site-title", "core/site-logo", "core/loginout",
] as const;
export const DEFAULT_NAVIGATION_NESTING_LEVEL = 5;

/** 通用能力（服务端 BlockSupports）：声明了的，检查器自动给控件，渲染与画布都包上 class。 */
export interface BlockSupportsModel {
  readonly contentRole?: boolean;
  readonly interactivity?: boolean | { readonly clientNavigation?: boolean } | null;
  readonly multiple?: boolean;
  /** 允许的对齐：left / center / right / wide / full；空表示不支持。 */
  readonly align?: readonly string[];
  readonly backgroundColor?: boolean;
  readonly textColor?: boolean;
  readonly elementColors?: readonly string[];
  readonly shadow?: boolean;
  readonly borderControls?: readonly string[];
  readonly defaultControls?: Readonly<Record<string, readonly string[]>> | null;
  readonly gradients?: boolean;
  readonly fontSize?: boolean;
  readonly fontFamily?: boolean;
  readonly fontWeight?: boolean;
  readonly fontStyle?: boolean;
  readonly lineHeight?: boolean;
  readonly letterSpacing?: boolean;
  readonly textDecoration?: boolean;
  readonly textTransform?: boolean;
  readonly textIndent?: boolean;
  readonly textColumns?: boolean;
  readonly writingMode?: boolean;
  readonly fitText?: boolean;
  readonly padding?: boolean;
  /** 允许的外边距方向：top / bottom / left / right。 */
  readonly margin?: readonly string[];
  readonly minHeight?: boolean;
  readonly minWidth?: boolean;
  readonly aspectRatio?: boolean;
  readonly layout?: boolean;
  readonly layoutJustification?: boolean;
  readonly blockGap?: boolean;
  readonly blockGapAxes?: boolean;
  readonly anchor?: boolean;
  readonly className?: boolean;
  /** false：不进插入器与斜杠菜单（同步样板的 core/pattern-ref 由「样板」页签插）；没有表示 true。 */
  readonly inserter?: boolean;
  /** 是否提供锁定与解锁控件，默认 true。 */
  readonly lock?: boolean;
  /** 是否允许重命名；未声明时允许。 */
  readonly renaming?: boolean;
  /** 是否允许编辑可见性及按设备隐藏；完全省略仍有效。 */
  readonly visibility?: boolean;
  /** 容器可通过 templateLock 锁定内部结构。 */
  readonly templateLock?: boolean;
}

/** 区块样式（主题 / 插件登记的 is-style-*）。 */
export interface BlockStyleModel {
  readonly name: string;
  readonly label: string;
}

/** 变体：预设的属性组合。 */
export interface BlockVariationModel {
  readonly isDefault?: boolean;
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
  /** 必须位于其中一种祖先内，允许中间嵌套容器。 */
  readonly ancestor?: readonly string[];
  readonly providesContext?: readonly string[];
  readonly usesContext?: readonly string[];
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

const richtext = (title: () => string, bindable = false): AttributeSchema => ({
  type: "richtext",
  bindable,
  get title() {
    return title();
  },
  default: "",
});

const TYPOGRAPHY: BlockSupportsModel = {
  backgroundColor: true,
  textColor: true,
  fontSize: true,
  fontFamily: true,
  fontWeight: true,
  fontStyle: true,
  lineHeight: true,
  letterSpacing: true,
  textDecoration: true,
  textTransform: true,
  padding: true,
  margin: ["top", "bottom", "left", "right"],
};

const BORDER_ATTRIBUTES = {
  border: { type: "object" },
  borderTop: { type: "object" },
  borderRight: { type: "object" },
  borderBottom: { type: "object" },
  borderLeft: { type: "object" },
  borderRadius: { type: "object" },
} satisfies Record<string, AttributeSchema>;

const TEXT_APPEARANCE = {
  customCss: { type: "string", maxLength: 8192 },
  ...BORDER_ATTRIBUTES,
  gradient: { type: "string" },
  customGradient: { type: "string" },
} satisfies Record<string, AttributeSchema>;


/** 评论族镜像；属性和内容模型跟随服务端注册，不在加载旧文章时补模板。 */
const COMMENT_BLOCKS: readonly BlockDefinition[] = [
  {
    name: "core/comments", get title() { return __("CommentsBlock.Title"); }, get description() { return __("CommentsBlock.Description"); },
    category: "theme", icon: "post-comments", attributes: { tagName: { type: "string", default: "div" }, legacy: { type: "boolean", default: false }, elements: { type: "object" }, ...TEXT_APPEARANCE },
    content: { kind: "blocks" }, supports: { ...TYPOGRAPHY, anchor: true, align: ["wide", "full"] }, usesContext: ["contentId", "contentType"], render: "renderer",
  },
  {
    name: "core/comment-template", get title() { return __("CommentsBlock.Template"); }, get description() { return __("CommentsBlock.TemplateDescription"); },
    category: "theme", icon: "layout", parent: ["core/comments"], attributes: { elements: { type: "object" }, ...TEXT_APPEARANCE },
    content: { kind: "blocks" }, supports: { ...TYPOGRAPHY, anchor: true, align: ["left", "center", "right", "wide", "full"], textColor: false, backgroundColor: false }, usesContext: ["contentId"], render: "renderer",
  },
  {
    name: "core/comments-title", get title() { return __("CommentsBlock.Heading"); }, get description() { return __("CommentsBlock.HeadingDescription"); },
    category: "theme", icon: "title", ancestor: ["core/comments"], attributes: { showPostTitle: { type: "boolean", default: true }, showCommentsCount: { type: "boolean", default: true }, level: { type: "integer", default: 2, min: 0, max: 6 }, levelOptions: { type: "array", items: "integer", default: [1,2,3,4,5,6] }, textAlign: { type: "enum", values: ["left", "center", "right"] }, elements: { type: "object" }, ...TEXT_APPEARANCE },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true, align: ["left", "center", "right", "wide", "full"] }, render: "renderer",
  },
  ...([ ["comment-author-name", () => __("CommentsBlock.Author"), () => __("CommentsBlock.AuthorDescription")], ["comment-date", () => __("CommentsBlock.Date"), () => __("CommentsBlock.DateDescription")], ["comment-content", () => __("CommentsBlock.Content"), () => __("CommentsBlock.ContentDescription")], ["comment-edit-link", () => __("CommentsBlock.Edit"), () => __("CommentsBlock.EditDescription")], ["comment-reply-link", () => __("CommentsBlock.Reply"), () => __("CommentsBlock.ReplyDescription")] ] as const).map(([name, title, description]): BlockDefinition => ({
    name: `core/${name}`, get title() { return title(); }, get description() { return description(); }, category: "theme", icon: name === "comment-date" ? "post-date" : name, ancestor: ["core/comment-template"],
    attributes: { textAlign: { type: "enum", values: ["left", "center", "right"] }, elements: { type: "object" }, ...TEXT_APPEARANCE,
      ...(["comment-author-name", "comment-date"].includes(name) ? { isLink: { type: "boolean" as const, default: true } } : {}),
      ...(["comment-author-name", "comment-edit-link"].includes(name) ? { linkTarget: { type: "string" as const, default: "_self" } } : {}),
      ...(name === "comment-date" ? { format: { type: "string" as const, default: null }, wpDateFormat: { type: "string" as const, default: null } } : {}),
    }, content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true, textColor: !["comment-edit-link", "comment-reply-link"].includes(name), margin: name === "comment-content" ? [] : TYPOGRAPHY.margin! }, usesContext: ["commentId"], render: "renderer",
  })),
  {
    name: "core/comments-pagination", get title() { return __("CommentsBlock.Pagination"); }, get description() { return __("CommentsBlock.PaginationDescription"); }, category: "theme", icon: "query-pagination", parent: ["core/comments"],
    attributes: { paginationArrow: { type: "string", default: "none" }, orientation: { type: "enum", values: ["horizontal", "vertical"], default: "horizontal" }, justifyContent: { type: "enum", values: ["left", "center", "right", "space-between"], default: "left" }, flexWrap: { type: "boolean", default: true }, elements: { type: "object" }, customCss: { type: "string", maxLength: 8192 }, gradient: { type: "string" }, customGradient: { type: "string" } },
    content: { kind: "blocks", allowed: ["core/comments-pagination-previous", "core/comments-pagination-numbers", "core/comments-pagination-next"] }, supports: { ...TYPOGRAPHY, anchor: true, align: ["left", "center", "right", "wide", "full"], padding: false, margin: [] }, render: "renderer",
  },
  ...([ ["previous", () => __("CommentsBlock.Previous")], ["numbers", () => __("CommentsBlock.Numbers")], ["next", () => __("CommentsBlock.Next")] ] as const).map(([name, title]): BlockDefinition => ({
    name: `core/comments-pagination-${name}`, get title() { return title(); }, category: "theme", icon: `query-pagination-${name}`, parent: ["core/comments-pagination"],
    attributes: { elements: { type: "object" }, customCss: { type: "string", maxLength: 8192 }, gradient: { type: "string" }, customGradient: { type: "string" }, ...(name === "numbers" ? {} : { label: { type: "richtext" as const, default: null } }) },
    content: name === "numbers" ? { kind: "none" } : { kind: "inline", attribute: "label" }, supports: { ...TYPOGRAPHY, anchor: true, textColor: false, padding: name === "numbers", margin: name === "numbers" ? TYPOGRAPHY.margin! : [] }, usesContext: ["contentId", "comments/paginationArrow"], render: "renderer",
  })),
  {
    name: "core/latest-comments", version: 2, get title() { return __("LatestCommentsBlock.Title"); }, get description() { return __("LatestCommentsBlock.Description"); }, category: "widgets", icon: "comment",
    attributes: { commentsToShow: { type: "integer", default: 5, min: 1, max: 100 }, displayAvatar: { type: "boolean", default: true }, displayDate: { type: "boolean", default: true }, displayContent: { type: "enum", values: ["none", "excerpt", "full"], default: "excerpt" }, displayExcerpt: { type: "boolean", default: null }, elements: { type: "object" }, ...TEXT_APPEARANCE },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true, align: ["left", "center", "right", "wide", "full"] }, render: "renderer",
  },
];

/** 核心区块的本地镜像（属性、supports 与服务端 CoreBlocks.cs 一致；样式变体由主题 / 插件登记，镜像里没有）。 */
const CORE_BASE_BLOCKS: readonly BlockDefinition[] = [
  {
    name: "core/math",
    get title() { return __("MathBlock.Title"); },
    get description() { return __("MathBlock.Description"); },
    get keywords() { return [__("MathBlock.Equation"), __("MathBlock.Formula"), "latex", __("MathBlock.Mathematics")]; },
    category: "text", icon: "math",
    attributes: { latex: { type: "string", maxLength: 4096 }, mathML: { type: "string", maxLength: 65536 }, ...TEXT_APPEARANCE },
    content: { kind: "none" },
    supports: { anchor: true, backgroundColor: true, textColor: true, fontSize: true, padding: true, margin: ["top", "bottom", "left", "right"] },
    render: "renderer",
  },
  ...COMMENT_BLOCKS,
  {
    name: "core/paragraph",
    get title() {
      return __("Commands.Paragraph");
    },
    get description() {
      return __("Common.StartWithTheBasicBuildingBlockOfAllNarrative");
    },
    category: "text",
    icon: "paragraph",
    attributes: {
      text: richtext(() => __("Catalog.Text"), true),
      ...TEXT_APPEARANCE,
      blockWidth: { type: "enum", values: ["wide", "full"] },
      dropCap: {
        type: "boolean",
        get title() {
          return __("TypographyPanel.DropCap");
        },
        default: false,
      },
      align: {
        type: "enum",
        get title() {
          return __("Announce.Alignment");
        },
        values: ["left", "center", "right"],
      },
    },
    content: { kind: "inline", attribute: "text" },
    supports: { ...TYPOGRAPHY, anchor: true, textIndent: true, textColumns: true, writingMode: true, fitText: true },
  },
  {
    name: "core/heading",
    get title() {
      return __("Elements.Heading");
    },
    get description() {
      return __("Common.IntroduceNewSectionsAndOrganizeContentToHelpVisitorsAnd");
    },
    category: "text",
    icon: "heading",
    get keywords() { return [__("Decorations.Title"), "subtitle"]; },
    variations: [
      { name: "h1", get title() { return __("Editor.HeadingLevel1"); }, icon: "heading-level-1", attributes: { level: 1 } },
      { name: "h2", get title() { return __("Editor.HeadingLevel2"); }, icon: "heading-level-2", attributes: { level: 2 } },
      { name: "h3", get title() { return __("Editor.HeadingLevel3"); }, icon: "heading-level-3", attributes: { level: 3 } },
      { name: "h4", get title() { return __("Editor.HeadingLevel4"); }, icon: "heading-level-4", attributes: { level: 4 } },
      { name: "h5", get title() { return __("Editor.HeadingLevel5"); }, icon: "heading-level-5", attributes: { level: 5 } },
      { name: "h6", get title() { return __("Editor.HeadingLevel6"); }, icon: "heading-level-6", attributes: { level: 6 } },
    ],
    attributes: {
      text: richtext(() => __("Catalog.Text"), true),
      ...TEXT_APPEARANCE,
      blockWidth: { type: "enum", values: ["wide", "full"] },
      level: {
        type: "integer",
        get title() {
          return __("Common.Level");
        },
        default: 2,
        min: 1,
        max: 6,
      },
      levelOptions: { type: "array", items: "integer" },
      align: {
        type: "enum",
        get title() {
          return __("Announce.Alignment");
        },
        values: ["left", "center", "right"],
      },
    },
    content: { kind: "inline", attribute: "text" },
    supports: { ...TYPOGRAPHY, anchor: true },
  },
  {
    name: "core/list",
    get title() {
      return __("Common.List");
    },
    get description() {
      return __("Common.AnOrganizedCollectionOfItemsDisplayedInASpecificOrder");
    },
    category: "text",
    icon: "list",
    attributes: {
      ...TEXT_APPEARANCE,
      ordered: {
        type: "boolean",
        get title() {
          return __("Common.Ordered");
        },
        default: false,
      },
      start: {
        type: "integer",
        get title() {
          return __("Common.Start");
        },
      },
      reversed: { type: "boolean", default: false },
      type: { type: "enum", values: LIST_STYLES },
    },
    content: { kind: "blocks", allowed: ["core/list-item"] },
    supports: { ...TYPOGRAPHY, anchor: true },
    styles: [
      {
        name: "checkmark-list",
        get label() {
          return __("ListInspector.Checkmark");
        },
      },
    ],
  },
  {
    name: "core/list-item",
    get title() {
      return __("Main.ListItem");
    },
    get description() {
      return __("Common.AnIndividualItemWithinAList");
    },
    category: "text",
    icon: "list",
    attributes: { text: richtext(() => __("Catalog.Text"), true) },
    content: { kind: "textblocks", attribute: "text", allowed: ["core/list"] },
    parent: ["core/list"],
    supports: TYPOGRAPHY,
  },
  {
    name: "core/quote",
    get title() {
      return __("Common.Quote");
    },
    get description() {
      return __("Common.GiveQuotedTextVisualEmphasisInQuotingOthersWeCite");
    },
    category: "text",
    icon: "quote",
    attributes: {
      ...TEXT_APPEARANCE,
      text: richtext(() => __("Catalog.Text")),
      citation: {
        type: "richtext",
        get title() {
          return __("Common.Citation");
        },
        default: "",
      },
      citationFormat: { type: "enum", values: ["html"] },
      allowedBlocks: { type: "array", items: "string", default: null },
      backgroundImage: { type: "object" },
      elements: { type: "object" },
      backgroundSize: { type: "string", maxLength: 64 },
      backgroundPosition: { type: "string", maxLength: 64 },
      backgroundRepeat: { type: "enum", values: ["repeat", "no-repeat"] },
      backgroundAttachment: { type: "enum", values: ["scroll", "fixed"] },
      textAlign: { type: "enum", values: ["left", "center", "right"] },
    },
    content: { kind: "textblocks", attribute: "text" },
    supports: {
      ...TYPOGRAPHY,
      anchor: true,
      align: ["left", "right", "wide", "full"],
      minHeight: true,
      blockGap: true,
    },
    styles: [
      {
        name: "default",
        get label() {
          return __("Common.Default");
        },
      },
      {
        name: "plain",
        get label() {
          return __("Quote.Plain");
        },
      },
    ],
  },
  {
    name: "core/pullquote",
    get title() {
      return __("Pullquote.Title");
    },
    get description() {
      return __("Pullquote.Description");
    },
    category: "text",
    icon: "pullquote",
    attributes: {
      ...TEXT_APPEARANCE,
      value: richtext(() => __("Catalog.Text")),
      citation: {
        type: "richtext",
        get title() {
          return __("Common.Citation");
        },
        default: "",
      },
      backgroundImage: { type: "object" },
      elements: { type: "object" },
      backgroundSize: { type: "string", maxLength: 64 },
      backgroundPosition: { type: "string", maxLength: 64 },
      backgroundRepeat: { type: "enum", values: ["repeat", "no-repeat"] },
      backgroundAttachment: { type: "enum", values: ["scroll", "fixed"] },
      textAlign: { type: "enum", values: ["left", "center", "right"] },
    },
    content: { kind: "inline", attribute: "value" },
    supports: {
      ...TYPOGRAPHY,
      anchor: true,
      align: ["left", "right", "wide", "full"],
      minHeight: true,
    },
  },
  ...(["core/preformatted", "core/verse"] as const).map((name): BlockDefinition => ({
    name,
    get title() { return (name === "core/verse" ? __("Preformatted.Poetry") : __("Preformatted.Title")); },
    get description() { return (name === "core/verse" ? __("Preformatted.PoetryDescription") : __("Preformatted.Description")); },
    category: "text",
    icon: name === "core/verse" ? "verse" : "preformatted",
    attributes: {
      ...TEXT_APPEARANCE,
      content: richtext(() => __("Catalog.Text")),
      ...(name === "core/verse" ? {
        textAlign: { type: "enum" as const, values: ["left", "center", "right"] },
        elements: { type: "object" as const },
        backgroundImage: { type: "object" as const },
        backgroundSize: { type: "string" as const, maxLength: 64 },
        backgroundPosition: { type: "string" as const, maxLength: 64 },
        backgroundRepeat: { type: "enum" as const, values: ["repeat", "no-repeat"] },
        backgroundAttachment: { type: "enum" as const, values: ["scroll", "fixed"] },
      } : {}),
    },
    content: { kind: "inline", attribute: "content" },
    supports: { ...TYPOGRAPHY, anchor: true, minHeight: name === "core/verse" },
  })),
  {
    name: "core/code",
    get title() {
      return __("Decorations.Code");
    },
    get description() {
      return __("Common.DisplayCodeSnippetsThatRespectYourSpacingAndTabs");
    },
    category: "text",
    icon: "code",
    attributes: {
      ...TEXT_APPEARANCE,
      blockWidth: { type: "enum", values: ["wide"] },
      formattedText: { type: "richtext", default: null },
      text: {
        type: "richtext",
        plain: true,
        get title() {
          return __("Decorations.Code");
        },
        default: "",
      },
      language: {
        type: "string",
        get title() {
          return __("Common.Language");
        },
        default: "",
      },
    },
    content: { kind: "inline", attribute: "text" },
    supports: { ...TYPOGRAPHY, anchor: true, margin: ["top", "bottom"] },
  },
  {
    name: "core/shortcode",
    get title() { return __("Shortcode.Title"); },
    get description() { return __("Shortcode.Description"); },
    category: "widgets", icon: "shortcode",
    attributes: { text: { type: "richtext", plain: true, bindable: false } },
    content: { kind: "inline", attribute: "text" },
    supports: { className: false, visibility: false },
  },
  {
    name: "core/markdown",
    get title() {
      return __("Markdown.Title");
    },
    get description() {
      return __("Markdown.Description");
    },
    category: "text",
    icon: "code",
    attributes: {
      source: {
        type: "richtext",
        plain: true,
        get title() {
          return __("Common.Source");
        },
        default: "",
      },
    },
    content: { kind: "inline", attribute: "source" },
  },
  {
    name: "core/icon",
    get title() { return __("IconBlock.Title"); },
    get description() { return __("IconBlock.Description"); },
    category: "media", icon: "icon",
    variations: [{ name: "default", get title() { return __("IconBlock.Title"); }, icon: "icon", attributes: { icon: "core/info" }, isDefault: true }],
    get keywords() { return [__("IconBlock.Keyword"), "svg"]; },
    attributes: {
      icon: { type: "string", maxLength: 201 },
      flipHorizontal: { type: "boolean", default: false },
      flipVertical: { type: "boolean", default: false },
      rotation: { type: "number", default: 0 },
      ariaLabel: { type: "string", maxLength: 4096 },
      width: { type: "string", maxLength: 512 },
      customCss: { type: "string", maxLength: 8192 },
      ...BORDER_ATTRIBUTES,
    },
    supports: { align: ["left", "center", "right"], anchor: true, textColor: true, backgroundColor: true, padding: true, margin: ["top", "bottom", "left", "right"] },
    content: { kind: "none" },
  },
  {
    name: "core/image",
    get title() {
      return __("Image.Image");
    },
    get description() {
      return __("Common.InsertAnImageToMakeAVisualStatement");
    },
    category: "media",
    icon: "media",
    attributes: {
      media: {
        bindable: true,
        type: "media",
        get title() {
          return __("InserterLibrary.Media");
        },
      },
      src: {
        bindable: true,
        type: "url",
        get title() {
          return __("Common.URL");
        },
        default: "",
      },
      alt: {
        bindable: true,
        type: "string",
        get title() {
          return __("Common.AlternativeText");
        },
      },
      title: { type: "string", bindable: true },
      duotone: { type: "array", items: "string", default: null },
      duotonePreset: { type: "string" },
      isDecorative: {
        type: "boolean",
        get title() {
          return __("Image.Decorative");
        },
        default: false,
      },
      lightbox: { type: "object" },
      caption: {
        bindable: true,
        type: "richtext",
        get title() {
          return __("Common.Description");
        },
        default: "",
      },
      width: {
        type: "string",
        maxLength: 512,
        get title() {
          return __("Labels.Width");
        },
      },
      height: {
        type: "string",
        maxLength: 512,
        get title() {
          return __("Common.Height");
        },
      },
      align: {
        type: "enum",
        get title() {
          return __("Announce.Alignment");
        },
        values: ["none", "left", "center", "right", "wide", "full"],
        default: "none",
      },
      link: {
        bindable: true,
        type: "url",
        get title() {
          return __("Common.Link");
        },
        default: "",
      },
      // 「附件显示设置」的「尺寸」：没给 src、按 media 取地址时服务端照它选派生档（ImageBlock 的 Size）
      size: {
        type: "enum",
        get title() {
          return __("DimensionsPanel.Size");
        },
        values: ["thumbnail", "medium", "large", "full"],
        default: "full",
      },
      linkDestination: { type: "enum", values: ["none", "media", "attachment", "custom"] },
      aspectRatio: { type: "string" },
      scale: { type: "enum", values: ["cover", "contain"] },
      focalPoint: { type: "object" },
      linkTarget: { type: "string" },
      rel: { type: "string" },
      linkClass: { type: "string" },
    },
    content: { kind: "none" },
    supports: {
      align: ["left", "center", "right", "wide", "full"],
      anchor: true,
      margin: ["top", "bottom", "left", "right"],
    },
  },
  {
    name: "core/media-text",
    get title() { return __("MediaText.Title"); },
    get description() { return __("MediaText.Description"); },
    category: "media",
    icon: "media-and-text",
    attributes: {
      ...TEXT_APPEARANCE,
      mediaId: { type: "media", bindable: true },
      mediaUrl: { type: "url", default: "", bindable: true },
      mediaAlt: { type: "string", default: "", bindable: true },
      mediaType: { type: "enum", values: ["image", "video"], default: null },
      mediaPosition: { type: "enum", values: ["left", "right"], default: "left" },
      mediaWidth: { type: "number", default: 50, min: 0, max: 100 },
      mediaSizeSlug: { type: "string" },
      mediaLink: { type: "url", default: null },
      linkDestination: { type: "enum", values: ["none", "media", "attachment", "custom"], default: null },
      href: { type: "url", default: null, bindable: true },
      linkTarget: { type: "string" },
      rel: { type: "string" },
      linkClass: { type: "string" },
      isStackedOnMobile: { type: "boolean", default: true },
      verticalAlignment: { type: "enum", values: ["top", "center", "bottom"], default: null },
      imageFill: { type: "boolean", default: false },
      focalPoint: { type: "object" },
      useFeaturedImage: { type: "boolean", default: false },
      elements: { type: "object" },
      allowedBlocks: { type: "array", items: "string", default: null },
    },
    content: { kind: "blocks" },
    supports: { ...TYPOGRAPHY, align: ["wide", "full"], anchor: true, templateLock: true },
  },
  {
    name: "core/cover",
    get title() {
      return __("Cover.Title");
    },
    get description() {
      return __("Cover.Description");
    },
    category: "media",
    icon: "cover",
    attributes: {
      media: { type: "media" },
      src: { type: "url" },
      alt: { type: "string" },
      backgroundType: { type: "enum", values: ["image", "video", "embed-video"], default: "image" },
      poster: { type: "url" },
      useFeaturedImage: { type: "boolean", default: false },
      size: { type: "string" },
      dimRatio: { type: "integer", min: 0, max: 100, default: 100 },
      overlayColor: { type: "string" },
      customOverlayColor: { type: "string" },
      isUserOverlayColor: { type: "boolean" },
      overlayGradient: { type: "string" },
      customOverlayGradient: { type: "string" },
      isDark: { type: "boolean", default: true },
      contentPosition: {
        type: "enum",
        values: [
          "top left",
          "top center",
          "top right",
          "center left",
          "center center",
          "center right",
          "bottom left",
          "bottom center",
          "bottom right",
        ],
        default: "center center",
      },
      focalPoint: { type: "object" },
      hasParallax: { type: "boolean", default: false },
      isRepeated: { type: "boolean", default: false },
      duotone: { type: "array", items: "string", default: null },
      duotonePreset: { type: "string" },
      tagName: {
        type: "enum",
        values: ["div", "header", "main", "section", "article", "aside", "footer"],
        default: "div",
      },
    },
    content: { kind: "blocks" },
    supports: {
      align: ["left", "center", "right", "wide", "full"],
      minHeight: true,
      padding: true,
      margin: ["top", "bottom"],
      anchor: true,
      textColor: true,
      templateLock: true,
    },
  },
  {
    name: "core/gallery",
    get title() {
      return __("Gallery.Gallery");
    },
    get description() {
      return __("Common.DisplayMultipleImagesInARichGallery");
    },
    category: "media",
    icon: "gallery",
    usesContext: ["contentId", "contentType"],
    supports: { align: ["none", "left", "center", "right", "wide", "full"], anchor: true },
    attributes: {
      customCss: { type: "string", maxLength: 8192 },
      items: {
        type: "array",
        get title() {
          return __("InserterLibrary.Media");
        },
        items: "media",
        default: [],
      },
      columns: {
        type: "integer",
        get title() {
          return __("Common.Columns");
        },
        min: 1,
        max: 8,
      },
      caption: richtext(() => __("Common.Description")),
      linkTo: {
        type: "enum",
        values: ["none", "media", "attachment", "lightbox"],
        default: "none",
      },
      navigationButtonType: { type: "enum", values: ["icon", "text", "both"], default: "icon" },
      dynamicContent: { type: "object" },
      imageCrop: { type: "boolean", default: true },
      fixedHeight: { type: "boolean", default: true },
      randomOrder: { type: "boolean", default: false },
      linkTarget: { type: "string" },
      sizeSlug: { type: "string", default: "large" },
      aspectRatio: { type: "string", default: "auto" },
    },
    content: { kind: "blocks", allowed: ["core/image"] },
  },
  {
    name: "core/file",
    get title() { return __("FileBlock.Title"); }, get description() { return __("FileBlock.Description"); },
    category: "media", icon: "file",
    attributes: { ...TEXT_APPEARANCE, media: { type: "media" }, href: { type: "url" }, fileId: { type: "string", maxLength: 256 },
      fileName: { type: "richtext", default: "" }, textLinkHref: { type: "url" }, textLinkTarget: { type: "enum", values: ["_blank"] },
      showDownloadButton: { type: "boolean", default: true }, downloadButtonText: { type: "richtext", default: "" },
      displayPreview: { type: "boolean", default: null }, previewHeight: { type: "number", default: 600, min: 0 } },
    supports: { anchor: true, align: ["left", "center", "right", "wide", "full"], backgroundColor: true, textColor: false, padding: true, margin: ["top", "bottom", "left", "right"], elementColors: ["link"] },
    content: { kind: "none" },
  },
  {
    name: "core/audio",
    get title() { return __("Audio.Title"); },
    get description() { return __("Audio.Description"); },
    get keywords() { return [__("Audio.Keywords")]; },
    category: "media", icon: "audio",
    attributes: {
      ...TEXT_APPEARANCE,
      media: { type: "media" }, src: { type: "url", default: "" }, caption: richtext(() => __("Common.Description")),
      autoplay: { type: "boolean", default: false }, loop: { type: "boolean", default: false },
      preload: { type: "enum", values: ["none", "metadata", "auto"] },
    },
    supports: { align: ["left", "center", "right", "wide", "full"], anchor: true, padding: true, margin: ["top", "bottom", "left", "right"] },
    content: { kind: "none" },
  },
  {
    name: "core/playlist",
    get title() { return __("Playlist.Title"); },
    get description() { return __("Playlist.Description"); },
    get keywords() { return [__("Audio.Keywords")]; },
    category: "media", icon: "audio",
    attributes: {
      ...TEXT_APPEARANCE,
      type: { type: "enum", values: ["audio"], default: "audio" }, order: { type: "enum", values: ["asc", "desc"], default: "asc" },
      showTracklist: { type: "boolean", default: true }, showImages: { type: "boolean", default: true }, showPlayButtonArtwork: { type: "boolean", default: false },
      showArtists: { type: "boolean", default: true }, showNumbers: { type: "boolean", default: true }, showTrackLength: { type: "boolean", default: true },
      waveformStyle: { type: "enum", values: ["bars", "mirror", "line", "blocks", "dots", "seekbar"], default: "bars" },
      waveformColor: { type: "string", maxLength: 4096 }, waveformGradient: { type: "string", maxLength: 4096 },
      waveformBackgroundColor: { type: "string", maxLength: 4096 }, waveformBackgroundGradient: { type: "string", maxLength: 4096 },
      caption: richtext(() => __("Common.Description")), elements: { type: "object" },
    },
    supports: { align: ["left", "center", "right", "wide", "full"], anchor: true, backgroundColor: true, textColor: true, fontSize: true, padding: true, margin: ["top", "bottom", "left", "right"] },
    providesContext: ["showArtists", "showImages"],
    content: { kind: "blocks", allowed: ["core/playlist-track"] },
  },
  {
    name: "core/playlist-track",
    get title() { return __("Playlist.TrackTitle"); },
    get description() { return __("Playlist.TrackDescription"); },
    category: "media", icon: "audio", parent: ["core/playlist"], usesContext: ["showArtists", "showImages"],
    attributes: {
      media: { type: "media" }, src: { type: "url", default: "" }, type: { type: "enum", values: ["audio"], default: "audio" },
      title: { type: "string", maxLength: 4096 }, artist: { type: "string", maxLength: 4096 }, album: { type: "string", maxLength: 4096 },
      image: { type: "url", default: "" }, imageAlt: { type: "string", maxLength: 4096 }, length: { type: "string", maxLength: 128 },
    },
    content: { kind: "none" },
  },
  {
    name: "core/video",
    get title() {
      return __("Video.Video");
    },
    get description() {
      return __("Common.EmbedAVideoFromYourMediaLibraryOrUploadA");
    },
    category: "media",
    icon: "video",
    supports: { align: ["none", "left", "center", "right", "wide", "full"], anchor: true },
    variations: [
      { name: "video", get title() { return __("Video.Video"); }, attributes: { controls: true } },
      { name: "gif", get title() { return __("Video.Gif"); }, attributes: { controls: false, loop: true, autoplay: true, muted: true, playsInline: true } },
    ],
    attributes: {
      keepEmptyFrame: { type: "boolean", default: false },
      width: { type: "number" },
      height: { type: "number" },
      media: {
        type: "media",
        get title() {
          return __("InserterLibrary.Media");
        },
      },
      src: {
        type: "url",
        get title() {
          return __("Common.URL");
        },
        default: "",
      },
      caption: {
        type: "richtext",
        get title() {
          return __("Common.Description");
        },
        default: "",
      },
      poster: {
        type: "url",
        get title() {
          return __("Common.Cover");
        },
        default: "",
      },
      tracks: {
        type: "array",
        items: "object",
        get title() {
          return __("VideoTracks.Title");
        },
      },
      autoplay: {
        type: "boolean",
        get title() {
          return __("Common.Autoplay");
        },
        default: false,
      },
      loop: {
        type: "boolean",
        get title() {
          return __("Common.Loop");
        },
        default: false,
      },
      muted: {
        type: "boolean",
        get title() {
          return __("Common.Muted");
        },
        default: false,
      },
      controls: {
        type: "boolean",
        get title() {
          return __("Common.ShowControls");
        },
        default: true,
      },
      playsInline: {
        type: "boolean",
        get title() {
          return __("VideoSettings.PlaysInline");
        },
        // 兼容旧项目前台始终输出 playsinline 的行为。
        default: true,
      },
      preload: {
        type: "enum",
        get title() {
          return __("VideoSettings.Preload");
        },
        values: ["none", "metadata", "auto"],
      },
    },
    content: { kind: "none" },
  },
  {
    name: "core/embed",
    get title() {
      return __("Embed.Embed");
    },
    get description() {
      return __("Common.AddABlockThatDisplaysContentEmbeddedFromSitesLike");
    },
    category: "embed",
    icon: "embed",
    supports: { align: ["none", "left", "center", "right", "wide", "full"] },
    variations: [
      {
        name: "youtube",
        get title() { return __("Embed.YouTubeTitle"); },
        get description() { return __("Embed.YouTubeDescription"); },
        attributes: { provider: "youtube" },
        icon: "social:youtube",
      },
      {
        name: "tiktok",
        get title() { return __("Embed.TikTokTitle"); },
        get description() { return __("Embed.TikTokDescription"); },
        attributes: { provider: "tiktok" },
        icon: "social:tiktok",
      },
      {
        name: "spotify",
        get title() { return __("Embed.SpotifyTitle"); },
        get description() { return __("Embed.SpotifyDescription"); },
        attributes: { provider: "spotify" },
        icon: "social:spotify",
      },
      {
        name: "vimeo",
        get title() { return __("Embed.VimeoTitle"); },
        get description() { return __("Embed.VimeoDescription"); },
        attributes: { provider: "vimeo" },
        icon: "social:vimeo",
      },
      {
        name: "dailymotion",
        get title() { return __("Embed.DailymotionTitle"); },
        get description() { return __("Embed.DailymotionDescription"); },
        attributes: { provider: "dailymotion" },
        icon: "embed-dailymotion",
      },
      {
        name: "soundcloud",
        get title() { return __("Embed.SoundCloudTitle"); },
        get description() { return __("Embed.SoundCloudDescription"); },
        attributes: { provider: "soundcloud" },
        icon: "social:soundcloud",
      },
      {
        name: "mixcloud",
        get title() { return __("Embed.MixcloudTitle"); },
        get description() { return __("Embed.MixcloudDescription"); },
        attributes: { provider: "mixcloud" },
        icon: "audio",
      },
      {
        name: "reverbnation",
        get title() { return __("Embed.ReverbNationTitle"); },
        get description() { return __("Embed.ReverbNationDescription"); },
        attributes: { provider: "reverbnation" },
        icon: "audio",
      },
      {
        name: "ted",
        get title() { return __("Embed.TedTitle"); },
        get description() { return __("Embed.TedDescription"); },
        attributes: { provider: "ted" },
        icon: "video",
      },
      {
        name: "videopress",
        get title() { return __("Embed.VideoPressTitle"); },
        get description() { return __("Embed.VideoPressDescription"); },
        attributes: { provider: "videopress" },
        icon: "video",
      },
      {
        name: "wordpress-tv",
        get title() { return __("Embed.WordPressTvTitle"); },
        get description() { return __("Embed.WordPressTvDescription"); },
        attributes: { provider: "wordpress-tv" },
        icon: "video",
      },
      {
        name: "pocket-casts",
        get title() { return __("Embed.PocketCastsTitle"); },
        get description() { return __("Embed.PocketCastsDescription"); },
        attributes: { provider: "pocket-casts" },
        icon: "audio",
      },
      {
        name: "speaker-deck",
        get title() { return __("Embed.SpeakerDeckTitle"); },
        get description() { return __("Embed.SpeakerDeckDescription"); },
        attributes: { provider: "speaker-deck" },
        icon: "embed",
      },
      {
        name: "flickr",
        get title() { return __("Embed.FlickrTitle"); },
        get description() { return __("Embed.FlickrDescription"); },
        attributes: { provider: "flickr" },
        icon: "image",
      },
      {
        name: "cloudup",
        get title() { return __("Embed.CloudupTitle"); },
        get description() { return __("Embed.CloudupDescription"); },
        attributes: { provider: "cloudup" },
        icon: "image",
      },
      {
        name: "reddit",
        get title() { return __("Embed.RedditTitle"); },
        get description() { return __("Embed.RedditDescription"); },
        attributes: { provider: "reddit" },
        icon: "social:reddit",
      },
      {
        name: "bluesky",
        get title() { return __("Embed.BlueskyTitle"); },
        get description() { return __("Embed.BlueskyDescription"); },
        attributes: { provider: "bluesky" },
        icon: "social:bluesky",
      },
      {
        name: "tumblr",
        get title() { return __("Embed.TumblrTitle"); },
        get description() { return __("Embed.TumblrDescription"); },
        attributes: { provider: "tumblr" },
        icon: "social:tumblr",
      },
      {
        name: "twitter",
        get title() { return __("Embed.XTitle"); },
        get description() { return __("Embed.XDescription"); },
        attributes: { provider: "twitter" },
        icon: "social:x",
      },
      {
        name: "issuu",
        get title() { return __("Embed.IssuuTitle"); },
        get description() { return __("Embed.IssuuDescription"); },
        attributes: { provider: "issuu" },
        icon: "embed",
      },
      {
        name: "scribd",
        get title() { return __("Embed.ScribdTitle"); },
        get description() { return __("Embed.ScribdDescription"); },
        attributes: { provider: "scribd" },
        icon: "embed",
      },
      {
        name: "pinterest",
        get title() { return __("Embed.PinterestTitle"); },
        get description() { return __("Embed.PinterestDescription"); },
        attributes: { provider: "pinterest" },
        icon: "social:pinterest",
      },
      {
        name: "amazon-kindle",
        get title() { return __("Embed.KindleTitle"); },
        get description() { return __("Embed.KindleDescription"); },
        attributes: { provider: "amazon-kindle" },
        icon: "social:amazon",
      },
    ],
    attributes: {
      caption: richtext(() => __("Common.Description")),
      allowResponsive: { type: "boolean", default: true },
      playback: { type: "object" },
      url: {
        type: "url",
        get title() {
          return __("Common.URL");
        },
        default: "",
      },
      provider: {
        type: "string",
        get title() {
          return __("Common.Source");
        },
        default: "",
      },
    },
    content: { kind: "none" },
  },
  {
    name: "core/more",
    get title() { return __("ContentBoundary.More"); },
    get description() { return __("ContentBoundary.MoreDescription"); },
    category: "design",
    icon: "more",
    attributes: {
      customText: { type: "string", default: "", maxLength: 8192, get title() { return __("CoreBlocks.ReadMoreText"); } },
      noTeaser: { type: "boolean", default: false, get title() { return __("ContentBoundary.HideExcerpt"); } },
    },
    content: { kind: "none" },
    supports: { multiple: false, className: false, visibility: false },
  },
  {
    name: "core/nextpage",
    get title() { return __("ContentBoundary.PageBreak"); },
    get description() { return __("ContentBoundary.PageBreakDescription"); },
    category: "design",
    icon: "page",
    attributes: {},
    content: { kind: "none" },
    supports: { className: false, visibility: false },
  },
  {
    name: "core/separator",
    get title() {
      return __("Common.Separator");
    },
    get description() {
      return __("Common.CreateABreakBetweenIdeasOrSectionsWithAHorizontal");
    },
    category: "design",
    icon: "separator",
    supports: {
      align: ["none", "left", "center", "right", "wide", "full"],
      backgroundColor: true,
      anchor: true,
      margin: ["top", "bottom"],
    },
    styles: [
      {
        name: "wide",
        get label() {
          return __("Separator.Wide");
        },
      },
      {
        name: "dots",
        get label() {
          return __("Separator.Dots");
        },
      },
    ],
    attributes: {
      gradient: { type: "string" },
      customGradient: { type: "string" },
      customCss: { type: "string", maxLength: 8192 },
      tagName: {
        type: "enum",
        get title() {
          return __("Separator.Element");
        },
        values: ["hr", "div"],
        default: "hr",
      },
      opacity: {
        type: "enum",
        get title() {
          return __("Separator.Opacity");
        },
        values: ["alpha-channel", "css"],
        default: "alpha-channel",
      },
    },
    content: { kind: "none" },
  },
  {
    name: "core/freeform",
    get title() {
      return __("CoreBlocks.Classic");
    },
    get description() {
      return __("ClassicBlock.Description");
    },
    category: "text",
    icon: "classic",
    attributes: { html: { type: "string", title: "HTML", default: "" } },
    content: { kind: "none" },
  },
  {
    name: "core/html",
    get title() {
      return __("Common.CustomHTML");
    },
    get description() {
      return __("Common.AddCustomHTMLCodeAndPreviewItAsYouEdit");
    },
    category: "text",
    icon: "code",
    attributes: { html: { type: "string", title: "HTML", default: "" } },
    content: { kind: "none" },
  },
  {
    name: "core/columns",
    get title() {
      return __("Blocks.Columns");
    },
    get description() {
      return __("Common.DisplayContentInMultipleColumnsWithBlocksAddedToEach");
    },
    category: "design",
    icon: "columns",
    attributes: {
      isStackedOnMobile: { type: "boolean", default: true },
      verticalAlign: {
        type: "enum",
        get title() {
          return __("Common.VerticalAlignment");
        },
        values: ["top", "center", "bottom"],
        default: "top",
      },
    },
    content: { kind: "blocks", allowed: ["core/column"] },
    supports: { align: ["wide", "full"], anchor: true, templateLock: true },
  },
  {
    name: "core/column",
    get title() {
      return __("Blocks.Columns");
    },
    get description() {
      return __("Common.ASingleColumnWithinAColumnsBlock");
    },
    category: "design",
    icon: "columns",
    attributes: {
      verticalAlign: { type: "enum", values: ["top", "center", "bottom", "stretch"], default: null },
      width: {
        type: "string",
        get title() {
          return __("Common.Width");
        },
        default: "",
      },
    },
    content: { kind: "blocks" },
    parent: ["core/columns"],
    supports: { templateLock: true },
  },
  {
    name: "core/buttons",
    get title() {
      return __("Common.Buttons");
    },
    get description() {
      return __("Common.PromptVisitorsToTakeActionWithAGroupOfButton");
    },
    category: "design",
    icon: "button",
    attributes: {
      buttonGap: {
        type: "object",
        get title() {
          return __("DimensionsPanel.BlockSpacing");
        },
      },
      layout: {
        type: "object",
        get title() {
          return __("LayoutPanel.Layout");
        },
      },
    },
    supports: { align: ["wide", "full"] },
    content: { kind: "blocks", allowed: ["core/button"] },
  },
  {
    name: "core/button",
    get title() {
      return __("Common.Button");
    },
    get description() {
      return __("Common.PromptVisitorsToTakeActionWithAButtonStyleLink");
    },
    category: "design",
    icon: "button",
    attributes: {
      ...TEXT_APPEARANCE,
      buttonWidth: { type: "string" },
      tagName: { type: "enum", values: ["a", "button"], default: "a" },
      type: { type: "enum", values: ["button", "submit", "reset"], default: "button" },
      title: { type: "string", bindable: true },
      text: richtext(() => __("Catalog.Text"), true),
      url: {
        bindable: true,
        type: "url",
        get title() {
          return __("Common.URL");
        },
        default: "",
      },
      rel: { type: "string", bindable: true },
      target: {
        bindable: true,
        type: "string",
        get title() {
          return __("Common.LinkTarget");
        },
      },
      textAlign: {
        type: "enum",
        get title() {
          return __("BlockTools.AlignText");
        },
        values: ["left", "center", "right"],
      },
      style: {
        type: "string",
        get title() {
          return __("Announce.Style");
        },
        default: "",
      },
    },
    content: { kind: "inline", attribute: "text" },
    supports: { ...TYPOGRAPHY, margin: [], anchor: true, writingMode: true },
    styles: [
      {
        name: "fill",
        get label() {
          return __("Button.Fill");
        },
      },
      {
        name: "outline",
        get label() {
          return __("Button.Outline");
        },
      },
    ],
    parent: ["core/buttons"],
  },
  {
    name: "core/table",
    get title() {
      return __("Common.Table");
    },
    get description() {
      return __("Common.CreateStructuredContentInRowsAndColumnsToDisplayInformation");
    },
    category: "text",
    icon: "table",
    styles: [
      { name: "stripes", get label() { return __("Table.Stripes"); } },
    ],
    attributes: {
      headerRowCount: { type: "integer", default: 0, min: 0, max: 1000 },
      footerRowCount: { type: "integer", default: 0, min: 0, max: 1000 },
      hasFixedLayout: { type: "boolean", default: false },
      customCss: { type: "string", maxLength: 8192 },
      rows: {
        type: "array",
        get title() {
          return __("Common.Rows");
        },
        items: "object",
        default: [],
      },
      hasHeader: {
        type: "boolean",
        get title() {
          return __("Common.HeaderRow");
        },
        default: false,
      },
      caption: richtext(() => __("Common.Description")),
    },
    content: { kind: "none" },
  },
  {
    name: "core/group",
    get title() {
      return __("Common.Group");
    },
    get description() {
      return __("Common.GatherBlocksInALayoutContainer");
    },
    get variations() {
      return [
        {
          name: "group-row",
          title: __("GroupLayout.Row"),
          description: __("GroupLayout.RowDescription"),
          icon: "row",
          attributes: { layout: { type: "flex", flexWrap: "nowrap" } },
        },
        {
          name: "group-stack",
          title: __("GroupLayout.Stack"),
          description: __("GroupLayout.StackDescription"),
          icon: "stack",
          attributes: { layout: { type: "flex", orientation: "vertical" } },
        },
        {
          name: "group-grid",
          title: __("GroupLayout.Grid"),
          description: __("GroupLayout.GridDescription"),
          icon: "grid",
          attributes: { layout: { type: "grid" } },
        },
      ];
    },
    category: "design",
    icon: "group",
    attributes: {
      backgroundImage: { type: "object" },
      backgroundSize: { type: "string", default: null, maxLength: 64 },
      backgroundPosition: { type: "string", default: null, maxLength: 64 },
      backgroundRepeat: { type: "enum", values: ["repeat", "no-repeat"], default: null },
      backgroundAttachment: { type: "enum", values: ["scroll", "fixed"], default: null },
      ...BORDER_ATTRIBUTES,
      tagName: {
        type: "enum",
        get title() {
          return __("QueryPanel.Tag");
        },
        values: ["div", "header", "main", "section", "article", "aside", "footer", "nav"],
        default: "div",
      },
      ariaLabel: { type: "string", maxLength: 256 },
      elements: { type: "object" },
      position: {
        type: "enum",
        get title() {
          return __("Group.Position");
        },
        values: ["default", "sticky"],
        default: "default",
      },
    },
    content: { kind: "blocks" },
    supports: {
      align: ["wide", "full"],
      backgroundColor: true,
      textColor: true,
      padding: true,
      margin: ["top", "bottom"],
      minHeight: true,
      minWidth: true,
      layout: true,
      blockGap: true,
      anchor: true,
      templateLock: true,
    },
  },
  {
    name: "core/query-total",
    get title() { return __("QueryTotal.Title"); },
    get description() { return __("QueryTotal.Description"); },
    category: "theme", icon: "loop", ancestor: ["core/query"], usesContext: ["query"], render: "renderer",
    content: { kind: "none" },
    attributes: {
      ...TEXT_APPEARANCE,
      displayType: { type: "enum", values: ["total-results", "range-display"], default: "total-results", get title() { return __("QueryTotal.Display"); } },
    },
    supports: { ...TYPOGRAPHY, anchor: true, align: ["wide", "full"], gradients: true, borderControls: ["color", "style", "width", "radius"] },
  },
  {
    name: "core/navigation",
    get title() {
      return __("CommandPalette.Navigation");
    },
    category: "theme",
    icon: "menu",
    attributes: {
      ariaLabel: { type: "string" },
      layout: { type: "object", default: { type: "flex" }, get title() { return __("LayoutPanel.Layout"); } },
      ref: { type: "integer", min: 1 },
      overlayMenu: { type: "enum", values: ["never", "mobile", "always"], default: "mobile" },
      hasIcon: { type: "boolean", default: true },
      icon: { type: "enum", values: ["handle", "menu"], default: "handle" },
      showSubmenuIcon: { type: "boolean", default: true },
      submenuVisibility: { type: "enum", values: ["hover", "click", "always"], default: "hover" },
      openSubmenusOnClick: { type: "boolean" },
      overlay: { type: "string" },
      maxNestingLevel: { type: "number", default: DEFAULT_NAVIGATION_NESTING_LEVEL },
      overlayTextColor: { type: "color" },
      customOverlayTextColor: { type: "string" },
      overlayBackgroundColor: { type: "color" },
      customOverlayBackgroundColor: { type: "string" },
    },
    content: { kind: "blocks", allowed: NAVIGATION_ROOT_BLOCKS },
    supports: { ...TYPOGRAPHY, anchor: true, layout: true },
  },
  {
    name: "core/read-more",
    get title() { return __("ReadMore.Title"); },
    get description() { return __("ReadMore.Description"); },
    category: "theme",
    icon: "link",
    attributes: {
      ...TEXT_APPEARANCE,
      content: richtext(() => __("ReadMore.LinkText")),
      linkTarget: { type: "string", default: "_self", maxLength: 256 },
    },
    content: { kind: "inline", attribute: "content" },
    supports: { ...TYPOGRAPHY, anchor: true, margin: ["top", "bottom"] },
  },
  {
    name: "core/page-list",
    get title() { return __("PageList.Title"); },
    get description() { return __("PageList.Description"); },
    category: "widgets",
    icon: "pages",
    attributes: { ...TEXT_APPEARANCE, elements: { type: "object" }, parentPageID: { type: "integer", default: 0, min: -1 } },
    content: { kind: "none" },
    supports: { ...TYPOGRAPHY, anchor: true },
    render: "renderer",
  },
  {
    name: "core/categories",
    get title() { return __("TermsList.Title"); },
    get description() { return __("TermsList.Description"); },
    category: "widgets",
    icon: "category",
    variations: [
      { name: "terms", get title() { return __("TermsList.Title"); }, icon: "category", attributes: { taxonomy: "tag" } },
      { name: "categories", get title() { return __("TermsList.Categories"); }, get description() { return __("TermsList.CategoriesDescription"); }, icon: "category", attributes: { taxonomy: "category" }, isDefault: true },
    ],
    attributes: {
      ...TEXT_APPEARANCE,
      elements: { type: "object" },
      taxonomy: { type: "string", default: "category", maxLength: 64 },
      displayAsDropdown: { type: "boolean", default: false },
      showHierarchy: { type: "boolean", default: false },
      showPostCounts: { type: "boolean", default: false },
      showOnlyTopLevel: { type: "boolean", default: false },
      showEmpty: { type: "boolean", default: false },
      label: richtext(() => __("TermsList.LabelText")),
      showLabel: { type: "boolean", default: true },
    },
    content: { kind: "none" },
    supports: { ...TYPOGRAPHY, anchor: true, align: ["left", "center", "right", "wide", "full"] },
    render: "renderer",
  },
  {
    name: "core/social-links",
    get title() { return __("SocialLinks.Title"); },
    get description() { return __("SocialLinks.Description"); },
    get keywords() { return [__("SocialLinks.LinksKeyword")]; },
    category: "widgets", icon: "share",
    attributes: {
      ...TEXT_APPEARANCE,
      iconColor: { type: "string", maxLength: 256 }, customIconColor: { type: "string", maxLength: 256 }, iconColorValue: { type: "string", maxLength: 256 },
      iconBackgroundColor: { type: "string", maxLength: 256 }, customIconBackgroundColor: { type: "string", maxLength: 256 }, iconBackgroundColorValue: { type: "string", maxLength: 256 },
      openInNewTab: { type: "boolean", default: false }, showLabels: { type: "boolean", default: false },
      size: { type: "string", maxLength: 64 }, layout: { type: "object", default: { type: "flex" } },
    },
    supports: { anchor: true, align: ["left", "center", "right"], layout: true, blockGap: true, backgroundColor: true, padding: true, margin: ["top", "bottom", "left", "right"] },
    providesContext: ["openInNewTab", "showLabels", "iconColor", "iconColorValue", "iconBackgroundColor", "iconBackgroundColorValue"],
    content: { kind: "blocks", allowed: ["core/social-link"] },
    styles: [{ name: "default", get label() { return __("Common.Default"); } }, { name: "logos-only", get label() { return __("SocialLinks.LogosOnly"); } }, { name: "pill-shape", get label() { return __("SocialLinks.PillShape"); } }],
  },
  {
    name: "core/social-link",
    get title() { return __("SocialLinks.IconTitle"); },
    get description() { return __("SocialLinks.IconDescription"); },
    category: "widgets", icon: "social:chain", parent: ["core/social-links"],
    attributes: { url: { type: "string", maxLength: 8192 }, service: { type: "string", maxLength: 64 }, label: { type: "string", maxLength: 1024 }, rel: { type: "string", maxLength: 1024 } },
    content: { kind: "none" }, supports: { anchor: true },
    usesContext: ["openInNewTab", "showLabels", "iconColor", "iconColorValue", "iconBackgroundColor", "iconBackgroundColorValue"],
    variations: SOCIAL_LINK_SERVICES.map(item => ({ name: item.name, get title() { return __(item.titleKey); }, attributes: { service: item.name }, icon: item.icon, isDefault: item.name === "wordpress" })),
  },
  {
    name: "core/rss",
    get title() { return __("RssBlock.Title"); },
    get description() { return __("RssBlock.Description"); },
    get keywords() { return [__("RssBlock.AtomKeyword"), __("RssBlock.FeedKeyword")]; },
    category: "widgets", icon: "rss",
    attributes: {
      ...TEXT_APPEARANCE,
      feedURL: { type: "string", default: "", maxLength: 4096 },
      blockLayout: { type: "enum", values: ["list", "grid"], default: "list" },
      columns: { type: "integer", default: 2, min: 2, max: 6 },
      itemsToShow: { type: "integer", default: 5, min: 1, max: 20 },
      displayExcerpt: { type: "boolean", default: false },
      displayAuthor: { type: "boolean", default: false },
      displayDate: { type: "boolean", default: false },
      openInNewTab: { type: "boolean", default: false },
      excerptLength: { type: "integer", default: 55, min: 10, max: 100 },
      rel: { type: "string", maxLength: 1024 },
      elements: { type: "object" },
    },
    content: { kind: "none" },
    supports: { anchor: true, align: ["left", "center", "right", "wide", "full"], textColor: true, backgroundColor: true, padding: true, margin: ["top", "bottom", "left", "right"] },
    render: "renderer",
  },
  {
    name: "core/latest-posts",
    get title() { return __("LatestPosts.Title"); },
    get description() { return __("LatestPosts.Description"); },
    category: "widgets",
    icon: "post-list",
    attributes: {
      ...TEXT_APPEARANCE,
      categories: { type: "array", items: "object" },
      selectedAuthor: { type: "number" },
      postsToShow: { type: "integer", default: 5, min: 1, max: 100 },
      displayPostContent: { type: "boolean", default: false },
      displayPostContentRadio: { type: "enum", values: ["excerpt", "full_post"], default: "excerpt" },
      excerptLength: { type: "integer", default: 55, min: 10, max: 100 },
      displayAuthor: { type: "boolean", default: false },
      displayPostDate: { type: "boolean", default: false },
      order: { type: "enum", values: ["asc", "desc"], default: "desc" },
      orderBy: { type: "enum", values: ["date", "title"], default: "date" },
      displayFeaturedImage: { type: "boolean", default: false },
      featuredImageAlign: { type: "enum", values: ["left", "center", "right"] },
      featuredImageSizeSlug: { type: "string", default: "thumbnail", maxLength: 64 },
      featuredImageSizeWidth: { type: "number", min: 0, max: 10000 },
      featuredImageSizeHeight: { type: "number", min: 0, max: 10000 },
      addLinkToFeaturedImage: { type: "boolean", default: false },
      layout: { type: "object" },
      elements: { type: "object" },
    },
    content: { kind: "none" },
    supports: { ...TYPOGRAPHY, anchor: true, align: ["left", "center", "right", "wide", "full"], layout: true, blockGap: true },
    render: "renderer",
  },
  {
    name: "core/navigation-overlay-close",
    get title() {
      return __("Navigation.OverlayCloseBlock");
    },
    get description() {
      return __("Navigation.OverlayCloseDescription");
    },
    category: "design",
    icon: "close",
    attributes: {
      elements: { type: "object" },
      displayMode: {
        type: "enum",
        values: ["icon", "text", "both"],
        default: "icon",
        get title() {
          return __("Navigation.OverlayCloseDisplay");
        },
      },
      text: richtext(() => __("Elements.Text")),
    },
    content: { kind: "inline", attribute: "text" },
    supports: { ...TYPOGRAPHY },
  },
  ...[false, true].map((submenu): BlockDefinition => ({
    name: submenu ? "core/navigation-submenu" : "core/navigation-link",
    get title() {
      return submenu ? __("Navigation.Submenu") : __("MenuEditor.CustomLinks");
    },
    category: "design",
    icon: "link",
    attributes: {
      label: richtext(() => __("Catalog.Text")),
      url: { type: "url", bindable: true },
      kind: { type: "string" },
      entityType: { type: "string" },
      targetId: { type: "integer", min: 1 },
      description: richtext(() => __("MenuEditor.Description")),
      title: { type: "string" },
      rel: { type: "string" },
      opensInNewTab: { type: "boolean", default: false },
    },
    parent: ["core/navigation", "core/navigation-submenu"],
    content: submenu
      ? {
          kind: "textblocks",
          attribute: "label",
          allowed: ["core/navigation-link", "core/navigation-submenu", "core/page-list", "core/home-link", "core/loginout"],
        }
      : { kind: "inline", attribute: "label" },
    supports: { ...TYPOGRAPHY, anchor: true },
  })),
  {
    name: "core/home-link",
    get title() { return __("HomeLink.Title"); },
    get description() { return __("HomeLink.Description"); },
    category: "design", icon: "link", parent: ["core/navigation"], render: "renderer",
    content: { kind: "inline", attribute: "label" },
    attributes: {
      label: richtext(() => __("Catalog.Text")),
      description: richtext(() => __("MenuEditor.Description")),
      opensInNewTab: { type: "boolean", default: false, get title() { return __("ImageLink.OpenInNewWindow"); } },
    },
    supports: { ...TYPOGRAPHY, anchor: true, backgroundColor: false, textColor: false, padding: false, margin: [] },
  },
  {
    name: "core/footnotes",
    get title() {
      return __("Footnotes.Title");
    },
    get description() {
      return __("Footnotes.Description");
    },
    category: "text",
    icon: "list",
    attributes: { ...TEXT_APPEARANCE, notes: { type: "array", items: "object", default: [] } },
    content: { kind: "none" },
    supports: { ...TYPOGRAPHY, anchor: true, inserter: false, multiple: false },
  },
  ...[true, false].map((title): BlockDefinition => ({
    name: title ? "core/site-title" : "core/site-tagline",
    get title() { return title ? __("SetupPage.SiteTitle") : __("SiteIdentity.Tagline"); },
    get description() { return title ? __("SiteIdentity.TitleDescription") : __("SiteIdentity.TaglineDescription"); },
    category: "theme",
    icon: title ? "heading" : "paragraph",
    attributes: {
      level: { type: "integer", default: title ? 1 : 0, min: 0, max: 6 },
      levelOptions: { type: "array", items: "integer", default: [0, 1, 2, 3, 4, 5, 6] },
      textAlign: { type: "enum", values: ["left", "center", "right"] },
      elements: { type: "object" },
      ...(title ? {
        isLink: { type: "boolean" as const, default: true },
        linkTarget: { type: "string" as const, default: "_self" },
      } : {}),
    },
    content: { kind: "none" },
    supports: { ...TYPOGRAPHY, anchor: true, align: ["wide", "full"] },
    render: "renderer",
  })),
  {
    name: "core/site-logo",
    get title() { return __("SiteLogo.Title"); },
    get description() { return __("SiteLogo.Description"); },
    category: "theme", icon: "site-logo",
    attributes: {
      width: { type: "integer", min: 1 },
      isLink: { type: "boolean", default: true },
      linkTarget: { type: "string", default: "_self" },
      shouldSyncIcon: { type: "boolean" },
      duotone: { type: "array", items: "string", default: null },
      duotonePreset: { type: "string" },
    },
    content: { kind: "none" },
    supports: { anchor: true, align: ["left", "center", "right"], padding: true, margin: ["top", "right", "bottom", "left"] },
    styles: [
      { name: "default", get label() { return __("Common.Default"); } },
      { name: "rounded", get label() { return __("SiteLogo.Rounded"); } },
    ],
    render: "renderer",
  },
  {
    name: "core/spacer",
    get title() { return __("Spacer.Title"); },
    get description() { return __("Spacer.Description"); },
    category: "design", icon: "resize-corner-ne",
    attributes: { height: { type: "string", default: "100px" }, width: { type: "string" } },
    content: { kind: "none" },
    supports: { margin: ["top", "bottom"], anchor: true },
    render: "renderer",
  },
  {
    name: "core/terms-query",
    get title() { return __("TermsQuery.Title"); },
    category: "theme", icon: "category",
    attributes: {
      termQuery: { type: "object", default: DEFAULT_TERM_QUERY },
      tagName: { type: "enum", values: ["div", "main", "section", "aside"], default: "div" },
    },
    content: { kind: "blocks" }, supports: { anchor: true, align: ["wide", "full"], layout: true },
    providesContext: ["termQuery"], usesContext: ["templateSlug"], render: "renderer",
  },
  {
    name: "core/tag-cloud",
    get title() { return __("TagCloud.Title"); },
    get description() { return __("TagCloud.Description"); },
    category: "widgets", icon: "tag",
    attributes: {
      numberOfTags: { type: "integer", default: 45, min: 1, max: 100 },
      taxonomy: { type: "string", default: "tag" }, showTagCounts: { type: "boolean", default: false },
      smallestFontSize: { type: "string", default: "8pt" }, largestFontSize: { type: "string", default: "22pt" },
      ...BORDER_ATTRIBUTES,
    },
    content: { kind: "none" },
    supports: {
      anchor: true, align: ["left", "center", "right", "wide", "full"], padding: true, margin: ["top", "right", "bottom", "left"],
      lineHeight: true, fontFamily: true, fontWeight: true, fontStyle: true, textTransform: true, letterSpacing: true,
    },
    styles: [{ name: "default", get label() { return __("Common.Default"); } }, { name: "outline", get label() { return __("Button.Outline"); } }],
    render: "renderer",
  },
  {
    name: "core/post-author-biography",
    get title() { return __("PostAuthorBiography.Title"); },
    get description() { return __("PostAuthorBiography.Description"); },
    category: "theme", icon: "post-author",
    attributes: {
      textAlign: { type: "enum", values: ["left", "center", "right"] },
      elements: { type: "object" }, ...TEXT_APPEARANCE,
    },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true },
    usesContext: ["contentId", "contentType"], render: "renderer",
  },
  {
    name: "core/post-comments-count",
    get title() { return __("PostComments.CountTitle"); },
    get description() { return __("PostComments.CountDescription"); },
    category: "theme", icon: "post-comments-count",
    attributes: { textAlign: { type: "enum", values: ["left", "center", "right"] }, ...TEXT_APPEARANCE },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true },
    usesContext: ["contentId"], render: "renderer",
  },
  {
    name: "core/post-comments-link",
    get title() { return __("PostComments.LinkTitle"); },
    get description() { return __("PostComments.LinkDescription"); },
    category: "theme", icon: "post-comments-count",
    attributes: { textAlign: { type: "enum", values: ["left", "center", "right"] }, elements: { type: "object" }, customCss: { type: "string", maxLength: 8192 }, ...BORDER_ATTRIBUTES },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, textColor: false, anchor: true },
    usesContext: ["contentId", "contentType"], render: "renderer",
  },
  {
    name: "core/post-comments-form",
    get title() { return __("PostCommentsForm.Title"); },
    get description() { return __("PostCommentsForm.Description"); },
    category: "theme", icon: "post-comments-form",
    attributes: { textAlign: { type: "enum", values: ["left", "center", "right"] }, elements: { type: "object" }, ...TEXT_APPEARANCE },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, fontFamily: false, textDecoration: false, anchor: true },
    usesContext: ["contentId", "contentType"], render: "renderer",
  },
  {
    name: "core/search",
    get title() { return __("SearchBlock.Title"); },
    get description() { return __("SearchBlock.Description"); },
    get keywords() { return [__("SearchBlock.Find")]; },
    category: "widgets", icon: "search",
    attributes: {
      label: { type: "richtext" }, buttonText: { type: "richtext" },
      showLabel: { type: "boolean", default: true }, placeholder: { type: "string", default: "" },
      width: { type: "number" }, widthUnit: { type: "string" },
      buttonPosition: { type: "string", default: "button-outside" }, buttonUseIcon: { type: "boolean", default: false },
      query: { type: "object", default: {} }, tagName: { type: "string", default: "" }, ...TEXT_APPEARANCE,
    },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true, align: ["left", "center", "right"], padding: false },
    render: "renderer",
  },
  {
    name: "core/avatar",
    get title() { return __("Avatar.Title"); },
    get description() { return __("Avatar.Description"); },
    category: "theme", icon: "comment-author-avatar",
    attributes: {
      userId: { type: "number" }, size: { type: "number", default: 96 },
      isLink: { type: "boolean", default: false }, linkTarget: { type: "string", default: "_self" },
      duotone: { type: "array", items: "string", default: null }, duotonePreset: { type: "string" },
      customCss: { type: "string", maxLength: 8192 }, ...BORDER_ATTRIBUTES,
    },
    content: { kind: "none" },
    supports: { anchor: true, align: ["left", "center", "right"], padding: true, margin: ["top", "right", "bottom", "left"] },
    usesContext: ["contentId", "contentType", "commentId"], render: "renderer",
  },
  {
    name: "core/loginout",
    get title() { return __("Loginout.Title"); },
    get description() { return __("Loginout.Description"); },
    category: "theme", icon: "login",
    get keywords() { return ["login", "logout", __("Loginout.FormKeyword")]; },
    attributes: {
      displayLoginAsForm: { type: "boolean", default: false }, redirectToCurrent: { type: "boolean", default: true },
      elements: { type: "object" }, ...TEXT_APPEARANCE,
    },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, textColor: false, anchor: true },
    render: "renderer",
  },
  {
    name: "core/post-navigation-link",
    get title() { return __("PostNavigation.Title"); },
    get description() { return __("PostNavigation.Description"); },
    category: "theme", icon: "next",
    attributes: {
      type: { type: "string", default: "next" }, label: richtext(() => __("PostNavigation.Label")),
      showTitle: { type: "boolean", default: false }, linkLabel: { type: "boolean", default: false },
      arrow: { type: "string", default: "none" }, taxonomy: { type: "string", default: "" },
      textAlign: { type: "enum", values: ["left", "center", "right"] }, elements: { type: "object" }, customCss: { type: "string", maxLength: 8192 },
    },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true, padding: false, margin: [] },
    usesContext: ["contentId", "contentType"], render: "renderer",
    variations: [
      { name: "post-previous", get title() { return __("PostNavigation.PreviousPost"); }, get description() { return __("PostNavigation.PreviousDescription"); }, attributes: { type: "previous" }, icon: "previous" },
      { name: "post-next", get title() { return __("PostNavigation.NextPost"); }, get description() { return __("PostNavigation.NextDescription"); }, attributes: { type: "next" }, icon: "next", isDefault: true },
    ],
  },
  {
    name: "core/query-title",
    get title() { return __("QueryTitle.Title"); },
    get description() { return __("QueryTitle.Description"); },
    category: "theme", icon: "title",
    attributes: {
      type: { type: "string" }, level: { type: "integer", default: 1, min: 0, max: 6 }, levelOptions: { type: "array", items: "number" },
      showPrefix: { type: "boolean", default: true }, showSearchTerm: { type: "boolean", default: true },
      textAlign: { type: "enum", values: ["left", "center", "right"] }, ...TEXT_APPEARANCE,
    },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true, align: ["wide", "full"] },
    usesContext: ["query", "contentType"], render: "renderer",
    variations: [
      { name: "archive-title", get title() { return __("QueryTitle.ArchiveTitle"); }, get description() { return __("QueryTitle.ArchiveDescription"); }, attributes: { type: "archive" }, icon: "title", isDefault: true },
      { name: "search-title", get title() { return __("QueryTitle.SearchResultsTitle"); }, get description() { return __("QueryTitle.SearchDescription"); }, attributes: { type: "search" }, icon: "title" },
      { name: "post-type-label", get title() { return __("QueryTitle.PostTypeTitle"); }, get description() { return __("QueryTitle.PostTypeDescription"); }, attributes: { type: "post-type" }, icon: "title" },
    ],
  },
  {
    name: "core/post-time-to-read",
    get title() { return __("PostTimeToRead.Title"); },
    get description() { return __("PostTimeToRead.Description"); },
    category: "theme", icon: "time",
    attributes: {
      displayAsRange: { type: "boolean", default: true },
      displayMode: { type: "string", default: "time" },
      averageReadingSpeed: { type: "number", default: 189 },
      textAlign: { type: "enum", values: ["left", "center", "right"] }, ...TEXT_APPEARANCE,
    },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true },
    usesContext: ["contentId", "contentType"],
    variations: [
      { name: "time-to-read", get title() { return __("PostTimeToRead.TimeTitle"); }, get description() { return __("PostTimeToRead.TimeDescription"); }, attributes: { displayMode: "time" }, icon: "time", isDefault: true },
      { name: "word-count", get title() { return __("PostTimeToRead.WordCountTitle"); }, get description() { return __("PostTimeToRead.WordCountDescription"); }, attributes: { displayMode: "words" }, icon: "word-count" },
    ],
    render: "renderer",
  },
  {
    name: "core/post-terms",
    get title() { return __("PostTerms.Title"); },
    category: "theme", icon: "post-categories",
    attributes: {
      term: { type: "string" }, separator: { type: "string", default: ", " },
      prefix: richtext(() => __("PostTerms.Prefix"), true), suffix: richtext(() => __("PostTerms.Suffix"), true),
      textAlign: { type: "enum", values: ["left", "center", "right"] }, elements: { type: "object" }, ...TEXT_APPEARANCE,
    },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true },
    usesContext: ["contentId", "contentType"],
    variations: [
      { name: "category", get title() { return __("PostTerms.Categories"); }, attributes: { term: "category" }, icon: "post-categories", isDefault: true },
      { name: "tag", get title() { return __("PostTerms.Tags"); }, attributes: { term: "tag" }, icon: "post-terms" },
    ],
    render: "renderer",
  },
  {
    name: "core/term-template",
    get title() { return __("TermsQuery.Template"); },
    category: "theme", icon: "category",
    attributes: { layout: { type: "object" }, elements: { type: "object" }, ...TEXT_APPEARANCE },
    content: { kind: "blocks" }, ancestor: ["core/terms-query"],
    supports: { ...TYPOGRAPHY, anchor: true, align: ["wide", "full"], layout: true, blockGap: true },
    usesContext: ["termQuery"], providesContext: ["termId", "taxonomy"], render: "renderer",
  },
  {
    name: "core/term-name",
    get title() { return __("TermsQuery.Name"); },
    category: "theme", icon: "heading",
    attributes: {
      level: { type: "integer", default: 0, min: 0, max: 6 }, levelOptions: { type: "array", items: "number" },
      isLink: { type: "boolean", default: false }, textAlign: { type: "enum", values: ["left", "center", "right"] },
      elements: { type: "object" }, ...TEXT_APPEARANCE,
    },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true, align: ["wide", "full"], margin: [] },
    usesContext: ["termId", "taxonomy"], render: "renderer",
  },
  {
    name: "core/term-count",
    get title() { return __("TermsQuery.Count"); },
    category: "theme", icon: "category",
    attributes: { bracketType: { type: "enum", values: ["none", "round", "square", "curly", "angle"], default: "round" }, ...TEXT_APPEARANCE },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true, margin: [] },
    usesContext: ["termId", "taxonomy"], render: "renderer",
  },
  {
    name: "core/term-description",
    get title() { return __("TermsQuery.Description"); },
    category: "theme", icon: "paragraph",
    attributes: { textAlign: { type: "enum", values: ["left", "center", "right"] }, elements: { type: "object" }, ...BORDER_ATTRIBUTES },
    content: { kind: "none" }, supports: { ...TYPOGRAPHY, anchor: true, align: ["wide", "full"] },
    usesContext: ["termId", "taxonomy"], render: "renderer",
  },
  {
    name: "core/breadcrumbs",
    get title() { return __("BreadcrumbsBlock.Title"); },
    get description() { return __("BreadcrumbsBlock.Description"); },
    category: "theme", icon: "breadcrumbs",
    attributes: {
      prefersTaxonomy: { type: "boolean", default: false },
      separator: { type: "string", default: "/" },
      showHomeItem: { type: "boolean", default: true },
      showCurrentItem: { type: "boolean", default: true },
      showOnHomePage: { type: "boolean", default: false },
      elements: { type: "object" }, ...TEXT_APPEARANCE,
    },
    content: { kind: "none" },
    supports: { ...TYPOGRAPHY, anchor: true, align: ["wide", "full"] },
    render: "renderer",
  },
  {
    name: "core/archives",
    get title() { return __("ArchivesBlock.Title"); },
    get description() { return __("ArchivesBlock.Description"); },
    category: "widgets", icon: "archive",
    attributes: {
      displayAsDropdown: { type: "boolean", default: false },
      showLabel: { type: "boolean", default: true },
      showPostCounts: { type: "boolean", default: false },
      type: { type: "string", default: "monthly" },
      elements: { type: "object" }, ...TEXT_APPEARANCE,
    },
    content: { kind: "none" },
    supports: { ...TYPOGRAPHY, anchor: true, align: ["left", "center", "right", "wide", "full"] },
    render: "renderer",
  },
  {
    name: "core/calendar",
    get title() { return __("CalendarBlock.Title"); },
    get description() { return __("CalendarBlock.Description"); },
    category: "widgets", icon: "calendar",
    get keywords() { return [__("CalendarBlock.PostsKeyword"), __("CalendarBlock.ArchiveKeyword")]; },
    attributes: {
      month: { type: "integer" }, year: { type: "integer" }, elements: { type: "object" },
      customCss: { type: "string", maxLength: 8192 },
    },
    content: { kind: "none" },
    supports: { ...TYPOGRAPHY, anchor: true, align: ["left", "center", "right", "wide", "full"], padding: false, margin: [], textDecoration: false },
    render: "renderer",
  },
];

/** 本地后备定义与后端共享作者能力声明，保持原登记顺序。 */
export const CORE_BLOCKS: readonly BlockDefinition[] = [...CORE_BASE_BLOCKS, ...QUERY_BLOCK_DEFINITIONS, ...POST_BLOCK_DEFINITIONS, ...FINITE_BLOCK_DEFINITIONS].map(sharedAuthoring);

/** 按名字索引。 */
export function indexDefinitions(
  definitions: readonly BlockDefinition[],
): ReadonlyMap<string, BlockDefinition> {
  return new Map(definitions.map((d) => [d.name, d]));
}
