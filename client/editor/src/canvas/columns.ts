/**
 * 多列的布局预设（第 7 周）：两栏 / 三栏 / 四栏几种常见分法，换预设时增减栏、多出来的栏的内容并进最后一栏。
 * 栏宽是百分比字符串（与 core/column 的 width 属性一致，前台渲染成 flex-basis）。
 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import { newId } from "../serialize/ids";
import { nodeName } from "../schema/schema";
import type { Codec } from "../serialize/json";
import { blockTarget, setBlockMarkup } from "./blocks";
import { finiteBlocked } from "./finite";
import { canInsertChildren, canRemoveBlock } from "./locks";

export interface ColumnsPreset {
  readonly id: string;
  readonly label: string;
  readonly widths: readonly string[];
}

/** 预设表（E2 的「多列」没画预设，这里按 Gutenberg 的常见分法）。 */
export const COLUMNS_PRESETS: readonly ColumnsPreset[] = [
  {
    id: "50-50",
    get label() {
      return __("Columns.TwoEqualColumns");
    },
    widths: ["50%", "50%"],
  },
  {
    id: "33-67",
    get label() {
      return __("Columns.OneThirdTwoThirds");
    },
    widths: ["33.33%", "66.67%"],
  },
  {
    id: "67-33",
    get label() {
      return __("Columns.TwoThirdsOneThird");
    },
    widths: ["66.67%", "33.33%"],
  },
  {
    id: "33-33-33",
    get label() {
      return __("Columns.ThreeEqualColumns");
    },
    widths: ["33.33%", "33.33%", "33.33%"],
  },
  {
    id: "25-50-25",
    get label() {
      return __("Columns.ThreeColumns");
    },
    widths: ["25%", "50%", "25%"],
  },
  {
    id: "25-25-25-25",
    get label() {
      return __("Columns.FourEqualColumns");
    },
    widths: ["25%", "25%", "25%", "25%"],
  },
];

/** 画布的首选布局与 WordPress 的六个插入变体一致；等分由布局自身分配。 */
export const INITIAL_COLUMNS_PRESETS: readonly (ColumnsPreset & { readonly proportions: readonly number[] })[] = [
  { id: "100", get label() { return __("StructureSetup.OneColumn"); }, widths: [""], proportions: [100] },
  { id: "50-50", get label() { return __("Columns.TwoEqualColumns"); }, widths: ["", ""], proportions: [50, 50] },
  { id: "33-67", get label() { return __("StructureSetup.OneThirdTwoThirds"); }, widths: ["33.33%", "66.66%"], proportions: [33, 66] },
  { id: "67-33", get label() { return __("StructureSetup.TwoThirdsOneThird"); }, widths: ["66.66%", "33.33%"], proportions: [66, 33] },
  { id: "33-33-33", get label() { return __("Columns.ThreeEqualColumns"); }, widths: ["", "", ""], proportions: [33, 33, 33] },
  { id: "25-50-25", get label() { return __("Columns.ThreeColumns"); }, widths: ["25%", "50%", "25%"], proportions: [25, 50, 25] },
];

/** 当前多列节点匹配哪个预设（按栏数与宽度；宽度都没填时按栏数算均分）。 */
export function currentPreset(columns: Node): ColumnsPreset | null {
  const widths: string[] = [];
  columns.forEach((column) =>
    widths.push(typeof column.attrs.width === "string" ? column.attrs.width : ""),
  );
  const blank = widths.every((width) => width === "");
  for (const preset of COLUMNS_PRESETS) {
    if (preset.widths.length !== widths.length) continue;
    if (blank) {
      const equal = preset.widths.every((width) => width === preset.widths[0]);
      if (equal) return preset;
      continue;
    }
    const initial = INITIAL_COLUMNS_PRESETS.find(item => item.id === preset.id);
    if ([preset, initial].some(item => item?.widths.every((width, index) => width === widths[index])))
      return preset;
  }
  return null;
}

/** 光标 / 选区所在的多列节点（选中整块、或光标在它某一栏里）。 */
export function columnsAt(
  codec: Codec,
  state: Parameters<typeof blockTarget>[0],
): { node: Node; pos: number } | null {
  const type = codec.schema.nodes[nodeName("core/columns")];
  if (!type) return null;
  const target = blockTarget(state);
  if (target?.node.type === type) return { node: target.node, pos: target.pos };
  const $from = state.selection.$from;
  for (let depth = $from.depth; depth >= 1; depth--) {
    const node = $from.node(depth);
    if (node.type === type) return { node, pos: $from.before(depth) };
  }
  return null;
}

/** 换布局预设。 */
export function applyColumnsPreset(codec: Codec, preset: ColumnsPreset, at?: number): Command {
  if (preset.widths.length < 1 || preset.widths.length > 6 ||
    preset.widths.some(width => width !== "" && !/^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|%|em|rem|vw|vh))$/.test(width)))
    return () => false;
  return resizeColumns(codec, () => preset.widths, at);
}

