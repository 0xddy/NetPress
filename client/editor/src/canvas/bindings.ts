/** 绑定内容是只读显示；区块本身仍可选中、移动、删除或解除绑定。 */
import { NodeSelection, Plugin, TextSelection } from "prosemirror-state";
import { boundContent } from "../bindings/service";
import type { Codec } from "../serialize/json";
import { blockTarget, definitionOf } from "./blocks";

export function bindingsPlugin(codec: Codec): Plugin {
  return new Plugin({
    appendTransaction(_transactions, _before, state) {
      if (!(state.selection instanceof TextSelection) || !state.selection.empty) return null;
      const target = blockTarget(state);
      const definition = target && definitionOf(codec, target.node.type);
      return target && definition && boundContent(target.node, definition)
        ? state.tr.setSelection(NodeSelection.create(state.doc, target.pos))
        : null;
    },
    props: {
      handleTextInput(view) {
        const target = blockTarget(view.state);
        const definition = target && definitionOf(codec, target.node.type);
        return !!target && !!definition && boundContent(target.node, definition);
      },
    },
    filterTransaction(tr, state) {
      if (!tr.docChanged) return true;
      let allowed = true;
      state.doc.descendants((node, pos) => {
        if (!allowed) return false;
        const definition = definitionOf(codec, node.type);
        if (!definition || !boundContent(node, definition)) return true;
        const next = tr.doc.nodeAt(tr.mapping.map(pos, 1));
        if (
          next?.type === node.type &&
          next.attrs.id === node.attrs.id &&
          boundContent(next, definition) &&
          !next.content.eq(node.content)
        )
          allowed = false;
        return false;
      });
      return allowed;
    },
  });
}
