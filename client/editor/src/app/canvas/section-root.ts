import type { Node } from "prosemirror-model";

/** 文章编辑器以第一个 main 分组作为区段根，根的直接子区块是缩小视图的操作单位。 */
export function sectionRoot(doc: Node): { node: Node; pos: number } | null {
  let root: { node: Node; pos: number } | null = null;
  doc.descendants((node, pos) => {
    if (!root && node.type.name === "core_group" && node.attrs.tagName === "main")
      root = { node, pos };
    return !root && !node.isTextblock;
  });
  return root;
}