const roundWidth = (width: number) => Number(width.toFixed(2));

/** 改栏数时，自动栏宽继续自动，百分比栏宽按原来的比例分配余量。 */
export function setColumnsCount(codec: Codec, count: number): Command {
  return resizeColumns(codec, node => {
    if (!Number.isInteger(count) || count < 1 || count > Math.max(6, node.childCount) ||
      count === node.childCount) return null;
    const existing: number[] = [];
    node.forEach(column => {
      const width = column.attrs.width;
      existing.push(typeof width === "string" && width.endsWith("%")
        ? roundWidth(Number.parseFloat(width)) : Number.NaN);
    });
    const kept = existing.slice(0, count);
    const total = kept.reduce((sum, width) => sum + width, 0);
    if (!existing.every(Number.isFinite) || total <= 0)
      return Array<undefined>(count).fill(undefined);
    const addedWidth = roundWidth(100 / count);
    const available = 100 - (count - kept.length) * addedWidth;
    return Array.from({ length: count }, (_, index) =>
      `${index < kept.length ? roundWidth(available * kept[index]! / total) : addedWidth}%`);
  });
}

function resizeColumns(
  codec: Codec,
  getWidths: (node: Node) => readonly (string | undefined)[] | null,
  at?: number,
): Command {
  return (state, dispatch, view) => {
    const explicit = at === undefined ? null : state.doc.nodeAt(at);
    const found = at === undefined ? columnsAt(codec, state) :
      explicit?.type.name === nodeName("core/columns") ? { node: explicit, pos: at } : null;
    const columnType = codec.schema.nodes[nodeName("core/column")];
    if (!found || !columnType || view?.editable === false) return false;
    const widths = getWidths(found.node);
    if (!widths) return false;
    const count = widths.length;
    let bound = false;
    found.node.forEach((column, _offset, index) => {
      if (widths[index] !== undefined && bindingsOf(column).width) bound = true;
    });
    if (bound) return false;
    if (count > found.node.childCount && !canInsertChildren(state, found.pos)) return false;
    let removable = true;
    found.node.forEach((_column, offset, index) => {
      if (index >= count && !canRemoveBlock(state, found.pos + 1 + offset)) removable = false;
      if (
        index === count - 1 &&
        count < found.node.childCount &&
        !canInsertChildren(state, found.pos + 1 + offset)
      )
        removable = false;
    });
    if (!removable) return false;
    if (dispatch) {
      const { node, pos } = found;
      const existing: Node[] = [];
      node.forEach((column) => existing.push(column));
      const kept = existing.slice(0, count);
      // 多出来的栏：内容并进最后保留的那一栏
      const extra = existing.slice(count);
      if (extra.length > 0 && kept.length > 0) {
        const last = kept[kept.length - 1]!;
        let content = last.content;
        for (const column of extra) content = content.append(column.content);
        kept[kept.length - 1] = last.copy(content);
      }
      while (kept.length < count) kept.push(columnType.createAndFill({ id: newId() })!);
      const columns = kept.map((column, index) => {
        const width = widths[index];
        return width === undefined || width === column.attrs.width ? column :
          column.type.create({ ...column.attrs, width }, column.content, column.marks);
      });
      const next = node.type.create(node.attrs, columns, node.marks);
      const tr = state.tr.replaceWith(pos, pos + node.nodeSize, next);
      if (node.childCount === 0) closeHistory(tr);
      tr.setSelection(NodeSelection.create(tr.doc, pos));
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}

/** 父级对齐同时更新所有栏。单栏对齐时移除父级覆盖。 */
export function setColumnsVerticalAlignment(value: string | null): Command {
  return (state, dispatch, view) => {
    const target = blockTarget(state);
    if (!target || view?.editable === false) return false;
    const { node, pos, parent } = target;
    const patches = [{ node, pos, value }];
    if (node.type.name === nodeName("core/columns")) {
      node.forEach((child, offset) => patches.push({ node: child, pos: pos + 1 + offset, value }));
    } else if (node.type.name === nodeName("core/column") && parent.type.name === nodeName("core/columns")) {
      patches.push({ node: parent, pos: state.doc.resolve(pos).before(), value: null });
    } else return false;
    const changes = patches.filter(patch => patch.node.attrs.verticalAlign !== patch.value);
    if (!changes.length || changes.some(patch =>
      bindingsOf(patch.node).verticalAlign || finiteBlocked(state, patch.pos))) return false;
    if (dispatch) {
      const tr = state.tr;
      for (const patch of changes) setBlockMarkup(tr, patch.pos, { ...patch.node.attrs, verticalAlign: patch.value });
      dispatch(tr);
    }
    return true;
  };
}
