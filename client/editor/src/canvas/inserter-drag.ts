import { Fragment, Slice, type Node } from "prosemirror-model";
import type { EditorView } from "prosemirror-view";
import type { BlockDefinition } from "../schema/definitions";
import type { Codec } from "../serialize/json";
import { createBlockNode } from "./blocks";
import { findById, newId } from "../serialize/ids";

/** 插入器产生新区块，拖到画布时始终复制，不删除当前选区。 */
export const INSERTER_DRAG = "application/x-netpress-inserter";

export function startInserterDrag(
  view: EditorView,
  codec: Codec,
  definition: BlockDefinition,
  attributes: Readonly<Record<string, unknown>> | undefined,
  event: DragEvent,
  onInserted?: () => void,
): boolean {
  const node = createBlockNode(codec, definition, attributes, true);
  return node ? startInserterNodesDrag(view, [node], event, onInserted) : false;
}

/** 给区块和样板共用画布的复制落点、结构校验与撤销。 */
export function startInserterNodesDrag(
  view: EditorView,
  nodes: readonly Node[],
  event: DragEvent,
  onInserted?: () => void,
): boolean {
  if (!view.editable || !nodes.length || !event.dataTransfer) return false;
  const prepared = nodes.map((node) =>
    node.attrs.id ? node : node.type.create({ ...node.attrs, id: newId() }, node.content, node.marks),
  );
  const slice = new Slice(Fragment.fromArray(prepared), 0, 0);
  const serialized = view.serializeForClipboard(slice);
  event.dataTransfer.setData(INSERTER_DRAG, "1");
  event.dataTransfer.setData("text/html", serialized.dom.innerHTML);
  event.dataTransfer.setData("text/plain", serialized.text);
  event.dataTransfer.effectAllowed = "copy";
  view.dragging = { slice, move: false };
  const id = String(prepared[0]!.attrs.id);
  const source = event.currentTarget ?? event.target;
  source?.addEventListener("dragend", () => {
    if (!view.isDestroyed && findById(view.state.doc, id)) onInserted?.();
  }, { once: true });
  return true;
}

/** 文档内拖动沿用 ProseMirror 的复制修饰键，插入器拖动一律复制。 */
export function dragCopies(event: DragEvent): boolean {
  return (
    Boolean(event.dataTransfer?.types.includes(INSERTER_DRAG)) ||
    (/Mac|iP(hone|ad|od)/.test(navigator.platform) ? event.altKey : event.ctrlKey)
  );
}
