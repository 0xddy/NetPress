/**
 * 列表视图行上的名字与图标（照 WordPress 的 useBlockDisplayTitle({ context: "list-view" }) 与区块图标）：
 * 标题、列表项、按钮、详情有文字时显示文字，其余显示区块名；标题的图标按级别（H1–H6）。
 * 图标用 @wordpress/icons 的名字（WpIcon 画）；区块定义里的图标名是 NetPress 规范图标，这里换成 WP 的同类图标。
 */
import type { Node } from "prosemirror-model";
import { __, hasWpIcon } from "@netpress/editor-sdk";
import { definitionOf } from "../canvas/blocks";
import { activeBlockVariation, blockName } from "../canvas/names";
import { UNKNOWN } from "../schema/schema";
import type { Codec } from "../serialize/json";

/** 核心区块 → WordPress 图标名（WP 没有的用最接近的：嵌入 → globe、引文 → quote、空白 → separator、更多 → page-break）。 */
const BLOCK_ICONS: Readonly<Record<string, string>> = {
  "core/paragraph": "paragraph",
  "core/list-item": "list-item",
  "core/quote": "quote",
  "core/code": "code",
  "core/image": "image",
  "core/gallery": "gallery",
  "core/video": "video",
  "core/audio": "audio",
  "core/file": "file",
  "core/embed": "globe",
  "core/separator": "separator",
  "core/spacer": "separator",
  "core/html": "html",
  "core/columns": "columns",
  "core/column": "column",
  "core/buttons": "buttons",
  "core/button": "button",
  "core/page-list": "pages",
  "core/table": "block-table",
  "core/group": "group",
  "core/freeform": "classic",
  "core/verse": "verse",
  "core/preformatted": "preformatted",
  "core/pullquote": "quote",
  "core/shortcode": "shortcode",
  "core/more": "page-break",
  "core/nextpage": "page-break",
  "core/details": "details",
  "core/cover": "cover",
  "core/media-text": "media-and-text",
  "core/block": "symbol",
  "core/pattern-ref": "symbol",
  "core/query": "loop",
  "core/query-pagination": "query-pagination",
  "core/query-pagination-previous": "query-pagination-previous",
  "core/query-pagination-numbers": "query-pagination-numbers",
  "core/query-pagination-next": "query-pagination-next",
  "core/query-no-results": "loop",
  "core/post-template": "layout",
  "core/query-posts": "post-list",
  "core/query-grid": "grid",
  "core/post-title": "heading",
  "core/post-featured-image": "post-featured-image",
  "core/post-excerpt": "post-excerpt",
  "core/post-date": "post-date",
  "core/post-author": "post-author",
  "core/content": "post",
  "core/site": "home",
  "core/field": "pencil",
};

/** 没有图标的区块（WP 的 blockDefault）。 */
const FALLBACK_ICON = "block-default";

/** 有文字就显示文字的区块与它的文字从哪来（"text" = 区块自己的行内文字）。 */
const TEXT_LABELS: Readonly<Record<string, string>> = {
  "core/heading": "text",
  "core/list-item": "text",
  "core/button": "text",
  "core/navigation-link": "text",
  "core/home-link": "text",
  "core/navigation-submenu": "text",
  "core/details": "summary",
};

function attrString(node: Node, name: string): string {
  const value = node.attrs[name];
  return typeof value === "string" ? value : "";
}

/** 标题级别（1–6，缺省 2）。 */
export function headingLevel(node: Node): number {
  const level = node.attrs.level;
  return typeof level === "number" ? Math.min(6, Math.max(1, Math.round(level))) : 2;
}

/** 区块自己的文字：行内内容的区块是 textContent，列表项 / 引用这类是第一段，按钮的文字可能在属性里。 */
function ownText(node: Node): string {
  if (node.inlineContent) return node.textContent;
  const first = node.firstChild;
  if (first?.isTextblock) return first.textContent;
  return attrString(node, "text");
}

/** 一行的显示信息。 */
export interface RowLabel {
  /** 行上的名字。 */
  readonly label: string;
  /** 区块类型名（播报、拖动小片、行菜单的说明用）。 */
  readonly title: string;
  /** WordPress 图标名。 */
  readonly icon: string;
}

/** 行上的名字、类型名与图标。 */
export function rowLabel(codec: Codec, node: Node): RowLabel {
  const customName = blockName(node);
  if (node.type.name === UNKNOWN) {
    const type = attrString(node, "type");
    const last = type.split("/").pop() ?? "";
    const title = last === "" ? __("BlockPanel.UnknownBlock") : last;
    return { label: customName || title, title, icon: FALLBACK_ICON };
  }
  const definition = definitionOf(codec, node.type);
  if (!definition)
    return { label: customName || node.type.name, title: node.type.name, icon: FALLBACK_ICON };
  const name = definition.name;
  const variation = activeBlockVariation(definition, node);
  let icon = variation?.icon ?? BLOCK_ICONS[name];
  let title = variation?.title ?? definition.title;
  if (name === "core/heading") {
    const level = headingLevel(node);
    icon = `heading-level-${level}`;
    // 空标题显示变体名（WP：「标题3」）
    title = `${definition.title}${level}`;
  } else if (name === "core/list") {
    icon = node.attrs.ordered === true ? "format-list-numbered" : "list";
  }
  if (icon === undefined) icon = hasWpIcon(definition.icon) ? definition.icon : FALLBACK_ICON;
  const source = TEXT_LABELS[name];
  const text =
    source === undefined
      ? ""
      : (source === "text" ? ownText(node) : attrString(node, source)).replace(/\s+/g, " ").trim();
  return { label: customName || (text === "" ? title : text), title: variation?.title ?? definition.title, icon };
}

/** 图片区块的缩略图地址（收起的行右边那一小块）；没有给空串。 */
export function rowImage(codec: Codec, node: Node): string {
  if (node.type.name === UNKNOWN) return "";
  if (definitionOf(codec, node.type)?.name !== "core/image") return "";
  return attrString(node, "src");
}

/** HTML 锚点（行右边的小标签）。 */
export function rowAnchor(node: Node): string {
  return attrString(node, "anchor").trim();
}
