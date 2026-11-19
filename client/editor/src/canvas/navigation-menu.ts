/** 导航菜单的结构操作；标签仍由 ProseMirror 的富文本节点编辑。 */
import { closeHistory } from "prosemirror-history";
import { NodeSelection, TextSelection, type Command } from "prosemirror-state";
import { EXTRA_ATTRS, nodeName } from "../schema/schema";
import { newId, findById } from "../serialize/ids";
import { blockTarget, type BlockSpan } from "./blocks";
import { canInsertChildren, canRemoveBlock } from "./locks";
import { bindingsOf } from "../bindings/service";
import { Fragment, type Node } from "prosemirror-model";
import { editingDocument, type EditingContext } from "./editing-mode";
import { canAddNavigationSubmenuAt } from "./navigation-depth";
import type { SearchHit } from "../content-search";
import { normalizeHref } from "./marks";

/** ref 包括 0 在内均代表共享菜单，不能把本地影子内容当成真实菜单编辑。 */
export function isSharedNavigation(node: Node): boolean {
  return node.type.name === nodeName("core/navigation") && node.attrs.ref != null && node.attrs.npSharedNavigationEditable !== true;
}

/** 旧版菜单的布尔属性优先，新控件直接写入完整的展示模式。 */
export function navigationSubmenuVisibility(attrs: Readonly<Record<string, unknown>>) {
  if (typeof attrs.openSubmenusOnClick === "boolean") return attrs.openSubmenusOnClick ? "click" : "hover";
  return attrs.submenuVisibility === "click" || attrs.submenuVisibility === "always" ? attrs.submenuVisibility : "hover";
}

function editableNavigation(doc: Node, pos: number): boolean {
  const $pos = doc.resolve(pos);
  if (isSharedNavigation(doc.nodeAt(pos)!)) return false;
  for (let depth = 1; depth <= $pos.depth; depth++)
    if (isSharedNavigation($pos.node(depth))) return false;
  return true;
}

/** 链接变为子菜单时原有身份、绑定、作者属性和标签全部保留。 */
export function navigationSubmenuWithChildren(context: EditingContext, span: BlockSpan, children: Fragment): Node | null {
  const doc = editingDocument(context);
  const original = doc.nodeAt(span.from);
  const { schema } = doc.type;
  const submenu = schema.nodes[nodeName("core/navigation-submenu")];
  const paragraph = schema.nodes[nodeName("core/paragraph")];
  const $from = doc.resolve(span.from);
  if (
    span.count !== 1 ||
    original?.type.name !== nodeName("core/navigation-link") ||
    !submenu ||
    !paragraph ||
    !editableNavigation(doc, span.from) ||
    !canRemoveBlock(context, span.from) ||
    !canInsertChildren(
      context,
      $from.depth > 0 ? $from.before() : null,
      [submenu],
    ) ||
    !span.parent.canReplaceWith(span.index, span.index + 1, submenu)
  )
    return null;
  const content = Fragment.from(paragraph.create(null, original.content)).append(children);
  return submenu.validContent(content) ? submenu.create(original.attrs, content) : null;
}

export const addNavigationSubmenu: Command = (state, dispatch) => {
  const target = blockTarget(state);
  const link = state.schema.nodes[nodeName("core/navigation-link")];
  if (!target || !link || !canAddNavigationSubmenuAt(state.doc, target.pos)) return false;
  const replacement = navigationSubmenuWithChildren(state,
    { from: target.pos, to: target.end, parent: target.parent, index: target.index, count: 1 },
    Fragment.from(link.create(dispatch ? { id: newId() } : null)));
  if (!replacement) return false;
  if (dispatch) {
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
      !canInsertChildren(state, target.pos)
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

export function navigationTarget(hit?: SearchHit) {
  const id = hit?.id;
  return hit?.type && typeof id === "number" && Number.isSafeInteger(id) && id > 0
    ? { kind: "post-type", targetId: id, entityType: hit.type }
    : { kind: "custom", targetId: null, entityType: null };
}

/** 更改或移除目的地时同时清除旧目标，保留其它导入声明。 */
export function navigationLinkPatch(node: Node, url: string, hit?: SearchHit) {
  const target = navigationTarget(hit);
  const extras = node.attrs[EXTRA_ATTRS];
  const declarations = extras?.wpBindingDeclarations;
  const binding = declarations?.url;
  if (target.kind === "custom" && binding?.args?.field === "link" &&
    (binding.source === "core/post-data" || binding.source === "core/term-data")) {
    const remaining = { ...declarations };
    delete remaining.url;
    const attrs = { ...extras };
    if (Object.keys(remaining).length) attrs.wpBindingDeclarations = remaining;
    else delete attrs.wpBindingDeclarations;
    return { ...target, url, [EXTRA_ATTRS]: attrs };
  }
  return { ...target, url };
}

/** 工具栏属性链接按稳定区块身份更新。 */
export function setNavigationLink(id: string, url: string, newTab: boolean, hit?: SearchHit): Command {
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
    if (dispatch) {
      const current = found.node.attrs.url;
      const preserveTarget = !hit && url !== "" && typeof current === "string" && normalizeHref(current) === url;
      const patch = preserveTarget ? { url } : navigationLinkPatch(found.node, url, hit);
      dispatch(closeHistory(state.tr).setNodeMarkup(found.pos, undefined, {
        ...found.node.attrs, ...patch, opensInNewTab: newTab,
      }));
    }
    return true;
  };
}
