import { nodeName } from "../schema/schema";
import type { EditorStore } from "../ui/store";
import type { TreeRow } from "./tree";

/** 部件的文档可共享，树里的引用实例各自维护展开和焦点。 */
export interface ListDocuments {
  readonly root: EditorStore;
  readonly active: string | null;
  readonly parts: ReadonlyMap<string, string>;
  readonly getPart: (name: string) => EditorStore | undefined;
  readonly loadPart: (name: string) => void;
  readonly activate: (reference: TreeRow | null) => boolean;
  readonly focusCanvas: (store: EditorStore) => void;
}

export interface ListEntry {
  readonly row: TreeRow;
  readonly store: EditorStore;
  readonly reference: TreeRow | null;
  readonly local: number;
  readonly localKey: string;
  readonly name?: string;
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
