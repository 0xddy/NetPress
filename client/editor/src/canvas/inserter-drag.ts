import { Fragment, Slice } from "prosemirror-model";
import type { EditorView } from "prosemirror-view";
import type { BlockDefinition } from "../schema/definitions";
import type { Codec } from "../serialize/json";
import { createBlockNode } from "./blocks";

/** 插入器产生新区块，拖到画布时始终复制，不删除当前选区。 */
export const INSERTER_DRAG = "application/x-netpress-inserter";

export function startInserterDrag(
  view: EditorView,
  codec: Codec,
  definition: BlockDefinition,
  attributes: Readonly<Record<string, unknown>> | undefined,
  event: DragEvent,
): boolean {
  const node = createBlockNode(codec, definition, attributes);
  if (!node || !event.dataTransfer) return false;
  const slice = new Slice(Fragment.from(node), 0, 0);
  const serialized = view.serializeForClipboard(slice);
  event.dataTransfer.setData(INSERTER_DRAG, "1");
  event.dataTransfer.setData("text/html", serialized.dom.innerHTML);
  event.dataTransfer.setData("text/plain", serialized.text);
  event.dataTransfer.effectAllowed = "copy";
  view.dragging = { slice, move: false };
  return true;
}

/** 文档内拖动沿用 ProseMirror 的复制修饰键，插入器拖动一律复制。 */
export function dragCopies(event: DragEvent): boolean {
  return (
    Boolean(event.dataTransfer?.types.includes(INSERTER_DRAG)) ||
    (/Mac|iP(hone|ad|od)/.test(navigator.platform) ? event.altKey : event.ctrlKey)
  );
}
