/**
 * 列表视图的区块树（纯函数，不碰 DOM）：文档 → 一行一个区块的扁平表。
 * 照 WordPress 的 ListView：容器缺省收起，展开了的才列孩子；列表项 / 引用在 ProseMirror 里第一段是自己的文字，
 * 那一段不单独列一行。另有选中行的计算（单选 / 同级多选 / 分支）与选中区块的祖先（自动展开用）。
 */
import { blockEditingMode, editedSectionId, editingSection, isTemplatePartContentOnly, type EditingContext } from "../canvas/editing-mode";
import type { Node } from "prosemirror-model";
import { __ } from "@netpress/editor-sdk";
import { pageBranches, pageListNavigation, type PageItem, type PageBranch } from "../page-list";
import { blockRange, blockTarget, definitionOf, type DocState } from "../canvas/blocks";
import { isPluginBlock } from "../inserter/catalog";
import { hasQuoteLead, nodeName, UNKNOWN } from "../schema/schema";
import { GALLERY_CAPTION } from "../schema/canvas";
import type { Codec } from "../serialize/json";
import { findById } from "../serialize/ids";
import { rowAnchor, rowImage, rowLabel } from "./labels";
import { isSharedNavigation } from "../canvas/navigation-menu";

export const SCOPED_LIST_ROOTS = ["core/list", "core/navigation", "core/accordion", "core/gallery"];

const listBlock = (node: Node): boolean => node.isBlock && node.type.name !== GALLERY_CAPTION;

/** 树里的一行。 */
export interface TreeRow {
  /** 动态页面只是预览，pos/node 指向所属真实页面列表。 */
  readonly dynamicPage?: {
    readonly ownerId: string;
    readonly pageId: number;
    readonly navigation: boolean;
  };
  /** 节点前的位置。 */
  readonly pos: number;
  readonly node: Node;
  /** 层级（顶层为 0；aria-level 是它加 1）。 */
  readonly depth: number;
  readonly id: string | null;
  /** 行的键（Preact key、展开状态）：有 id 用 id，没有用位置。 */
  readonly key: string;
  /** 行上的名字。 */
  readonly label: string;
  /** 区块类型名。 */
  readonly title: string;
  /** WordPress 图标名。 */
  readonly icon: string;
  /** 有可列出的孩子。 */
  readonly expandable: boolean;
  readonly expanded: boolean;
  /** 从第几个孩子开始列（容器 0、列表项 / 引用 1）；不是容器给 null。 */
  readonly listFrom: number | null;
  /** 父行在表里的下标；顶层 -1。 */
  readonly parent: number;
  /** 父节点前的位置；顶层是 null（父节点是文档）。 */
  readonly parentPos: number | null;
  /** 在父节点里的序号（ProseMirror 的孩子序号）。 */
  readonly childIndex: number;
  /** 在可列出的兄弟里排第几（从 1 起）与兄弟总数：aria-posinset / aria-setsize。 */
  readonly posInSet: number;
  readonly setSize: number;
  /** HTML 锚点。 */
  readonly anchor: string;
  /** 缩略图（图片区块）。 */
  readonly image: string;
  /** 插件带来的区块。 */
  readonly plugin: boolean;
  /** 编辑器不认识的类型（原样保留）。 */
  readonly unknown: boolean;
}

/** 行的键。 */
export function rowKey(node: Node, pos: number): string {
  return typeof node.attrs.id === "string" && node.attrs.id !== "" ? node.attrs.id : `@${pos}`;
}

/** 从第几个孩子开始列（容器 0、列表项 / 引用 1、其他不列）。 */
export function listFrom(codec: Codec, node: Node): number | null {
  if (isSharedNavigation(node)) return null;
  if (node.type.name === UNKNOWN) return null;
  if (node.type.name === nodeName("core/quote")) return hasQuoteLead(node) ? 1 : 0;
  const kind = definitionOf(codec, node.type)?.content.kind;
  if (kind === "blocks") return 0;
  if (kind === "textblocks") return 1;
  return null;
}

