/** 保存的区块可见性与当前预览设备；设备切换不进入撤销历史。 */
import type { BlockVisibility } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { Plugin, PluginKey, type Command, type EditorState } from "prosemirror-state";
import { Decoration, DecorationSet, type EditorView } from "prosemirror-view";
import { VISIBILITY_ATTR } from "../schema/schema";
import type { Codec } from "../serialize/json";
import { blockRange, blockTarget, definitionOf } from "./blocks";
import "./visibility.css";

export type BlockViewport = "desktop" | "tablet" | "mobile";

export const visibilityKey = new PluginKey<BlockViewport>("npe-visibility");

export function blockVisibility(node: Node): BlockVisibility | null {
  return node.attrs[VISIBILITY_ATTR] ?? null;
}

export function canChangeVisibility(codec: Codec, node: Node): boolean {
  const definition = definitionOf(codec, node.type);
  return !!definition && definition.supports?.visibility !== false;
}

/** 关闭 visibility 支持仍尊重完全省略；未知区块保留数据但不执行。 */
export function isBlockHidden(codec: Codec, node: Node, viewport: BlockViewport): boolean {
  const definition = definitionOf(codec, node.type);
  if (!definition) return false;
  const visibility = blockVisibility(node);
  return (
    visibility === false ||
    (definition.supports?.visibility !== false && visibility?.viewport?.[viewport] === false)
  );
}

export function currentViewport(state: EditorState): BlockViewport {
  return visibilityKey.getState(state) ?? "desktop";
}

/** 稳定 ID 定位，保留名称、锁、绑定与未知元数据；一次应用可独立撤销。 */
export function setBlockVisibility(
  codec: Codec,
  id: string,
  visibility: BlockVisibility | null,
): Command {
  return setBlocksVisibility(codec, [id], () => visibility);
}

/** 批量应用为一个撤销步骤；每块单独计算结果以保留未知的可见性设置。 */
export function setBlocksVisibility(
  codec: Codec,
  ids: readonly string[],
  update: (current: BlockVisibility | null) => BlockVisibility | null,
): Command {
  return (state, dispatch) => {
    const wanted = new Set(ids);
    const tr = closeHistory(state.tr);
    state.doc.descendants((node, pos) => {
      if (!wanted.has(node.attrs.id) || !canChangeVisibility(codec, node)) return true;
      const current = blockVisibility(node);
      const visibility = update(current);
      if (JSON.stringify(current) !== JSON.stringify(visibility))
        tr.setNodeAttribute(pos, VISIBILITY_ATTR, visibility);
      return true;
    });
    if (!tr.docChanged) return false;
    dispatch?.(tr);
    return true;
  };
}

/** 当前完整选择里的可编辑区块；多选只取范围内的根，不重复修改其后代。 */
export function visibilityTargets(
  codec: Codec,
  state: EditorState,
): { node: Node; pos: number; id: string }[] {
  const range = blockRange(state);
  const target = range ? null : blockTarget(state);
  const result: { node: Node; pos: number; id: string }[] = [];
  const add = (node: Node, pos: number) => {
    if (typeof node.attrs.id === "string" && canChangeVisibility(codec, node))
      result.push({ node, pos, id: node.attrs.id });
  };
  if (range)
    state.doc.nodesBetween(range.from, range.to, (node, pos) => {
      add(node, pos);
      return false;
    });
  else if (target) add(target.node, target.pos);
  return result;
}

export function visibilityPlugin(codec: Codec): Plugin<BlockViewport> {
  return new Plugin<BlockViewport>({
    key: visibilityKey,
    state: {
      init: () => "desktop",
      apply: (tr, viewport) => tr.getMeta(visibilityKey) ?? viewport,
    },
    props: {
      decorations(state) {
        const decorations: Decoration[] = [];
        state.doc.descendants((node, pos) => {
          if (!isBlockHidden(codec, node, currentViewport(state))) return true;
          decorations.push(
            Decoration.node(pos, pos + node.nodeSize, { class: "npe-block-hidden" }),
          );
          return false;
        });
        return DecorationSet.create(state.doc, decorations);
      },
    },
  });
}

export function setVisibilityViewport(view: EditorView, viewport: BlockViewport): void {
  if (currentViewport(view.state) !== viewport)
    view.dispatch(view.state.tr.setMeta(visibilityKey, viewport).setMeta("addToHistory", false));
}
