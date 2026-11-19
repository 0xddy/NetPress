/** 预格式、诗歌和代码共享保留字面空白的编辑操作。 */
import { closeHistory } from "prosemirror-history";
import { Fragment, type Node } from "prosemirror-model";
import { NodeSelection, Plugin, TextSelection } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { boundContent } from "../bindings/service";
import { nodeName } from "../schema/schema";
import type { Codec } from "../serialize/json";
import { canInsertAt, definitionOf } from "./blocks";
import { canRemoveBlock } from "./locks";
import "./preformatted.css";

const types = new Set([nodeName("core/preformatted"), nodeName("core/verse"), nodeName("core/code")]);

/** 只接管同一编辑正文内的选区，不跨区块猜测合并语义。 */
function active(view: EditorView): Node | null {
  const selection = view.state.selection;
  return selection instanceof TextSelection &&
    selection.$from.sameParent(selection.$to) &&
    types.has(selection.$from.parent.type.name)
    ? selection.$from.parent
    : null;
}

export function preformattedPlugin(codec: Codec): Plugin {
  const bound = (node: Node) => {
    const definition = definitionOf(codec, node.type);
    return !!definition && boundContent(node, definition);
  };
  const selectedBound = (view: EditorView) => {
    const selection = view.state.selection;
    return (
      selection instanceof NodeSelection &&
      types.has(selection.node.type.name) &&
      bound(selection.node)
    );
  };
  const paste = (view: EditorView, event: ClipboardEvent): boolean => {
    if (selectedBound(view)) return true;
    const node = active(view);
    if (!node) return false;
    if (!view.editable || bound(node) || view.composing) return true;
    if (!event.clipboardData) return false;
    const text = event.clipboardData.getData("text/plain").replace(/\r\n?/g, "\n");
    if (text)
      view.dispatch(
        view.state.tr
          .insertText(text)
          .setMeta("paste", true)
          .setMeta("uiEvent", "paste")
          .scrollIntoView(),
      );
    return true;
  };
  return new Plugin({
    props: {
      handleKeyDown(view, event) {
        if (selectedBound(view) && event.key === "Enter") return true;
        const node = active(view);
        if (!node) return false;
        if (event.metaKey || event.ctrlKey || event.altKey) return false;
        if (!["Enter", "Backspace", "Delete"].includes(event.key)) return false;
        // 消费组合键事件，避免后续通用 Enter 把输入法候选确认误作分块。
        if (view.composing || event.isComposing || event.keyCode === 229) return true;
        if (!view.editable || bound(node)) return true;
        const { state } = view;
        const { selection } = state;
        const { $from } = selection;
        if (event.key === "Enter") {
          const paragraph = state.schema.nodes[nodeName("core/paragraph")];
          const end = $from.end();
          if (
            !event.shiftKey &&
            selection.empty &&
            selection.from === end &&
            node.textBetween(
              node.content.size - Math.min(2, node.content.size),
              node.content.size,
              "",
              (leaf) => (leaf.type.name === "hard_break" ? "\n" : "\ufffc"),
            ) === "\n\n" &&
            paragraph &&
            canInsertAt(state, $from.after(), paragraph)
          ) {
            const tr = closeHistory(state.tr).delete(end - 2, end);
            const after = tr.mapping.map($from.after());
            tr.insert(after, paragraph.createAndFill()!);
            tr.setSelection(TextSelection.create(tr.doc, after + 1));
            view.dispatch(tr.scrollIntoView());
          } else {
            view.dispatch(state.tr.insertText("\n").scrollIntoView());
          }
          return true;
        }
        if (!selection.empty || event.shiftKey) return false;
        const backwards = event.key === "Backspace";
        if ($from.parentOffset !== (backwards ? 0 : node.content.size)) return false;
        const pos = $from.before();
        const $pos = state.doc.resolve(pos);
        const index = $pos.index();
        const neighborIndex = index + (backwards ? -1 : 1);
        if (neighborIndex < 0 || neighborIndex >= $pos.parent.childCount) return false;
        const neighbor = $pos.parent.child(neighborIndex);
        if (neighbor.type !== node.type) return false;
        const left = backwards ? neighbor : node;
        const right = backwards ? node : neighbor;
        const start = backwards ? pos - neighbor.nodeSize : pos;
        const rightPos = start + left.nodeSize;
        if (
          bound(neighbor) ||
          !canRemoveBlock(state, start) ||
          !canRemoveBlock(state, rightPos)
        )
          return true;
        const merged = left.copy(
          left.content.addToEnd(state.schema.text("\n\n")).append(right.content),
        );
        if (
          !$pos.parent.canReplace(
            backwards ? index - 1 : index,
            backwards ? index + 1 : index + 2,
            Fragment.from(merged),
          )
        )
          return true;
        const tr = closeHistory(state.tr).replaceWith(start, rightPos + right.nodeSize, merged);
        tr.setSelection(TextSelection.create(tr.doc, start + 1 + left.content.size + 2));
        view.dispatch(tr.scrollIntoView());
        return true;
      },
      handleDOMEvents: {
        paste(view, event) {
          if (!paste(view, event)) return false;
          event.preventDefault();
          return true;
        },
      },
      handlePaste: paste,
    },
  });
}
