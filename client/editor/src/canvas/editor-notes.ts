/** 批注的区块关联与行内标记；只有作者操作才派发正文事务。 */
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { TextSelection, type Transaction } from "prosemirror-state";
import { EXTRA_ATTRS } from "../schema/schema";
import { blockRange, blockTarget, definitionOf, selectBlockAt } from "./blocks";
import { finiteBlocked } from "./finite";
import { NOTE_MARKERS_META } from "./editing-mode";
import type { AppServices } from "../app/services";
import type { EditorStore } from "../ui/store";

export const NOTE_CREATE_EVENT = "npe:create-note";
export interface NoteAnchor { blockId: string; blockPos?: number; valid?: boolean; from: number; to: number; text: string; inline: boolean }
export function noteIds(value: unknown): number[] {
  const ids = new Set<number>();
  for (const item of Array.isArray(value) ? value : [value]) {
    // 兼容原生历史数据的数字字符串；写入时统一为安全正整数。
    try { const id = Number(item); if (Number.isSafeInteger(id) && id > 0) ids.add(id); } catch { /* 无法转换的历史值不作为标识。 */ }
  }
  return [...ids];
}
function metadata(node: Node): Record<string, unknown> {
  const value: unknown = node.attrs.metadata ?? node.attrs[EXTRA_ATTRS]?.metadata;
  return value && typeof value === "object" && !Array.isArray(value) ? value as Record<string, unknown> : {};
}
export function noteBlocks(store: EditorStore, id: number): { node: Node; pos: number }[] {
  const found: { node: Node; pos: number }[] = [];
  store.state.doc.descendants((node, pos) => { if (noteIds(metadata(node).noteId).includes(id)) found.push({ node, pos }); });
  return found;
}
/** contentOnly 只限制结构；批注按内容编辑锁判断。统一 disabled/editingMode 由宿主公共接口接入。 */
export function canCreateNote(app: AppServices, state = app.store.state): boolean {
  const ui = app.ui.get();
  const { view, codec } = app.store.canvas;
  const target = blockRange(state) ? null : blockTarget(state);
  const definition = target && definitionOf(codec, target.node.type);
  return !!(app.data.type.supports.includes("editorNotes") && !app.data.region && !app.overlayRoot &&
    Number.isSafeInteger(app.post.current().id) && (app.post.current().id ?? 0) > 0 &&
    ui.mode === "visual" && !ui.distractionFree && !ui.modal && !ui.lockBlockId && !ui.renameBlockId && !ui.visibilityBlockIds &&
    !view.isDestroyed && view.editable && target && typeof target.node.attrs.id === "string" && !!target.node.attrs.id && definition && definition.name !== "core/freeform" && !finiteBlocked(state, target.pos));
}
export function requestNote(app: AppServices): void {
  if (!canCreateNote(app)) return;
  const { selection, doc } = app.store.state;
  const target = blockTarget(app.store.state)!;
  const inline = selection instanceof TextSelection && !selection.empty && selection.from > target.pos && selection.to < target.end;
  const anchor: NoteAnchor = { blockId: String(target.node.attrs.id), blockPos: target.pos, valid: true, from: selection.from, to: selection.to,
    text: inline ? doc.textBetween(selection.from, selection.to) : "", inline };
  app.store.canvas.events.dispatchEvent(new CustomEvent<NoteAnchor>(NOTE_CREATE_EVENT, { detail: anchor }));
}
export function mapNoteAnchor(anchor: NoteAnchor, tr: Transaction | undefined): void {
  if (!tr) { anchor.inline = false; anchor.valid = false; return; }
  if (!tr.docChanged) return;
  if (anchor.blockPos !== undefined) {
    let found = false;
    tr.doc.descendants((node, pos) => { if (node.attrs.id === anchor.blockId) { anchor.blockPos = pos; found = true; } });
    if (!found) anchor.valid = false;
  }
  if (!anchor.inline) return;
  const from = tr.mapping.mapResult(anchor.from, 1);
  const to = tr.mapping.mapResult(anchor.to, -1);
  anchor.from = from.pos; anchor.to = to.pos;
  if (from.deleted || to.deleted || from.pos >= to.pos || tr.doc.textBetween(from.pos, to.pos) !== anchor.text) anchor.inline = false;
}
export function attachNote(store: EditorStore, anchor: NoteAnchor, id: number): boolean {
  const { view } = store.canvas;
  if (anchor.valid === false || view.isDestroyed || !view.editable || !noteIds(id).length) return false;
  let found: { node: Node; pos: number } | undefined;
  view.state.doc.descendants((node, pos) => { if (node.attrs.id === anchor.blockId) found = { node, pos }; });
  if (!found || finiteBlocked(view.state, found.pos)) return false;
  const { node, pos } = found;
  const next = { ...metadata(node), noteId: noteIds([...noteIds(metadata(node).noteId), id]) };
  const attrs = "metadata" in (node.type.spec.attrs ?? {}) ? { ...node.attrs, metadata: next }
    : { ...node.attrs, [EXTRA_ATTRS]: { ...node.attrs[EXTRA_ATTRS], metadata: next } };
  const tr = closeHistory(view.state.tr).setNodeMarkup(pos, undefined, attrs);
  const inline = anchor.inline && anchor.from > pos && anchor.to < pos + node.nodeSize && tr.doc.textBetween(anchor.from, anchor.to) === anchor.text;
  const from = anchor.from;
  const to = anchor.to;
  if (inline) tr.addMark(from, to, view.state.schema.marks.note!.create({ id }));
  try { view.dispatch(tr); } catch { return false; }
  // filterTransaction 和追加事务可以拒绝或改写操作，结果以派发后的真实正文为准。
  if (view.isDestroyed) return false;
  const attached = noteBlocks(store, id).filter(item => item.node.attrs.id === anchor.blockId && item.node.type === node.type);
  if (attached.length !== 1) return false;
  if (!inline) return true;
  const actual = attached[0]!;
  const actualFrom = actual.pos + from - pos;
  const actualTo = actual.pos + to - pos;
  if (actualTo >= actual.pos + actual.node.nodeSize || view.state.doc.textBetween(actualFrom, actualTo) !== anchor.text) return false;
  let covered = 0;
  let marked = true;
  view.state.doc.nodesBetween(actualFrom, actualTo, (child, at) => {
    if (!child.isInline) return;
    covered += Math.min(actualTo, at + child.nodeSize) - Math.max(actualFrom, at);
    if (!child.marks.some(mark => mark.type.name === "note" && mark.attrs.id === id)) marked = false;
  });
  return marked && covered === actualTo - actualFrom;
}
export function clearNote(store: EditorStore, id: number, removeMetadata: boolean): boolean {
  const { view } = store.canvas;
  if (view.isDestroyed || !view.editable) return false;
  const tr = closeHistory(view.state.tr).setMeta(NOTE_MARKERS_META, true);
  view.state.doc.descendants((node, pos) => {
    if (node.isBlock) {
      const inside = view.state.doc.resolve(pos + 1);
      for (let depth = inside.depth; depth > 0; depth--) if (inside.node(depth).attrs.lock?.editing === true) return false;
    }
    if (removeMetadata && noteIds(metadata(node).noteId).includes(id)) {
      const next = { ...metadata(node) };
      const remaining = noteIds(next.noteId).filter(value => value !== id);
      if (remaining.length) next.noteId = remaining; else delete next.noteId;
      const attrs = "metadata" in (node.type.spec.attrs ?? {}) ? { ...node.attrs, metadata: next }
        : { ...node.attrs, [EXTRA_ATTRS]: { ...node.attrs[EXTRA_ATTRS], metadata: next } };
      tr.setNodeMarkup(pos, undefined, attrs);
    }
    for (const mark of node.marks) if (mark.type.name === "note" && mark.attrs.id === id) tr.removeMark(pos, pos + node.nodeSize, mark);
    return true;
  });
  if (tr.docChanged) { try { view.dispatch(tr); } catch { return false; } }
  if (view.isDestroyed) return false;
  let cleared = true;
  view.state.doc.descendants(node => {
    if ((removeMetadata && noteIds(metadata(node).noteId).includes(id)) ||
      node.marks.some(mark => mark.type.name === "note" && mark.attrs.id === id)) cleared = false;
  });
  return cleared;
}
export function jumpToNote(store: EditorStore, id: number): void {
  const target = noteBlocks(store, id)[0];
  const { view } = store.canvas;
  if (!target || view.isDestroyed) return;
  selectBlockAt(target.pos)(view.state, view.dispatch, view); view.focus();
  const element = view.nodeDOM(target.pos);
  if (element instanceof HTMLElement) element.scrollIntoView?.({ block: "center", behavior: "smooth" });
}
