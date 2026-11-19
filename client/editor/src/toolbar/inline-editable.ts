/** 行内对象共享正文/出处的编辑权限，不让独立视图绕过工作区只读或内容绑定。 */
import type { EditorView } from "prosemirror-view";
import { bindingsOf } from "../bindings/service";
import type { EditorStore } from "../ui/store";

export function inlineObjectEditable(
  store: EditorStore,
  view: EditorView,
  nodeName: string,
): boolean {
  if (
    view.isDestroyed ||
    store.canvas.view.isDestroyed ||
    !view.editable ||
    !store.canvas.view.editable ||
    !view.state.selection.$from.parent.inlineContent ||
    !view.state.schema.nodes[nodeName]
  )
    return false;
  const position = view.state.selection.$from;
  for (let depth = position.depth; depth >= 0; depth--) {
    const bindings = bindingsOf(position.node(depth));
    if (bindings.text || bindings.html) return false;
  }
  if (view !== store.canvas.view) {
    const outer = store.canvas.view.state.selection.$from;
    for (let depth = outer.depth; depth >= 0; depth--)
      if (bindingsOf(outer.node(depth)).citation) return false;
  }
  return true;
}
