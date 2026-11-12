import type { Node } from "prosemirror-model";
import { DEFAULT_NAVIGATION_NESTING_LEVEL } from "../schema/definitions";
import { nodeName } from "../schema/schema";

/** 工具栏转换和子菜单的直接插入规则都从目标区块之前计算祖先深度。 */
export function canAddNavigationSubmenuAt(doc: Node, pos: number): boolean {
  const $pos = doc.resolve(pos);
  let depth = 0;
  for (let level = $pos.depth; level > 0; level--) {
    const node = $pos.node(level);
    if (node.type.name === nodeName("core/navigation")) {
      const limit = node.attrs.maxNestingLevel;
      return depth < (typeof limit === "number" && Number.isFinite(limit) ? limit : DEFAULT_NAVIGATION_NESTING_LEVEL);
    }
    if (node.type.name === nodeName("core/navigation-submenu") || node.type.name === nodeName("core/navigation-link")) depth++;
  }
  return depth < DEFAULT_NAVIGATION_NESTING_LEVEL;
}
