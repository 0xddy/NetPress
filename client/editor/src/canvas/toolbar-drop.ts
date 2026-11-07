import { __ } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import { Slice } from "prosemirror-model";
import { Plugin, type EditorState } from "prosemirror-state";
import { ReplaceStep } from "prosemirror-transform";
import type { EditorView } from "prosemirror-view";
import { SiblingSelection } from "./block-selection";
import { blockMarksKey, markDragging } from "./decorations";
import { dragCopies } from "./inserter-drag";
import { canChangeBlocks } from "./locks";

function moveTransaction(state: EditorState, from: number, to: number, at: number, slice: Slice) {
  if (
    (at >= from && at <= to) ||
    !state.doc.slice(from, to).eq(slice) ||
    !canChangeBlocks(state, from, to, "move")
  )
    return null;

  // 精确移动整块，保留原有 ID，也让锁校验区分被搬动和原地保留的兄弟。
  const tr = closeHistory(state.tr);
  if (tr.maybeStep(new ReplaceStep(from, to, Slice.empty)).failed) return null;
  const destination = tr.mapping.map(at);
  if (tr.maybeStep(new ReplaceStep(destination, destination, slice)).failed) return null;
  return tr
    .setSelection(
      SiblingSelection.fromJSON(tr.doc, {
        anchor: destination,
        head: destination + slice.size,
      }),
    )
    .setMeta("uiEvent", "drop")
    .setMeta(blockMarksKey, { dragging: null });
}

/** 从实际命中的区块取上下边界，避免用文字光标位置推断兄弟顺序。 */
function siblingEdge(view: EditorView, event: DragEvent) {
  const span = blockMarksKey.getState(view.state)?.dragging;
  const slice = view.dragging?.slice;
  const transfer = event.dataTransfer;
  const target = event.target;
  if (
    !view.editable ||
    !span ||
    !slice ||
    slice.openStart ||
    slice.openEnd ||
    !transfer ||
    transfer.files.length ||
    dragCopies(event) ||
    !(target instanceof Element) ||
    !view.dom.contains(target)
  )
    return null;

  for (let i = 0; i < slice.content.childCount; i++) {
    if (!slice.content.child(i).isTextblock) return null;
  }

  const { doc } = view.state;
  const source = doc.resolve(span.from);
  const hit = doc.resolve(view.posAtDOM(target, 0));
  const depth = source.depth;
  if (hit.depth < depth || hit.start(depth) !== source.start()) return null;
  const pos = hit.posAtIndex(hit.index(depth), depth);
  const node = doc.nodeAt(pos);
  const element = view.nodeDOM(pos);
  if (!node?.isTextblock || !(element instanceof HTMLElement) || !element.contains(target))
    return null;

  const rect = element.getBoundingClientRect();
  const before = event.clientY < rect.top + rect.height / 2;
  const at = before ? pos : pos + node.nodeSize;
  return { rect, before, transfer, tr: moveTransaction(view.state, span.from, span.to, at, slice) };
}

/** 只接管工具栏发起的同父级文本块移动。 */
export function toolbarDropPlugin(announce: (text: string) => void): Plugin {
  const markers = new WeakMap<EditorView, HTMLElement>();
  const clear = (view: EditorView) => {
    markers.get(view)?.remove();
    markers.delete(view);
    delete view.dom.dataset.npeToolbarDrop;
  };

  return new Plugin({
    props: {
      handleDOMEvents: {
        dragover(view, event) {
          const edge = siblingEdge(view, event);
          if (!edge) {
            clear(view);
            return false;
          }

          event.preventDefault();
          edge.transfer.dropEffect = edge.tr ? "move" : "none";
          view.dom.dataset.npeToolbarDrop = "";
          const host = view.dom.offsetParent;
          if (!edge.tr || !(host instanceof HTMLElement)) {
            markers.get(view)?.remove();
            markers.delete(view);
            return true;
          }

          let marker = markers.get(view);
          if (!marker) {
            const doc = view.dom.ownerDocument;
            marker = doc.createElement("div");
            marker.className = "npe-toolbar-drop-marker";
            marker.setAttribute("aria-hidden", "true");
            host.append(marker);
            markers.set(view, marker);
          }
          const { rect, before } = edge;
          const bounds = host.getBoundingClientRect();
          const scaleX = bounds.width / host.offsetWidth || 1;
          const scaleY = bounds.height / host.offsetHeight || 1;
          marker.style.left = `${(rect.left - bounds.left) / scaleX - host.clientLeft + host.scrollLeft}px`;
          marker.style.top = `${((before ? rect.top : rect.bottom) - bounds.top) / scaleY - host.clientTop + host.scrollTop}px`;
          marker.style.width = `${rect.width / scaleX}px`;
          return true;
        },
        dragleave(view, event) {
          if (!(event.relatedTarget instanceof Node) || !view.dom.contains(event.relatedTarget))
            clear(view);
          return false;
        },
        drop(view, event) {
          const edge = siblingEdge(view, event);
          clear(view);
          if (!edge) return false;

          event.preventDefault();
          view.dragging = null;
          if (edge.tr) {
            const doc = view.state.doc;
            view.focus();
            view.dispatch(edge.tr);
            if (view.state.doc !== doc) {
              view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
              announce(__("Create.Moved"));
              return true;
            }
          }
          markDragging(view, null);
          return true;
        },
      },
    },
    view(view) {
      const doc = view.dom.ownerDocument;
      const end = () => clear(view);
      // 把手在正文 DOM 外，取消拖动时也要清除落点线。
      doc.addEventListener("dragend", end, true);
      return {
        update(view) {
          if (
            view.dom.hasAttribute("data-npe-toolbar-drop") &&
            !blockMarksKey.getState(view.state)?.dragging
          )
            clear(view);
        },
        destroy() {
          doc.removeEventListener("dragend", end, true);
          end();
        },
      };
    },
  });
}
