/**
 * 画布的状态装饰：空文本块的占位提示、当前区块（选中态，工具栏锚点）、顶层多选。
 * 都是装饰（Decoration），不进文档、不进存储。
 */
import type { Node } from "prosemirror-model";
import { Plugin, PluginKey, type EditorState } from "prosemirror-state";
import { Decoration, DecorationSet } from "prosemirror-view";
import { TABLE_CELL } from "../schema/canvas";
import { canvasKind, nodeName } from "../schema/schema";
import { blockRange, blockTarget, isEmptyParagraph } from "./blocks";

/** 段落的占位文案（E1）：只在文档里唯一的空段落、或光标所在的空段落上显示。 */
export const PLACEHOLDER = "输入文字，或按 / 插入区块";

/**
 * 其他空文本块的占位（光标在里面时才显示；第 7 周补的设计，按区块说它是什么）。
 * 键是节点名；说明（figcaption）的占位来自 E3「写一句说明…」。
 */
export const PLACEHOLDERS: Readonly<Record<string, string>> = {
  [nodeName("core/heading")]: "标题",
  [nodeName("core/code")]: "代码",
  [nodeName("core/button")]: "按钮文字",
  [TABLE_CELL]: "",
};

/** 带说明的媒体（图片 / 图集）：说明为空时的占位。 */
export const CAPTION_PLACEHOLDER = "写一句说明…";

export const decorationsKey = new PluginKey<DecorationSet>("npe-decorations");

function nodeDecoration(pos: number, node: Node, classes: string[], placeholder: string | null) {
  const attrs: Record<string, string> = { class: classes.join(" ") };
  if (placeholder !== null) attrs["data-placeholder"] = placeholder;
  return Decoration.node(pos, pos + node.nodeSize, attrs);
}

/** 光标所在的空文本块该显示的占位；不该显示给 null。 */
function placeholderFor(node: Node, isTarget: boolean, onlyBlock: boolean): string | null {
  if (node.childCount !== 0 || !node.isTextblock) return null;
  if (isEmptyParagraph(node)) return isTarget || onlyBlock ? PLACEHOLDER : null;
  if (!isTarget) return null;
  if (canvasKind(node.type) === "caption") return CAPTION_PLACEHOLDER;
  const text = PLACEHOLDERS[node.type.name];
  return text !== undefined && text !== "" ? text : null;
}

function build(state: EditorState): DecorationSet {
  const decorations: Decoration[] = [];
  const doc = state.doc;
  const range = blockRange(state);
  const target = range ? null : blockTarget(state);
  const onlyBlock = doc.childCount === 1;
  // 光标所在的文本块（可能比当前区块更深：列表项里的段落、表格的格、按钮）
  const $from = state.selection.$from;
  const cursorBlock =
    state.selection.empty && $from.parent.isTextblock
      ? { node: $from.parent, pos: $from.before() }
      : null;

  doc.forEach((node, offset) => {
    const classes: string[] = [];
    const multi = range !== null && offset >= range.from && offset < range.to;
    if (multi) classes.push("npe-multi");
    const selectedHere = target !== null && target.pos === offset;
    if (selectedHere) classes.push("npe-selected");
    const isCursorBlock = cursorBlock !== null && cursorBlock.pos === offset;
    const placeholder = placeholderFor(node, selectedHere || isCursorBlock, onlyBlock);
    if (placeholder !== null) classes.push("npe-empty");
    if (classes.length > 0) decorations.push(nodeDecoration(offset, node, classes, placeholder));
  });
  // 当前区块在容器里（栏里的段落）：选中态与占位标在那个嵌套节点上
  if (target && target.depth > 1) {
    const classes = ["npe-selected"];
    const placeholder = placeholderFor(target.node, true, false);
    if (placeholder !== null) classes.push("npe-empty");
    decorations.push(nodeDecoration(target.pos, target.node, classes, placeholder));
  }
  // 光标所在的更深的空文本块（列表项的段落、表格的格、按钮、说明）
  if (
    cursorBlock &&
    (!target || cursorBlock.pos !== target.pos) &&
    !(target && target.depth > 1 && cursorBlock.pos === target.pos)
  ) {
    const placeholder = placeholderFor(cursorBlock.node, true, false);
    if (placeholder !== null)
      decorations.push(
        nodeDecoration(cursorBlock.pos, cursorBlock.node, ["npe-empty"], placeholder),
      );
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
