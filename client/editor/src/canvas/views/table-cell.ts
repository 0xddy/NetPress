import { DOMSerializer } from "prosemirror-model";
import type { Decoration, NodeViewConstructor } from "prosemirror-view";

const isHeader = (decorations: readonly Decoration[]) =>
  decorations.some(decoration => decoration.spec.tableSection === "head");

/** 保留单一表格格网，表头使用原生 th 元素表达。 */
export const tableCellView: NodeViewConstructor = (node, view, _getPos, decorations) => {
  const owner = view.dom.ownerDocument;
  const { dom } = DOMSerializer.renderSpec(owner, node.type.spec.toDOM!(node));
  const header = isHeader(decorations);
  if (!header) return {
    dom, contentDOM: dom as HTMLElement,
    update: (next, current) => next.sameMarkup(node) && !isHeader(current),
  };
  const th = owner.createElement("th");
  for (const attr of (dom as HTMLElement).attributes) th.setAttribute(attr.name, attr.value);
  return {
    dom: th, contentDOM: th,
    update: (next, current) => next.sameMarkup(node) && isHeader(current),
  };
};
