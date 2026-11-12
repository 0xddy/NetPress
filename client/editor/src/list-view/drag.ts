import { editingDocument, type EditingContext } from "../canvas/editing-mode";
/**
 * 列表视图的拖放（纯函数）：拖的是哪些行、指针下面落到哪（之前 / 之后 / 放进容器 / 往外提几层）、
 * 其他行怎么让位，以及放下时的事务。判定照 WordPress 的列表视图：
 * - 指针在一行的上半截：插到这一行前面（上一行是同级时算上一行的后面）；
 * - 下半截：这一行是展开的容器、或指针往右超过它的缩进一格，就放进去（展开的放最前，收起的放最后）；
 *   指针往左越过它的缩进、它又是父级的最后一个，就提到外层（按指针离缩进几格算提几层）；否则插到它后面。
 * - 放不下（父级不收这种区块、放进自己里面）就不换目标。
 * 行高固定（--npa-wp-lv-row），所以不量每一行，按下标算位置。
 */
import { Fragment, Node } from "prosemirror-model";
import { NodeSelection, type EditorState, type Transaction } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { SiblingSelection } from "../canvas/block-selection";
import { subtreeEnd, type TreeRow } from "./tree";
import { canChangeBlocks, canInsertChildren } from "../canvas/locks";
import { allowsBlockNodes } from "../canvas/allowed-blocks";
import { findById } from "../serialize/ids";
import { nodeName } from "../schema/schema";
import { navigationSubmenuWithChildren } from "../canvas/navigation-menu";

/** 行高。 */
export const ROW_HEIGHT = 32;
/** 每层缩进。 */
export const INDENT = 24;

/** 拖的东西。 */
export interface DragSource {
  /** 文档范围。 */
  readonly from: number;
  readonly to: number;
  /** 被拖的区块（同级多选时不止一个）。 */
  readonly nodes: readonly Node[];
  /** 被拖的行（含展开着的子孙行）的下标。 */
  readonly rows: ReadonlySet<number>;
  /** 第一个被拖的行（拖动小片、预览用它的图标与名字）。 */
  readonly first: number;
}

/** 拖第 index 行；它在同级多选里时拖整段多选（selected 是选中行的下标）。 */
export function dragSource(
  rows: readonly TreeRow[],
  index: number,
  selected: readonly number[],
): DragSource {
  const group = selected.length > 1 && selected.includes(index) ? selected : [index];
  const dragged = new Set<number>();
  const nodes: Node[] = [];
  for (const at of group) {
    nodes.push(rows[at]!.node);
    for (let i = at; i < subtreeEnd(rows, at); i++) dragged.add(i);
  }
  const head = rows[group[0]!]!;
  const tail = rows[group[group.length - 1]!]!;
  return {
    from: head.pos,
    to: tail.pos + tail.node.nodeSize,
    nodes,
    rows: dragged,
    first: group[0]!,
  };
}

/** 放到哪。 */
export interface DropTarget {
  /** 容器节点前的位置；null 是文档本身。 */
  readonly parentPos: number | null;
  /** 插到容器的第几个孩子前（ProseMirror 序号）。 */
  readonly index: number;
  /** 插入点的文档位置。 */
  readonly at: number;
  /** 落下后的层级（预览的缩进）。 */
  readonly depth: number;
  /** 放进的容器那一行（描焦点框）；不是放进容器给 -1。 */
  readonly nestIn: number;
  /** 让位的分界：这一行（下标）起往下的行让出一行；放在最后给 rows.length。 */
  readonly gapBefore: number;
}

/** 指针：在第几个可见格子（拖动时被拖的行收起、落点处空出一格）、格子里的上下比例、离行左边多远。 */
export interface DropPoint {
  /** 从树顶往下的像素。 */
  readonly y: number;
  /** 从行左边往右的像素。 */
  readonly x: number;
}

function childOffset(parent: Node, index: number): number {
  let offset = 0;
  for (let i = 0; i < index && i < parent.childCount; i++) offset += parent.child(i).nodeSize;
  return offset;
}

function parentNode(doc: Node, parentPos: number | null): Node | null {
  return parentPos === null ? doc : doc.nodeAt(parentPos);
}

/** 插入点的文档位置。 */
export function insertPos(doc: Node, parentPos: number | null, index: number): number {
  const parent = parentNode(doc, parentPos);
  if (!parent) return -1;
  const start = parentPos === null ? 0 : parentPos + 1;
  return start + childOffset(parent, index);
}

/** 将拖入普通链接的区块作为新子菜单的实际子项。 */
function navigationDrop(context: EditingContext, source: DragSource, pos: number): Node | null {
  const $at = editingDocument(context).resolve(pos);
  const link = $at.nodeAfter;
  if (link?.type.name !== nodeName("core/navigation-link")) return null;
  return navigationSubmenuWithChildren(context, {
    from: pos, to: pos + link.nodeSize, parent: $at.parent, index: $at.index(), count: 1,
  }, Fragment.from(source.nodes));
}

