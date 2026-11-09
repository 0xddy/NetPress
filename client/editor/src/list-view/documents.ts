import { nodeName } from "../schema/schema";
import type { EditorStore } from "../ui/store";
import type { TreeRow } from "./tree";
import type { Node } from "prosemirror-model";
import { acceptsTransfer, dropTarget, insertPos, transferableBlocks, type DragSource, type DropTarget, type DropPoint, ROW_HEIGHT, INDENT } from "./drag";

/** 部件的文档可共享，树里的引用实例各自维护展开和焦点。 */
export interface ListDocuments {
  readonly root: EditorStore;
  readonly active: string | null;
  readonly parts: ReadonlyMap<string, string>;
  readonly getPart: (name: string) => EditorStore | undefined;
  readonly loadPart: (name: string) => void;
  readonly activate: (reference: TreeRow | null) => boolean;
  readonly focusCanvas: (store: EditorStore) => void;
  readonly transfer: (name: string, reference: number, source: DragSource, doc: Node, drop: DropTarget) => boolean;
}

export interface ListEntry {
  readonly row: TreeRow;
  readonly store: EditorStore;
  readonly reference: TreeRow | null;
  readonly local: number;
  readonly localKey: string;
  readonly name?: string;
}

export interface PartDrop {
  readonly name: string;
  readonly reference: TreeRow;
  readonly doc: Node;
  readonly target: DropTarget;
  readonly visual: DropTarget;
}

/** 显示坐标只用于预览，提交使用部件文档中的坐标。 */
export function partDropTarget(
  documents: ListDocuments, entries: readonly ListEntry[], hit: ListEntry,
  source: DragSource, point: DropPoint,
): PartDrop | null {
  const reference = hit.reference ?? hit.row;
  const name = partName(reference, documents);
  if (!name) return null;
  const store = documents.getPart(name);
  if (!store) {
    documents.loadPart(name);
    return null;
  }
  const { state } = store;
  const content = transferableBlocks(documents.root.state, state, source);
  if (!content) return null;
  const canInsert = (parentPos: number | null, index: number) => acceptsTransfer(state, content, parentPos, index);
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
  return { name, reference, doc: state.doc, target, visual };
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