/** 整篇的区块树；expanded 里是展开了的容器的键。 */
export function buildTree(
  codec: Codec,
  doc: Node,
  expanded: ReadonlySet<string>,
  rootId?: string,
  pages: readonly PageItem[] = [],
  context?: EditingContext,
): readonly TreeRow[] {
  const rows: TreeRow[] = [];
  // 原生列表隐藏 disabled 容器并提升其可见后代，节点位置仍指向真实文档。
  const includes = (node: Node, pos: number): boolean => {
    if (!context || blockEditingMode(context, pos) !== "disabled") return true;
    const $inside = doc.resolve(pos + 1);
    for (let depth = 1; depth <= $inside.depth; depth++)
      if ($inside.node(depth).attrs.lock?.editing === true) return false;
    const active = editedSectionId(context);
    if (!active) return false;
    for (let depth = 1; depth <= $inside.depth; depth++)
      if ($inside.node(depth).attrs.id === active) return false;
    return !editingSection(context, pos) || node.type.spec.contentRole === true;
  };
  const hasVisibleChildren = (parent: Node, start: number, from: number): boolean => {
    let visible = false;
    parent.forEach((child, offset, index) => {
      if (visible || index < from || !listBlock(child)) return;
      const at = start + offset;
      if (includes(child, at)) visible = true;
      else {
        const childFrom = listFrom(codec, child);
        if (childFrom !== null) visible = hasVisibleChildren(child, at + 1, childFrom);
      }
    });
    return visible;
  };
  const walk = (
    parent: Node,
    start: number,
    depth: number,
    from: number,
    parentRow: number,
    parentPos: number | null,
  ): void => {
    let setSize = 0;
    parent.forEach((node, _offset, index) => {
      if (index >= from && listBlock(node)) setSize++;
    });
    let posInSet = 0;
    parent.forEach((node, offset, index) => {
      if (index < from || !listBlock(node)) return;
      posInSet++;
      const pos = start + offset;
      const key = rowKey(node, pos);
      const childFrom = listFrom(codec, node);
      if (!includes(node, pos)) {
        if (childFrom !== null) walk(node, pos + 1, depth, childFrom, parentRow, pos);
        return;
      }
      const pageList = node.type.name === nodeName("core/page-list");
      const branches = pageList ? pageBranches(pages, Number(node.attrs.parentPageID ?? 0)) : [];
      const expandable = pageList
        ? branches.length > 0
        : childFrom !== null && hasVisibleChildren(node, pos + 1, childFrom);
      const open = expandable && expanded.has(key);
      const definition = node.type.name === UNKNOWN ? undefined : definitionOf(codec, node.type);
      const self = rows.length;
      rows.push({
        pos,
        node,
        depth,
        id: typeof node.attrs.id === "string" ? node.attrs.id : null,
        key,
        ...rowLabel(codec, node),
        expandable,
        expanded: open,
        listFrom: childFrom,
        parent: parentRow,
        parentPos,
        childIndex: index,
        posInSet,
        setSize,
        anchor: rowAnchor(node),
        image: open ? "" : rowImage(codec, node),
        plugin: definition !== undefined && isPluginBlock(definition),
        unknown: node.type.name === UNKNOWN,
      });
      if (open && childFrom !== null) walk(node, pos + 1, depth + 1, childFrom, self, pos);
      if (open && pageList && node.attrs.id) {
        const navigation = pageListNavigation(doc, pos) !== null;
        const stack: {
          branch: PageBranch;
          parent: number;
          depth: number;
          index: number;
          total: number;
        }[] = [];
        const push = (items: readonly PageBranch[], parent: number, depth: number) => {
          for (let index = items.length - 1; index >= 0; index--)
            stack.push({ branch: items[index]!, parent, depth, index, total: items.length });
        };
        push(branches, self, depth + 1);
        while (stack.length) {
          const entry = stack.pop()!,
            branch = entry.branch;
          const virtualKey = `page-list:${node.attrs.id}:${branch.page.id}`;
          const expandedPage = branch.children.length > 0 && expanded.has(virtualKey);
          const rowIndex = rows.length;
          rows.push({
            ...rows[self]!,
            dynamicPage: { ownerId: node.attrs.id, pageId: branch.page.id, navigation },
            id: null,
            key: virtualKey,
            label: branch.page.title.trim() ? branch.page.title : __("PageList.NoTitle"),
            title: branch.page.title,
            icon: "link",
            depth: entry.depth,
            parent: entry.parent,
            parentPos: pos,
            expandable: branch.children.length > 0,
            expanded: expandedPage,
            listFrom: null,
            childIndex: entry.index,
            posInSet: entry.index + 1,
            setSize: entry.total,
            anchor: "",
            image: "",
            plugin: false,
            unknown: false,
          });
          if (expandedPage) push(branch.children, rowIndex, entry.depth + 1);
        }
      }
    });
  };
  if (rootId !== undefined) {
    const root = findById(doc, rootId);
    if (!root || !SCOPED_LIST_ROOTS.includes(definitionOf(codec, root.node.type)?.name ?? "")) return rows;
    walk(root.node, root.pos + 1, 0, 0, -1, root.pos);
  } else walk(doc, 0, 0, 0, -1, null);
  if (context) {
    const siblings = new Map<number, number[]>();
    rows.forEach((row, index) => { const group = siblings.get(row.parent) ?? []; group.push(index); siblings.set(row.parent, group); });
    for (const group of siblings.values()) group.forEach((index, order) => {
      rows[index] = { ...rows[index]!, posInSet: order + 1, setSize: group.length };
    });
  }
  if (!context || !isTemplatePartContentOnly(context)) return rows;
  // 隐藏布局层后读屏仍按显示出来的兄弟数报数，结构命令继续使用真实的父块和位置。
  const siblings = new Map<number, number>();
  for (const row of rows) siblings.set(row.parent, (siblings.get(row.parent) ?? 0) + 1);
  const positions = new Map<number, number>();
  return rows.map(row => {
    const posInSet = (positions.get(row.parent) ?? 0) + 1;
    positions.set(row.parent, posInSet);
    return { ...row, posInSet, setSize: siblings.get(row.parent)! };
  });
}

