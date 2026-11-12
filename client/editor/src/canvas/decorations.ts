/**
 * 画布的状态装饰：空文本块的占位提示、当前区块（选中态，工具栏锚点）、顶层多选；
 * 另一组是界面临时标上去的：高亮某个区块（悬停父级选择器 / 列表视图的一行，同 WP 的 is-highlighted）、正在拖动的区块。
 * 都是装饰（Decoration），不进文档、不进存储。
 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { Plugin, PluginKey, type EditorState, type Transaction } from "prosemirror-state";
import { Decoration, DecorationSet, type EditorView } from "prosemirror-view";
import { TABLE_CELL, TABLE_SETUP, tableFooterCount, tableHeaderRows } from "../schema/canvas";
import { editingImageCaption } from "./image-caption";
import { EXTRA_ATTRS, canvasKind, nodeName } from "../schema/schema";
import {
  blockRange,
  blockTarget,
  forEachSelectedBlock,
  isEmptyParagraph,
  isFreeContainer,
} from "./blocks";

/** 段落的占位文案（同 WordPress 的「Type / to choose a block」）。 */
export const PLACEHOLDER = "输入 / 来选择一个区块"; // i18n: ignore — 源文案供既有调用方引用，显示时翻译。

/**
 * 其他空文本块的占位（光标在里面时才显示；第 7 周补的设计，按区块说它是什么）。
 * 键是节点名；说明（figcaption）的占位来自 E3「写一句说明…」。
 */
export const PLACEHOLDERS: Readonly<Record<string, string>> = {
  get [nodeName("core/heading")]() {
    return __("Elements.Heading");
  },
  get [nodeName("core/code")]() {
    return __("Decorations.Code");
  },
  get [nodeName("core/button")]() {
    return __("Decorations.ButtonText");
  },
  [TABLE_CELL]: "",
};

/** 带说明的媒体（图片 / 图集）：说明为空时的占位。 */
export const CAPTION_PLACEHOLDER = "写一句说明…"; // i18n: ignore — 源文案供既有调用方引用，显示时翻译。

export const decorationsKey = new PluginKey<DecorationSet>("npe-decorations");

function nodeDecoration(pos: number, node: Node, classes: string[], placeholder: string | null) {
  const attrs: Record<string, string> = { class: classes.join(" ") };
  if (placeholder !== null) attrs["data-placeholder"] = placeholder;
  return Decoration.node(pos, pos + node.nodeSize, attrs);
}

/** 光标所在的空文本块该显示的占位；不该显示给 null。 */
function placeholderFor(node: Node, isTarget: boolean): string | null {
  if (node.childCount !== 0 || !node.isTextblock) return null;
  if (isEmptyParagraph(node)) {
    const placeholder = node.attrs[EXTRA_ATTRS]?.placeholder;
    return typeof placeholder === "string" && placeholder !== ""
      ? placeholder
      : __("Decorations.TypeToChooseABlock");
  }
  if (!isTarget) return null;
  if (node.type.name === "core_image") return __("VideoControls.AddCaption");
  if (canvasKind(node.type) === "caption") return __("Decorations.WriteACaption");
  const text = PLACEHOLDERS[node.type.name];
  return text !== undefined && text !== "" ? text : null;
}

/**
 * 空段落的占位：同 WordPress——每个空段落都提示（它那边的占位是 RichText 画的，不看选中不选中）。
 * 只走自由容器（文档、分组、栏）：列表项、引用里的段落不算，光标在里面时另有占位。
 */
function emptyParagraphs(doc: Node, visit: (node: Node, pos: number) => void): void {
  const walk = (parent: Node, start: number) => {
    parent.forEach((child, offset) => {
      const pos = start + offset;
      if (isEmptyParagraph(child)) visit(child, pos);
      else if (isFreeContainer(child.type) || child.type.name === nodeName("core/columns"))
        walk(child, pos + 1);
    });
  };
  walk(doc, 0);
}

