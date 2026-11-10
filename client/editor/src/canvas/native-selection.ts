import { AllSelection, NodeSelection, TextSelection } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";

/** 把浏览器已移动、尚未交付 selectionchange 的文字选区交给当前画布。 */
export function syncNativeTextSelection(view: EditorView): void {
  const current = view.state.selection;
  if (!view.editable || view.composing || !view.hasFocus() ||
    !(current instanceof TextSelection || current instanceof AllSelection || current instanceof NodeSelection)) return;

  const selection = view.dom.ownerDocument.getSelection();
  if (!selection?.rangeCount || !selection.anchorNode || !selection.focusNode) return;
  // 真正的节点选区不能被重解释。点击文字时原生光标可能比 ProseMirror 的节点选区先更新。
  if (current instanceof NodeSelection && (!selection.isCollapsed || selection.anchorNode.nodeType !== 3)) return;
  const belongs = (node: Node) => view.dom.contains(node) &&
    (node.nodeType === 1 ? (node as Element) : node.parentElement)?.closest(".ProseMirror") === view.dom;
  if (!belongs(selection.anchorNode) || !belongs(selection.focusNode)) return;

  let anchor, head;
  try {
    anchor = view.state.doc.resolve(view.posAtDOM(selection.anchorNode, selection.anchorOffset, 1));
    head = view.state.doc.resolve(view.posAtDOM(selection.focusNode, selection.focusOffset, 1));
  } catch {
    // 浏览器重排节点时交回正常的 selectionchange 处理。
    return;
  }
  if (!anchor.parent.inlineContent || !head.parent.inlineContent) return;
  const next = view.someProp("createSelectionBetween", create => create(view, anchor, head)) ??
    TextSelection.between(anchor, head);
  if (!next.eq(current)) view.dispatch(view.state.tr.setSelection(next).setMeta("addToHistory", false));
}
