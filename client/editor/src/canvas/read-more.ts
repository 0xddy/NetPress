/** 阅读更多沿用原生 RichText 的换行和末尾插段落语义。 */
import { closeHistory } from "prosemirror-history";
import { Fragment, Slice, type Node } from "prosemirror-model";
import { NodeSelection, Plugin, TextSelection } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { boundContent } from "../bindings/service";
import { nodeName } from "../schema/schema";
import type { Codec } from "../serialize/json";
import { canInsertAt, definitionOf } from "./blocks";
import "../inspector/ReadMorePanel.css";

const name = nodeName("core/read-more");

export function readMorePlugin(codec: Codec): Plugin {
  const bound = (node: Node) => {
    const definition = definitionOf(codec, node.type);
    return !!definition && boundContent(node, definition);
  };
  const active = (view: EditorView) => {
    const { selection } = view.state;
    return selection instanceof TextSelection &&
      selection.$from.sameParent(selection.$to) &&
      selection.$from.parent.type.name === name
      ? selection.$from.parent
      : null;
  };
  return new Plugin({
    props: {
      handleKeyDown(view, event) {
        const { state } = view;
        const { selection } = state;
        // 整块删除仍交回区块选区通路；只接管正文里的边界键。
        if (selection instanceof NodeSelection && selection.node.type.name === name)
          return event.key === "Enter" && (!view.editable || bound(selection.node));
        const node = active(view);
        if (!node) return false;
        if (event.key === "Enter" && (event.ctrlKey || event.metaKey || event.altKey)) return false;
        if (!["Enter", "Backspace", "Delete"].includes(event.key)) return false;
        if (view.composing || event.isComposing || event.keyCode === 229) return true;
        if (!view.editable || bound(node)) return true;
        const { $from } = selection;
        if (event.key === "Enter") {
          const paragraph = state.schema.nodes[nodeName("core/paragraph")];
          if (!event.shiftKey && selection.empty && $from.parentOffset === node.content.size) {
            const after = $from.after();
            if (!paragraph || !canInsertAt(state.doc, after, paragraph)) return true;
            const tr = closeHistory(state.tr).insert(after, paragraph.createAndFill()!);
            tr.setSelection(TextSelection.create(tr.doc, after + 1));
            view.dispatch(tr.scrollIntoView());
            view.dispatch(closeHistory(view.state.tr));
          } else {
            const br = state.schema.nodes.hard_break;
            if (br) view.dispatch(state.tr.replaceSelectionWith(br.create()).scrollIntoView());
          }
          return true;
        }
        return (
          selection.empty &&
          $from.parentOffset === (event.key === "Backspace" ? 0 : node.content.size)
        );
      },
      handlePaste(view, _event, slice) {
        const selection = view.state.selection;
        if (
          selection instanceof NodeSelection &&
          selection.node.type.name === name &&
          (!view.editable || bound(selection.node))
        )
          return true;
        const node = active(view);
        if (!node) return false;
        if (!view.editable || bound(node) || view.composing) return true;
        let interactive = false;
        const clean = (fragment: Fragment): Fragment => {
          const nodes: Node[] = [];
          fragment.forEach((child) => {
            if (child.type.name === "footnote") {
              interactive = true;
              return;
            }
            const marks = child.marks.filter((mark) => mark.type.name !== "link");
            if (marks.length !== child.marks.length) interactive = true;
            nodes.push(child.copy(clean(child.content)).mark(marks));
          });
          return Fragment.fromArray(nodes);
        };
        const content = clean(slice.content);
        if (!interactive) return false;
        view.dispatch(
          view.state.tr
            .replaceSelection(new Slice(content, slice.openStart, slice.openEnd))
            .setMeta("paste", true)
            .setMeta("uiEvent", "paste")
            .scrollIntoView(),
        );
        return true;
      },
    },
  });
}
