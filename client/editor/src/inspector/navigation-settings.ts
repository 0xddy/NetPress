/** 导航侧栏只编辑当前区块；标签写回画布内容，子菜单的后续子区块原样保留。 */
import type { Command } from "prosemirror-state";
import { NodeSelection } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockMarkup } from "../canvas/blocks";
import { findById } from "../serialize/ids";
import { parseInline, serializeInline } from "../serialize/inline";
import type { Node, Schema } from "prosemirror-model";
import { navigationSubmenuVisibility } from "../canvas/navigation-menu";
import { layoutRecord } from "./layout/group-layout";

export function navigationLabel(schema: Schema, node: Node): string {
  const inline = node.isTextblock ? node : node.firstChild;
  return inline?.isTextblock ? serializeInline(schema, inline.content) : "";
}

/** 横排布局不提供常开子菜单，布局和兼容字段在同一笔历史里更新。 */
export function navigationLayoutPatch(node: Node, patch: Readonly<Record<string, unknown>>) {
  if (!Object.hasOwn(patch, "layout") || layoutRecord(patch.layout).orientation === "vertical" ||
      navigationSubmenuVisibility(node.attrs) !== "always") return patch;
  const bindings = bindingsOf(node);
  if (bindings.submenuVisibility || bindings.openSubmenusOnClick) return patch;
  return {
    ...patch,
    submenuVisibility: "hover",
    openSubmenusOnClick: null,
    ...(!bindings.showSubmenuIcon ? { showSubmenuIcon: true } : {}),
  };
}

/** 以稳定 ID 检查目标，异步链接建议不会误改另一个区块，绑定不改作者回退值。 */
export function navigationSettingsCommand(
  id: string,
  patch: Readonly<Record<string, unknown>>,
  label?: string,
): Command {
  return (state, dispatch) => {
    const target = blockTarget(state);
    const found = findById(state.doc, id);
    if (!found || target?.node.attrs.id !== id) return false;
    const { node, pos } = found;
    if (
      !["core_navigation", "core_navigation_link", "core_navigation_submenu", "core_home_link"].includes(
        node.type.name,
      )
    )
      return false;
    const bindings = bindingsOf(node);
    if (Object.keys(patch).some((name) => !(name in node.attrs) || !!bindings[name])) return false;
    if (label !== undefined && (bindings.label || node.type.name === "core_navigation"))
      return false;
    const inline = node.isTextblock ? node : node.firstChild;
    if (label !== undefined && !inline?.isTextblock) return false;
    if (!dispatch) return true;
    const selected = state.selection instanceof NodeSelection && state.selection.from === pos;
    let tr = state.tr;
    if (Object.keys(patch).length) tr = setBlockMarkup(tr, pos, { ...node.attrs, ...patch });
    if (label !== undefined && inline) {
      const from = pos + (node.isTextblock ? 1 : 2);
      tr.replaceWith(from, from + inline.content.size, parseInline(state.schema, label, inline));
      if (selected) tr.setSelection(NodeSelection.create(tr.doc, pos));
    }
    dispatch(closeHistory(tr));
    return true;
  };
}
