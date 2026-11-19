/** 编辑器显示名称与正文、类型标题分开存储。 */
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import type { Command } from "prosemirror-state";
import type { BlockDefinition } from "../schema/definitions";
import { NAME_ATTR } from "../schema/schema";
import type { Codec } from "../serialize/json";
import { definitionOf } from "./blocks";
import { isGifVideo } from "./gif-video";

/** 自定义显示名称；空字符串表示沿用默认标签，不裁剪用户输入的空白。 */
export function blockName(node: Node): string {
  return typeof node.attrs[NAME_ATTR] === "string" ? node.attrs[NAME_ATTR] : "";
}

/** 未安装的区块保留已有名称，但不提供编辑入口。 */
export function canRenameBlock(codec: Codec, node: Node): boolean {
  const definition = definitionOf(codec, node.type);
  return !!definition && definition.supports?.renaming !== false;
}

/** 按稳定 ID 修改名称；区块锁定只约束结构，不禁止重命名。 */
export function setBlockName(codec: Codec, id: string, name: string): Command {
  return (state, dispatch) => {
    let target: { node: Node; pos: number } | null = null;
    state.doc.descendants((node, pos) => {
      if (target) return false;
      if (node.attrs.id === id) target = { node, pos };
      return target === null;
    });
    if (!target) return false;
    const { node, pos } = target as { node: Node; pos: number };
    if (!canRenameBlock(codec, node) || blockName(node) === name) return false;
    dispatch?.(
      closeHistory(state.tr).setNodeMarkup(pos, undefined, {
        ...node.attrs,
        [NAME_ATTR]: name === "" ? null : name,
      }),
    );
    return true;
  };
}

/** 区块的当前变体供侧栏、工具栏与列表共用。 */
export function activeBlockVariation(definition: BlockDefinition, node: Node) {
  if (definition.name === "core/video") {
    return definition.variations?.find(item => item.name === (isGifVideo(node.attrs) ? "gif" : "video"));
  }
  const key = definition.name === "core/social-link" ? "service"
    : definition.name === "core/embed" ? "provider"
    : definition.name === "core/heading" ? "level"
    : definition.name === "core/post-time-to-read" ? "displayMode"
    : definition.name === "core/post-terms" ? "term"
    : ["core/post-navigation-link", "core/query-title"].includes(definition.name) ? "type" : null;
  return key ? definition.variations?.find(item => item.attributes[key] === node.attrs[key]) : undefined;
}
