/** 导航菜单的结构操作；标签仍由 ProseMirror 的富文本节点编辑。 */
import { closeHistory } from "prosemirror-history";
import { NodeSelection, TextSelection, type Command } from "prosemirror-state";
import { nodeName } from "../schema/schema";
import { newId, findById } from "../serialize/ids";
import { blockTarget } from "./blocks";
import { canInsertChildren, canRemoveBlock } from "./locks";
import { bindingsOf } from "../bindings/service";
import type { Node } from "prosemirror-model";

/** ref 包括 0 在内均代表共享菜单，不能把本地影子内容当成真实菜单编辑。 */
export function isSharedNavigation(node: Node): boolean {
  return node.type.name === nodeName("core/navigation") && node.attrs.ref != null && node.attrs.npSharedNavigationEditable !== true;
}

function editableNavigation(doc: Node, pos: number): boolean {
  const $pos = doc.resolve(pos);
  if (isSharedNavigation(doc.nodeAt(pos)!)) return false;
  for (let depth = 1; depth <= $pos.depth; depth++)
    if (isSharedNavigation($pos.node(depth))) return false;
  return true;
}

/** 链接变为子菜单时原有身份、绑定、作者属性和标签全部保留。 */
export const addNavigationSubmenu: Command = (state, dispatch) => {
  const target = blockTarget(state);
  const submenu = state.schema.nodes[nodeName("core/navigation-submenu")];
  const link = state.schema.nodes[nodeName("core/navigation-link")];
  const paragraph = state.schema.nodes[nodeName("core/paragraph")];
  if (
    !target ||
    !submenu ||
    !link ||
    !paragraph ||
    target.node.type !== link ||
    !editableNavigation(state.doc, target.pos) ||
    !canRemoveBlock(state.doc, target.pos) ||
    !canInsertChildren(
      state.doc,
      target.depth > 1 ? state.selection.$from.before(target.depth - 1) : null,
    ) ||
    !target.parent.canReplaceWith(target.index, target.index + 1, submenu)
  )
    return false;
  if (dispatch) {
    const replacement = submenu.create(target.node.attrs, [
      paragraph.create(null, target.node.content),
      link.create({ id: newId() }),
    ]);
    const tr = closeHistory(state.tr).replaceWith(target.pos, target.end, replacement);
    tr.setSelection(NodeSelection.create(tr.doc, target.pos));
    dispatch(tr.scrollIntoView());
  }
  return true;
};

/** 空菜单或子菜单末尾插入真实子链接。 */
export function addNavigationLink(id?: string): Command {
  return (state, dispatch) => {
    const target = id ? findById(state.doc, id) : blockTarget(state);
    if (
      !target ||
      !editableNavigation(state.doc, target.pos) ||
      ![nodeName("core/navigation"), nodeName("core/navigation-submenu")].includes(
        target.node.type.name,
      ) ||
      !canInsertChildren(state.doc, target.pos)
    )
      return false;
    const type = state.schema.nodes[nodeName("core/navigation-link")];
    if (!type || !target.node.canReplaceWith(target.node.childCount, target.node.childCount, type))
      return false;
    if (dispatch) {
      const at = target.pos + target.node.nodeSize - 1;
      const tr = closeHistory(state.tr).insert(at, type.create({ id: newId() }));
      tr.setSelection(TextSelection.create(tr.doc, at + 1));
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}

/** 工具栏属性链接按稳定身份更新，普通/新窗口只改变对应字段。 */
export function setNavigationLink(id: string, url: string, newTab: boolean): Command {
  return (state, dispatch) => {
    const found = findById(state.doc, id);
    if (
      !found ||
      !editableNavigation(state.doc, found.pos) ||
      ![nodeName("core/navigation-link"), nodeName("core/navigation-submenu")].includes(
        found.node.type.name,
      ) ||
      bindingsOf(found.node).url
    )
      return false;
    dispatch?.(
      closeHistory(state.tr).setNodeMarkup(found.pos, undefined, {
        ...found.node.attrs,
        url,
        opensInNewTab: newTab,
      }),
    );
    return true;
  };
}