/** 同一菜单的其它投影已经含有原始节点，不能把投影 ID 当成新节点插入。 */
function duplicatesSharedMenuItems(doc: Node, parentPos: number | null, content: Fragment, sourceFrom?: number): boolean {
  if (parentPos === null) return false;
  const $parent = doc.resolve(parentPos + 1);
  for (let depth = $parent.depth; depth > 0; depth--) {
    const menu = $parent.node(depth);
    if (menu.type.name !== nodeName("core/navigation") || menu.attrs.ref == null) continue;
    if (sourceFrom !== undefined && sourceFrom >= $parent.start(depth) && sourceFrom < $parent.end(depth)) return false;
    const ids = new Set<string>();
    const itemId = (node: Node) => node.attrs.npMenuSourceId ?? node.attrs.id;
    content.descendants((node) => {
      const id = itemId(node);
      if (typeof id === "string") ids.add(id);
    });
    let duplicate = false;
    menu.descendants((node) => {
      duplicate ||= ids.has(itemId(node));
      return !duplicate;
    });
    return duplicate;
  }
  return false;
}

/** 这个容器的第 index 个孩子前能不能放下被拖的区块（也不能放进它们自己里面）。 */
export function canDrop(
  context: EditingContext,
  source: DragSource,
  parentPos: number | null,
  index: number,
): boolean {
  const doc = editingDocument(context);
  if (parentPos !== null && parentPos >= source.from && parentPos < source.to) return false;
  if (!canChangeBlocks(context, source.from, source.to, "move")) return false;
  const $from = doc.resolve(source.from);
  const sourceParent = $from.depth > 0 ? $from.before() : null;
  const parent = parentNode(doc, parentPos);
  if (!parent) return false;
  const content = Fragment.from(source.nodes);
  if (sourceParent !== parentPos && duplicatesSharedMenuItems(doc, parentPos, content, source.from)) return false;
  if (parentPos !== null && parent.type.name === nodeName("core/navigation-link")) {
    return index === 0 && canChangeBlocks(context, source.from, source.to, "remove") &&
      navigationDrop(context, source, parentPos) !== null;
  }
  if (
    sourceParent !== parentPos &&
    (!canInsertChildren(context, parentPos, source.nodes.map(node => node.type)) || !canChangeBlocks(context, source.from, source.to, "remove"))
  )
    return false;
  if (sourceParent !== parentPos && !allowsBlockNodes(parent, source.nodes)) return false;
  return parent.canReplace(index, index, content);
}

/** 被拖的行收起后、第 i 行前面还剩几行被拖的。 */
function draggedBefore(source: DragSource, index: number): number {
  let count = 0;
  for (const at of source.rows) if (at < index) count++;
  return count;
}

/** 插入点之后的第一行（不算被拖的）：让位从它开始。 */
function gapRow(rows: readonly TreeRow[], source: DragSource, at: number): number {
  for (let i = 0; i < rows.length; i++) if (!source.rows.has(i) && rows[i]!.pos >= at) return i;
  return rows.length;
}

/** 可见格子：被拖的行不占格子，落点处多一个空格子。 */
function visibleRows(rows: readonly TreeRow[], source: DragSource): number[] {
  const list: number[] = [];
  for (let i = 0; i < rows.length; i++) if (!source.rows.has(i)) list.push(i);
  return list;
}

/** 空格子在第几格。 */
export function gapSlot(source: DragSource, target: DropTarget): number {
  return target.gapBefore - draggedBefore(source, target.gapBefore);
}

/** 第 i 行拖动时往下挪几行（负的往上）：被拖的行收起、落点处让出一行。 */
export function displacement(source: DragSource, target: DropTarget | null, index: number): number {
  if (source.rows.has(index)) return 0;
  const shift = target !== null && index >= target.gapBefore ? 1 : 0;
  return shift - draggedBefore(source, index);
}

function target(
  context: EditingContext,
  rows: readonly TreeRow[],
  source: DragSource,
  parentPos: number | null,
  index: number,
  depth: number,
  nestIn: number,
  accepts: (parentPos: number | null, index: number) => boolean,
): DropTarget | null {
  const doc = editingDocument(context);
  if (!accepts(parentPos, index)) return null;
  const at = insertPos(doc, parentPos, index);
  return { parentPos, index, at, depth, nestIn, gapBefore: gapRow(rows, source, at) };
}

/**
 * 指针下面的落点；放不下给 null（调用方保留上一个目标，同 WP）。
 * current 是当前的目标：指针在空出来的那一格里时不变。
 */
