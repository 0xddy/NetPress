/**
 * 列表视图的区块树（纯函数，不碰 DOM）：文档 → 一行一个区块的扁平表。
 * 折叠的容器不列孩子；列表项 / 引用在 ProseMirror 里第一段是自己的文字，那一段不单独列一行。
 */
import { isPluginBlock } from "../inserter/catalog";
import type { Node } from "prosemirror-model";
import { blockTarget, definitionOf, type DocState } from "../canvas/blocks";
import type { ContentKind } from "../schema/definitions";
import { UNKNOWN } from "../schema/schema";
import type { Codec } from "../serialize/json";

/** 树里的一行。 */
export interface TreeRow {
  /** 节点前的位置。 */
  readonly pos: number;
  readonly node: Node;
  /** 层级（顶层为 0，缩进用它）。 */
  readonly depth: number;
  readonly id: string | null;
  /** 类型名（列表项没有，只显示文字）。 */
  readonly kind: string;
  /** 类型后面那一小段：开头的文字、项数、文件名。 */
  readonly snippet: string;
  readonly icon: string;
  /** 有子区块的容器。 */
  readonly expandable: boolean;
  readonly expanded: boolean;
  /** 插件带来的区块。 */
  readonly plugin: boolean;
  /** 编辑器不认识的类型（原样保留）。 */
  readonly unknown: boolean;
}

/** 摘要最多这么多个字。 */
const SNIPPET = 20;

function cut(text: string): string {
  const chars = Array.from(text.trim().replace(/\s+/g, " "));
  if (chars.length === 0) return "";
  return chars.length > SNIPPET ? `${chars.slice(0, SNIPPET).join("")}…` : chars.join("");
}

/** 区块自己的文字：文本区块是行内内容，列表项 / 引用是第一段。 */
function textOf(kind: ContentKind | undefined, node: Node): string {
  if (kind === "inline") return node.textContent;
  if (kind === "textblocks") return node.childCount > 0 ? node.child(0).textContent : "";
  return "";
}

function attrString(node: Node, name: string): string {
  const value = node.attrs[name];
  return typeof value === "string" ? value : "";
}

/** 原子区块没有文字：拿几个常见属性顶一下。 */
function attrText(node: Node): string {
  for (const name of ["title", "label", "name", "alt", "caption"]) {
    const value = attrString(node, name);
    if (value !== "") return value;
  }
  return "";
}

/** 图片：文件名，没有地址就用替代文本。 */
function imageText(node: Node): string {
  const src = attrString(node, "src");
  if (src === "") return cut(attrString(node, "alt"));
  const path = src.split(/[?#]/)[0] ?? "";
  const file =
    path
      .split("/")
      .filter((part) => part !== "")
      .pop() ?? "";
  return file === "" ? cut(src) : file;
}

function headingLevel(node: Node): number {
  const level = node.attrs.level;
  return typeof level === "number" ? Math.min(6, Math.max(1, Math.round(level))) : 2;
}

/** 行上的文字与图标。 */
function describe(codec: Codec, node: Node): { kind: string; snippet: string; icon: string } {
  if (node.type.name === UNKNOWN) {
    const type = attrString(node, "type");
    const last = type.split("/").pop() ?? "";
    return { kind: last === "" ? "未知区块" : last, snippet: "插件没有启用", icon: "code" };
  }
  const definition = definitionOf(codec, node.type);
  if (!definition) return { kind: node.type.name, snippet: "", icon: "code" };
  const icon = definition.icon === "" ? "code" : definition.icon;
  const text = () => cut(textOf(definition.content.kind, node));
  switch (definition.name) {
    case "core/paragraph":
      return { kind: "段落", snippet: text(), icon };
    case "core/heading":
      return { kind: `标题 ${headingLevel(node)}`, snippet: text(), icon };
    case "core/list":
      return { kind: "列表", snippet: `${node.childCount} 项`, icon };
    case "core/list-item":
      return { kind: "", snippet: text(), icon };
    case "core/columns":
      return { kind: "多列", snippet: `${node.childCount} 栏`, icon };
    case "core/column":
      return { kind: "栏", snippet: "", icon };
    case "core/group":
      return { kind: "分组", snippet: `${node.childCount} 个区块`, icon };
    case "core/image":
      return { kind: "图片", snippet: imageText(node), icon };
    default: {
      const snippet = text();
      return {
        kind: definition.title,
        snippet: snippet === "" ? cut(attrText(node)) : snippet,
        icon,
      };
    }
  }
}

/** 从第几个孩子开始列（容器 0、列表项 / 引用 1、其他不列）。 */
function listFrom(codec: Codec, node: Node): number | null {
  if (node.type.name === UNKNOWN) return null;
  const kind = definitionOf(codec, node.type)?.content.kind;
  if (kind === "blocks") return 0;
  if (kind === "textblocks") return 1;
  return null;
}

function rowOf(
  codec: Codec,
  node: Node,
  pos: number,
  depth: number,
  collapsed: ReadonlySet<string>,
): TreeRow {
  const id = typeof node.attrs.id === "string" ? node.attrs.id : null;
  const from = listFrom(codec, node);
  const expandable = from !== null && node.childCount > from;
  const definition = definitionOf(codec, node.type);
  return {
    pos,
    node,
    depth,
    id,
    ...describe(codec, node),
    expandable,
    expanded: expandable && !(id !== null && collapsed.has(id)),
    plugin: definition !== undefined && isPluginBlock(definition),
    unknown: node.type.name === UNKNOWN,
  };
}

/** 整篇的区块树；collapsed 里是折叠起来的容器 id。 */
export function buildTree(
  codec: Codec,
  doc: Node,
  collapsed: ReadonlySet<string>,
): readonly TreeRow[] {
  const rows: TreeRow[] = [];
  const walk = (parent: Node, start: number, depth: number, from: number): void => {
    parent.forEach((node, offset, index) => {
      if (index < from || !node.isBlock) return;
      const pos = start + offset;
      const row = rowOf(codec, node, pos, depth, collapsed);
      rows.push(row);
      const childFrom = listFrom(codec, node);
      if (row.expanded && childFrom !== null) walk(node, pos + 1, depth + 1, childFrom);
    });
  };
  walk(doc, 0, 0, 0);
  return rows;
}

/** 选区所在的那一行；折叠时落到最近的祖先行，找不到给 -1。 */
export function currentRowIndex(rows: readonly TreeRow[], state: DocState): number {
  const target = blockTarget(state);
  if (!target) return -1;
  let found = -1;
  for (let i = 0; i < rows.length; i++) {
    const row = rows[i]!;
    if (row.pos === target.pos) return i;
    if (row.pos < target.pos && target.pos < row.pos + row.node.nodeSize) found = i;
  }
  return found;
}

/** 按类型或文字筛（忽略大小写）。 */
export function filterRows(rows: readonly TreeRow[], query: string): readonly TreeRow[] {
  const text = query.trim().toLowerCase();
  if (text === "") return rows;
  return rows.filter((row) => `${row.kind} ${row.snippet}`.toLowerCase().includes(text));
}
