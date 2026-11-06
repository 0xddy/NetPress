import type { Selection } from "prosemirror-state";
import type { Node } from "prosemirror-model";
import type { BlockDefinition } from "../schema/definitions";
/** 绑定内容是只读显示；区块本身仍可选中、移动、删除或解除绑定。 */
import { NodeSelection, Plugin, TextSelection } from "prosemirror-state";
import { boundContent } from "../bindings/service";
import type { Codec } from "../serialize/json";
import { blockTarget, definitionOf } from "./blocks";

/** details 的摘要绑定只覆盖首个辅助节点，正文始终独立编辑。 */
function boundAt(node: Node, definition: BlockDefinition, selection: Selection, pos: number): boolean {
  return boundContent(node, definition) && (definition.name !== "core/details" || selection instanceof NodeSelection || selection.from < pos + 1 + (node.firstChild?.nodeSize ?? 0));
}
export function bindingsPlugin(codec: Codec): Plugin {
  return new Plugin({
    appendTransaction(_transactions, _before, state) {
      if (!(state.selection instanceof TextSelection) || !state.selection.empty) return null;
      const target = blockTarget(state);
      const definition = target && definitionOf(codec, target.node.type);
      return target && definition && boundAt(target.node, definition, state.selection, target.pos)
        ? state.tr.setSelection(NodeSelection.create(state.doc, target.pos))
        : null;
    },
    props: {
      handleDOMEvents: {
        mousedown(view, event) {
          if (
            event.button !== 0 ||
            event.shiftKey ||
            event.ctrlKey ||
            event.metaKey ||
            event.altKey ||
            (event.target instanceof Element && event.target.closest("[data-np-bound-field]"))
          )
            return false;
          const current = blockTarget(view.state);
          const selected = current && definitionOf(codec, current.node.type);
          if (!selected || !boundAt(current!.node, selected, view.state.selection, current!.pos)) return false;
          const hit = view.posAtCoords({ left: event.clientX, top: event.clientY });
          if (!hit || !view.state.doc.resolve(hit.pos).parent.inlineContent) return false;
          const next = TextSelection.create(view.state.doc, hit.pos);
          const target = blockTarget({ doc: view.state.doc, selection: next });
          const definition = target && definitionOf(codec, target.node.type);
          if (!definition || boundAt(target!.node, definition, next, target!.pos)) return false;
          // 离开嵌套的字段编辑器时，Chrome 的 DOM 光标先移动、selectionchange 后到。
          // 在原生点击/拖选前同步 PM，避免首键仍按旧绑定整块选区被拦截。
          view.dispatch(view.state.tr.setSelection(next).setMeta("pointer", true));
          return false;
        },
        beforeinput(view, event) {
          const selection = view.state.selection;
          if (!(selection instanceof NodeSelection) || !event.inputType?.startsWith("insert"))
            return false;
          if (event.target instanceof Element && event.target.closest("[data-np-bound-field]"))
            return false;
          const definition = definitionOf(codec, selection.node.type);
          if (!definition || !boundContent(selection.node, definition)) return false;
          // 浏览器不得用键入的文字覆盖整个绑定节点；删除、移动仍走正常区块命令。
          event.preventDefault();
          return true;
        },
      },
      handleTextInput(view) {
        const target = blockTarget(view.state);
        const definition = target && definitionOf(codec, target.node.type);
        return !!target && !!definition && boundAt(target.node, definition, view.state.selection, target.pos);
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
          !(["core/list-item", "core/details"].includes(definition.name)
            ? next.firstChild?.content.eq(node.firstChild!.content)
            : next.content.eq(node.content))
        )
          allowed = false;
        // 列表项只绑定首段的文字，内层列表独立编辑并继续执行各自的绑定检查。
        return ["core/list-item", "core/details"].includes(definition.name);
      });
      return allowed;
    },
  });
}