export function dropTarget(
  context: EditingContext,
  rows: readonly TreeRow[],
  source: DragSource,
  point: DropPoint,
  current: DropTarget | null,
  accepts = (parentPos: number | null, index: number) => canDrop(context, source, parentPos, index),
): DropTarget | null {
  const visible = visibleRows(rows, source);
  if (visible.length === 0) return null;
  const gap = current ? gapSlot(source, current) : -1;
  const slot = Math.max(0, Math.floor(point.y / ROW_HEIGHT));
  if (slot === gap) return current;
  const shifted = gap >= 0 && slot > gap ? slot - 1 : slot;
  const lastSlot = Math.min(shifted, visible.length - 1);
  const pastEnd = shifted >= visible.length;
  let candidate = visible[lastSlot]!;
  let below = pastEnd || point.y - slot * ROW_HEIGHT >= ROW_HEIGHT / 2;
  // 上半截：上一行是同级就当成上一行的下半截
  if (!below && lastSlot > 0) {
    const previous = visible[lastSlot - 1]!;
    if (rows[previous]!.parentPos === rows[candidate]!.parentPos) {
      candidate = previous;
      below = true;
    }
  }
  const row = rows[candidate]!;
  if (!below) return target(context, rows, source, row.parentPos, row.childIndex, row.depth, -1, accepts);

  const indent = (row.depth + 1) * INDENT;
  // 放进容器：展开着且有孩子，或指针往右超过缩进一格
  if (row.listFrom !== null && ((row.expanded && row.expandable) || point.x > indent + INDENT)) {
    const index = row.expanded ? row.listFrom : row.node.childCount;
    const inside = target(context, rows, source, row.pos, index, row.depth + 1, candidate, accepts);
    if (inside) return inside;
  }
  if (row.node.type.name === nodeName("core/navigation-link") && point.x > indent + INDENT) {
    const inside = target(context, rows, source, row.pos, 0, row.depth + 1, candidate, accepts);
    if (inside) return inside;
  }
  // 往外提：指针在缩进左边、而且它后面那一行更浅（它是父级最后一个）
  if (row.depth > 0 && point.x < indent) {
    const nextIndex = visible[visible.indexOf(candidate) + 1];
    const nextDepth = nextIndex === undefined ? 0 : rows[nextIndex]!.depth;
    const wanted = Math.round(Math.abs(point.x - indent) / INDENT);
    const levels = Math.max(0, Math.min(wanted, row.depth - nextDepth));
    let outer = candidate;
    for (let i = 0; i < levels && rows[outer]!.parent >= 0; i++) outer = rows[outer]!.parent;
    if (outer !== candidate) {
      const up = rows[outer]!;
      const lifted = target(context, rows, source, up.parentPos, up.childIndex + 1, up.depth, -1, accepts);
      if (lifted) return lifted;
    }
  }
  return target(context, rows, source, row.parentPos, row.childIndex + 1, row.depth, -1, accepts);
}

/** 验证移动范围并把节点带到部件自己的 schema，保留块 ID。 */
export function transferableBlocks(from: EditorState, to: EditorState, source: DragSource): Fragment | null {
  if (!canChangeBlocks(from, source.from, source.to, "move") ||
      !canChangeBlocks(from, source.from, source.to, "remove")) return null;
  const content = from.doc.slice(source.from, source.to);
  if (content.openStart || content.openEnd) return null;
  let valid = true;
  content.content.descendants(node => {
    if (node.type.name === nodeName("core/template-part") ||
        typeof node.attrs.id === "string" && findById(to.doc, node.attrs.id)) valid = false;
    return valid;
  });
  if (!valid) return null;
  const schema = to.doc.type.schema;
  return Fragment.from(source.nodes.map(node => Node.fromJSON(schema, node.toJSON())));
}

export function acceptsTransfer(state: EditorState, content: Fragment, parentPos: number | null, index: number): boolean {
  const parent = parentNode(state.doc, parentPos);
  if (!parent || index < 0 || index > parent.childCount) return false;
  const nodes: Node[] = [];
  content.forEach(node => nodes.push(node));
  return canInsertChildren(state, parentPos, nodes.map(node => node.type)) &&
    allowsBlockNodes(parent, nodes) && parent.canReplace(index, index, content) &&
    !duplicatesSharedMenuItems(state.doc, parentPos, content);
}

export function transferredSelection(tr: Transaction, at: number, content: Fragment): Transaction {
  const first = content.firstChild!;
  return tr.setSelection(content.childCount === 1 && NodeSelection.isSelectable(first)
    ? NodeSelection.create(tr.doc, at)
    : SiblingSelection.fromJSON(tr.doc, { anchor: at, head: at + content.size }));
}

/** 放下：把被拖的区块移到目标处，选中它们；放回原处给 null。 */
export function moveTransaction(
  state: EditorState,
  source: DragSource,
  drop: DropTarget,
): Transaction | null {
  if (drop.at >= source.from && drop.at <= source.to) return null;
  if (!canDrop(state, source, drop.parentPos, drop.index)) return null;
  const content = state.doc.slice(source.from, source.to).content;
  const tr = state.tr.delete(source.from, source.to);
  if (drop.parentPos !== null) {
    const submenu = navigationDrop(state, source, drop.parentPos);
    if (submenu) {
      const pos = tr.mapping.map(drop.parentPos);
      tr.replaceWith(pos, pos + tr.doc.nodeAt(pos)!.nodeSize, submenu);
      const firstChild = pos + 1 + submenu.firstChild!.nodeSize;
      return transferredSelection(closeHistory(tr), firstChild, content).setMeta("uiEvent", "drop").scrollIntoView();
    }
  }
  const at = tr.mapping.map(drop.at);
  tr.insert(at, content);
  return transferredSelection(tr, at, content).setMeta("uiEvent", "drop").scrollIntoView();
}