function build(state: EditorState): DecorationSet {
  const doc = state.doc;
  const range = blockRange(state);
  const target = range ? null : blockTarget(state);
  // 一个位置上的 class 与占位攒在一起，最后每个节点只出一个装饰
  const marks = new Map<number, { node: Node; classes: Set<string>; placeholder: string | null }>();
  const mark = (pos: number, node: Node, cls: string | null, placeholder: string | null) => {
    let entry = marks.get(pos);
    if (!entry) {
      entry = { node, classes: new Set(), placeholder: null };
      marks.set(pos, entry);
    }
    if (cls) entry.classes.add(cls);
    if (placeholder !== null) {
      entry.placeholder = placeholder;
      entry.classes.add("npe-empty");
    }
  };

  if (range) forEachSelectedBlock(range, (node, pos) => mark(pos, node, "npe-multi", null));
  if (target) mark(target.pos, target.node, "npe-selected", placeholderFor(target.node, true));
  if (target && editingImageCaption(state, target.node))
    mark(target.pos, target.node, "npe-editing-image-caption", null);
  // 光标所在的更深的空文本块（列表项的段落、表格的格、按钮、说明）
  const $from = state.selection.$from;
  if (state.selection.empty && $from.parent.isTextblock && $from.depth > 0) {
    const pos = $from.before();
    const placeholder = placeholderFor($from.parent, true);
    if (placeholder !== null) mark(pos, $from.parent, null, placeholder);
  }
  emptyParagraphs(doc, (node, pos) => mark(pos, node, null, placeholderFor(node, false)));

  const decorations: Decoration[] = [];
  doc.descendants((node, pos) => {
    if (canvasKind(node.type) !== "table" || node.attrs[TABLE_SETUP]) return;
    const headers = tableHeaderRows(node);
    const start = node.childCount - tableFooterCount(node.attrs.footerRowCount, node.childCount, headers);
    node.forEach((row, offset, index) => {
      const section = index < headers ? "head" : index >= start ? "foot" : null;
      if (!section) return;
      const rowPos = pos + 1 + offset;
      const group = section === "head"
        ? `npe-table__header${index === headers - 1 ? " npe-table__header-end" : ""}`
        : `npe-table__footer${index === start ? " npe-table__footer-start" : ""}`;
      decorations.push(Decoration.node(rowPos, rowPos + row.nodeSize, { class: group }));
      row.forEach((cell, cellOffset) => {
        const cellPos = rowPos + 1 + cellOffset;
        const hint = section === "head" ? __("Table.HeaderLabel") : __("Table.FooterLabel");
        decorations.push(Decoration.node(cellPos, cellPos + cell.nodeSize, {
          "data-table-section": section,
          ...(!cell.content.size ? { "data-table-label": hint, "aria-label": hint } : {}),
        }, { tableSection: section }));
      });
    });
    return false;
  });
  for (const [pos, entry] of marks)
    decorations.push(nodeDecoration(pos, entry.node, [...entry.classes], entry.placeholder));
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

/** 界面标上去的区块状态：高亮的区块（节点前的位置）、正在拖动的范围。 */
export interface BlockMarks {
  readonly highlight: number | null;
  readonly dragging: { readonly from: number; readonly to: number } | null;
}

const NO_MARKS: BlockMarks = { highlight: null, dragging: null };

export const blockMarksKey = new PluginKey<BlockMarks>("npe-block-marks");

function mapMarks(marks: BlockMarks, tr: Transaction): BlockMarks {
  if (!tr.docChanged || (marks.highlight === null && marks.dragging === null)) return marks;
  const highlight = marks.highlight === null ? null : tr.mapping.mapResult(marks.highlight, 1);
  const dragging = marks.dragging && {
    from: tr.mapping.map(marks.dragging.from, 1),
    to: tr.mapping.map(marks.dragging.to, -1),
  };
  return {
    highlight: highlight && !highlight.deleted ? highlight.pos : null,
    dragging: dragging && dragging.to > dragging.from ? dragging : null,
  };
}

/** 高亮 / 拖动的装饰插件（WP 的 is-highlighted、is-dragging）。 */
export function blockMarksPlugin(): Plugin<BlockMarks> {
  return new Plugin<BlockMarks>({
    key: blockMarksKey,
    state: {
      init: () => NO_MARKS,
      apply(tr, value) {
        const patch = tr.getMeta(blockMarksKey) as Partial<BlockMarks> | undefined;
        const mapped = mapMarks(value, tr);
        return patch ? { ...mapped, ...patch } : mapped;
      },
    },
    props: {
      decorations(state) {
        const marks = blockMarksKey.getState(state);
        if (!marks || (marks.highlight === null && marks.dragging === null))
          return DecorationSet.empty;
        const decorations: Decoration[] = [];
        if (marks.highlight !== null) {
          const node = state.doc.nodeAt(marks.highlight);
          if (node && !node.isText)
            decorations.push(
              Decoration.node(marks.highlight, marks.highlight + node.nodeSize, {
                class: "npe-highlighted",
              }),
            );
        }
        if (marks.dragging) {
          const { from, to } = marks.dragging;
          state.doc.nodesBetween(from, to, (node, pos) => {
            if (pos < from || pos + node.nodeSize > to) return true;
            decorations.push(
              Decoration.node(pos, pos + node.nodeSize, { class: "npe-is-dragging" }),
            );
            return false;
          });
        }
        return DecorationSet.create(state.doc, decorations);
      },
    },
  });
}

/** 高亮一个区块（null 取消）；画布没装这个插件时什么也不做。 */
export function highlightBlock(view: EditorView, pos: number | null): void {
  if (view.isDestroyed) return;
  const current = blockMarksKey.getState(view.state);
  if (!current || current.highlight === pos) return;
  view.dispatch(
    view.state.tr.setMeta(blockMarksKey, { highlight: pos }).setMeta("addToHistory", false),
  );
}

/** 标上 / 取消正在拖动的范围。 */
export function markDragging(
  view: EditorView,
  range: { readonly from: number; readonly to: number } | null,
): void {
  if (!blockMarksKey.getState(view.state)) return;
  view.dispatch(
    view.state.tr.setMeta(blockMarksKey, { dragging: range }).setMeta("addToHistory", false),
  );
}
