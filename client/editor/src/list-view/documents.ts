import { nodeName } from "../schema/schema";
import type { EditorStore } from "../ui/store";
import type { TreeRow } from "./tree";
import type { Node } from "prosemirror-model";
import { acceptsTransfer, canDrop, dropTarget, insertPos, transferableBlocks, type DragSource, type DropTarget, type DropPoint, ROW_HEIGHT, INDENT } from "./drag";

/** 部件的文档可共享，树里的引用实例各自维护展开和焦点。 */
export interface ListDocuments {
  readonly root: EditorStore;
  readonly active: string | null;
  readonly parts: ReadonlyMap<string, string>;
  readonly getPart: (name: string) => EditorStore | undefined;
  readonly loadPart: (name: string) => void;
  readonly activate: (reference: TreeRow | null) => boolean;
  readonly focusCanvas: (store: EditorStore) => void;
  readonly transfer: (sourceStore: EditorStore, source: DragSource, destination: DocumentDrop) => boolean;
}

export interface ListEntry {
  readonly row: TreeRow;
  readonly store: EditorStore;
  readonly reference: TreeRow | null;
  readonly local: number;
  readonly localKey: string;
  readonly name?: string;
}

export interface DocumentDrop {
  readonly store: EditorStore;
  readonly reference: TreeRow | null;
  readonly doc: Node;
  readonly target: DropTarget;
  readonly visual: DropTarget;
}

function dropPermission(from: EditorStore, to: EditorStore, source: DragSource) {
  if (from === to) return (parentPos: number | null, index: number) => canDrop(to.state, source, parentPos, index);
  const content = transferableBlocks(from.state, to.state, source);
  return content && ((parentPos: number | null, index: number) => acceptsTransfer(to.state, content, parentPos, index));
}

/** 显示坐标只用于预览，提交使用部件文档中的坐标。 */
export function partDropTarget(
  documents: ListDocuments, entries: readonly ListEntry[], hit: ListEntry,
  from: EditorStore, source: DragSource, point: DropPoint,
): DocumentDrop | null {
  const reference = hit.reference ?? hit.row;
  const name = partName(reference, documents);
  if (!name) return null;
  const store = documents.getPart(name);
  if (!store) {
    documents.loadPart(name);
    return null;
  }
  const { state } = store;
  const canInsert = dropPermission(from, store, source);
  if (!canInsert) return null;
  const depth = reference.depth + 1;
  const refIndex = entries.findIndex(entry => entry.row.key === reference.key);
  const branch = entries.slice(refIndex + 1).filter(entry => entry.reference?.key === reference.key);
  let target: DropTarget | null;
  if (hit.reference) {
    const childRows = branch.map(({ row }) => ({
      ...row, depth: row.depth - depth, parent: row.parent === refIndex ? -1 : row.parent - refIndex - 1,
    }));
    target = dropTarget(state, childRows, { ...source, rows: new Set() },
      { y: hit.local * ROW_HEIGHT + point.y, x: point.x - depth * INDENT }, null, canInsert);
  } else {
    const index = hit.row.expanded ? 0 : state.doc.childCount;
    target = canInsert(null, index) ? {
      at: insertPos(state.doc, null, index), parentPos: null, index, gapBefore: 0, nestIn: -1, depth: 0,
    } : null;
  }
  if (!target) return null;
  const visual = {
    ...target,
    gapBefore: refIndex + 1 + (hit.reference ? target.gapBefore : 0),
    nestIn: hit.reference ? (target.nestIn < 0 ? -1 : refIndex + 1 + target.nestIn) : refIndex,
    depth: target.depth + depth,
  };
  return { store, reference, doc: state.doc, target, visual };
}

/** 根文档的可见行之间可能夹有部件的展开分支。 */
export function rootDropTarget(
  store: EditorStore, rows: readonly TreeRow[], entries: readonly ListEntry[], hit: ListEntry | undefined,
  from: EditorStore, source: DragSource, point: DropPoint,
): DocumentDrop | null {
  const canInsert = dropPermission(from, store, source);
  if (!canInsert) return null;
  const { state } = store;
  const target = dropTarget(state, rows, { ...source, rows: new Set() },
    { x: point.x, y: (hit?.local ?? rows.length) * ROW_HEIGHT + point.y }, null, canInsert);
  if (!target) return null;
  const indices = entries.flatMap((entry, index) => entry.reference ? [] : [index]);
  const visual = { ...target, gapBefore: indices[target.gapBefore] ?? entries.length, nestIn: indices[target.nestIn] ?? -1 };
  return { store, reference: null, doc: state.doc, target, visual };
}

export function partName(row: TreeRow, documents: ListDocuments): string | undefined {
  if (row.node.type.name !== nodeName("core/template-part")) return;
  const name = row.node.attrs.slug;
  return typeof name === "string" && documents.parts.has(name) ? name : undefined;
}

export function listKey(reference: string | null, key: string) {
  return reference === null ? key : JSON.stringify([reference, key]);
}

/** 只转换显示层级和索引，文档位置始终留在所属的编辑器内。 */
export function listEntries(
  store: EditorStore,
  rootRows: readonly TreeRow[],
  documents: ListDocuments | undefined,
  expandedParts: ReadonlySet<string>,
  childRows: (store: EditorStore, reference: string) => readonly TreeRow[],
): ListEntry[] {
  const entries: ListEntry[] = [];
  const indices: number[] = [];
  for (const [local, row] of rootRows.entries()) {
    const index = entries.length;
    const parent = row.parent < 0 ? -1 : indices[row.parent]!;
    indices.push(index);
    const name = documents && partName(row, documents);
    if (!documents || !name) {
      entries.push({ row: parent === row.parent ? row : { ...row, parent }, store, reference: null, local, localKey: row.key });
      continue;
    }
    const part = documents.getPart(name);
    const open = expandedParts.has(row.key);
    const children = part && open ? childRows(part, row.key) : [];
    entries.push({
      row: { ...row, parent, label: documents.parts.get(name) || row.label,
        expandable: !part || !open || children.length > 0, expanded: open },
      store, reference: null, local, localKey: row.key, name,
    });
    if (!part) continue;
    for (const [child, inner] of children.entries()) {
      entries.push({
        row: { ...inner, key: listKey(row.key, inner.key), depth: row.depth + inner.depth + 1,
          parent: inner.parent < 0 ? index : index + inner.parent + 1 },
        store: part, reference: row, local: child, localKey: inner.key,
      });
    }
  }
  return entries;
}
