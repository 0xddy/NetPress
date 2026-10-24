/**
 * 画布的状态装饰：空段落的占位提示、当前区块（选中态，工具栏锚点）、顶层多选。
 * 都是装饰（Decoration），不进文档、不进存储。
 */
import type { Node } from "prosemirror-model";
import { Plugin, PluginKey, type EditorState } from "prosemirror-state";
import { Decoration, DecorationSet } from "prosemirror-view";
import { blockRange, blockTarget, isEmptyParagraph } from "./blocks";

/** 占位文案（E1）：只在文档里唯一的空段落、或光标所在的空段落上显示。 */
export const PLACEHOLDER = "输入文字，或按 / 插入区块";

export const decorationsKey = new PluginKey<DecorationSet>("npe-decorations");

function nodeDecoration(pos: number, node: Node, classes: string[], placeholder: boolean) {
  const attrs: Record<string, string> = { class: classes.join(" ") };
  if (placeholder) attrs["data-placeholder"] = PLACEHOLDER;
  return Decoration.node(pos, pos + node.nodeSize, attrs);
}

function build(state: EditorState): DecorationSet {
  const decorations: Decoration[] = [];
  const doc = state.doc;
  const range = blockRange(state);
  const target = range ? null : blockTarget(state);
  const onlyBlock = doc.childCount === 1;

  doc.forEach((node, offset) => {
    const classes: string[] = [];
    const multi = range !== null && offset >= range.from && offset < range.to;
    if (multi) classes.push("npe-multi");
    const selectedHere = target !== null && target.pos === offset;
    if (selectedHere) classes.push("npe-selected");
    const placeholder = isEmptyParagraph(node) && (onlyBlock || selectedHere);
    if (placeholder) classes.push("npe-empty");
    if (classes.length > 0) decorations.push(nodeDecoration(offset, node, classes, placeholder));
  });
  // 当前区块在容器里（栏里的段落）：选中态与占位标在那个嵌套节点上
  if (target && target.depth > 1) {
    const classes = ["npe-selected"];
    const placeholder = isEmptyParagraph(target.node);
    if (placeholder) classes.push("npe-empty");
    decorations.push(nodeDecoration(target.pos, target.node, classes, placeholder));
  }
  return DecorationSet.create(doc, decorations);
}

/** 状态装饰插件。 */
export function decorationsPlugin(): Plugin<DecorationSet> {
  return new Plugin<DecorationSet>({
    key: decorationsKey,
    state: {
      init: (_, state) => build(state),
      apply: (tr, old, _oldState, newState) =>
        tr.docChanged || tr.selectionSet ? build(newState) : old,
    },
    props: {
      decorations: (state) => decorationsKey.getState(state) ?? DecorationSet.empty,
    },
  });
}