/** 选区所在的区块的祖先（从外到里）的键：选中的区块藏在收起的容器里时，把这些展开。 */
export function ancestorKeys(doc: Node, pos: number): string[] {
  const $pos = doc.resolve(pos);
  const keys: string[] = [];
  for (let depth = 1; depth <= $pos.depth; depth++)
    keys.push(rowKey($pos.node(depth), $pos.before(depth)));
  return keys;
}

/** 选中的行。 */
export interface RowSelection {
  /** 选中的行的下标（按顺序）；选中的区块藏在收起的容器里时是空的。 */
  readonly rows: readonly number[];
  /** 选中的文档范围（这里面的子孙行算「分支选中」）。 */
  readonly from: number;
  readonly to: number;
  /** 选中的第一个区块的位置（自动展开、滚动用）。 */
  readonly pos: number;
}

/** 当前选区对应的行：多选是范围内的同级行，否则是当前区块那一行。 */
export function selectedRows(
  rows: readonly TreeRow[],
  state: DocState,
  rootId?: string,
): RowSelection | null {
  const range = blockRange(state);
  if (range) {
    const parentPos = state.doc.resolve(range.from);
    const parent = parentPos.depth > 0 ? parentPos.before() : null;
    const picked: number[] = [];
    rows.forEach((row, index) => {
      if (
        !row.dynamicPage &&
        row.parentPos === parent &&
        row.pos >= range.from &&
        row.pos < range.to
      )
        picked.push(index);
    });
    return { rows: picked, from: range.from, to: range.to, pos: range.from };
  }
  if (rootId !== undefined && state.selection.empty) {
    let selected = -1;
    rows.forEach((row, index) => {
      if (state.selection.from > row.pos && state.selection.from < row.pos + row.node.nodeSize)
        selected = index;
    });
    const row = rows[selected];
    if (row)
      return { rows: [selected], from: row.pos, to: row.pos + row.node.nodeSize, pos: row.pos };
  }
  const target = blockTarget(state);
  if (!target) return null;
  const index = rows.findIndex((row) => !row.dynamicPage && row.pos === target.pos);
  return { rows: index >= 0 ? [index] : [], from: target.pos, to: target.end, pos: target.pos };
}

/** 某一行的顶层祖先行（自己是顶层就是自己）。 */
export function topLevelRow(rows: readonly TreeRow[], index: number): number {
  let current = index;
  while (current >= 0 && rows[current]!.parent >= 0) current = rows[current]!.parent;
  return current;
}

/** 一行与它的子孙行占的下标区间 [index, end)。 */
export function subtreeEnd(rows: readonly TreeRow[], index: number): number {
  const depth = rows[index]!.depth;
  let end = index + 1;
  while (end < rows.length && rows[end]!.depth > depth) end++;
  return end;
}
