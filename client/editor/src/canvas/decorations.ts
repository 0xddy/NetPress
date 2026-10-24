/**
 * 画布的状态装饰：空段落的占位提示、光标所在的顶层区块（选中态，工具栏锚点）。
 * 都是装饰（Decoration），不进文档、不进存储。
 */
import type { Node } from "prosemirror-model";
import { Plugin, PluginKey, type EditorState } from "prosemirror-state";
import { Decoration, DecorationSet } from "prosemirror-view";
import { nodeName } from "../schema/schema";

/** 占位文案（E1）：只在文档里唯一的空段落、或光标所在的空段落上显示。 */
export const PLACEHOLDER = "输入文字，或按 / 插入区块";

export const decorationsKey = new PluginKey<DecorationSet>("npe-decorations");

function isEmptyParagraph(node: Node): boolean {
  return node.type.name === nodeName("core/paragraph") && node.content.size === 0;
}

/** 光标所在顶层区块的位置（文档直接子节点的起点）；节点选区选中顶层块时也算。 */
export function topLevelBlockPos(state: EditorState): number | null {
  const $from = state.selection.$from;
  if ($from.depth === 0) {
    // 节点选区：$from 在文档层，选中的是它后面那个节点
    const node = state.doc.nodeAt($from.pos);
    return node ? $from.pos : null;
  }
  return $from.before(1);
}

function build(state: EditorState): DecorationSet {
  const decorations: Decoration[] = [];
  const doc = state.doc;
  const selected = topLevelBlockPos(state);
  const onlyBlock = doc.childCount === 1;

  doc.forEach((node, offset) => {
    const classes: string[] = [];
    if (offset === selected) classes.push("npe-selected");
    if (isEmptyParagraph(node) && (onlyBlock || offset === selected)) {
      classes.push("npe-empty");
      decorations.push(
        Decoration.node(offset, offset + node.nodeSize, {
          class: classes.join(" "),
          "data-placeholder": PLACEHOLDER,
        }),
      );
      return;
    }
    if (classes.length > 0) {
      decorations.push(
        Decoration.node(offset, offset + node.nodeSize, { class: classes.join(" ") }),
      );
    }
  });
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
