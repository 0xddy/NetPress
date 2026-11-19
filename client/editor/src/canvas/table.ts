/**
 * 表格的命令（第 7 周）。表格在画布里是「表格节点 > 行节点 > 格节点（行内文字）」（见 schema/canvas.ts），
 * rows 属性由 serialize/json.ts 往返。这里只有结构操作与键盘：
 * - 加行 / 删行 / 加列 / 删列 / 表头开关：作用于光标所在的格（选中整表时行列操作作用于末尾）；
 * - Tab / Shift-Tab 在格之间走（最后一格再 Tab 加一行），Enter 到下一行同一列（最后一行加一行），Shift-Enter 换行。
 *
 * 【契约】下面的签名是工具栏与画布依赖的；实现与测试见任务卡（叶子任务）。
 */
import { Fragment, type Node } from "prosemirror-model";
import type { Command, EditorState } from "prosemirror-state";
import type { Plugin, Transaction } from "prosemirror-state";
import { NodeSelection, TextSelection } from "prosemirror-state";
import {
  CellSelection,
  TableMap,
  type TableRect,
  addRow as insertRow,
  addColumn as insertColumn,
  removeRow as deleteRow,
  removeColumn as deleteColumn,
  mergeCells,
  splitCell,
} from "prosemirror-tables";
import { keymap } from "prosemirror-keymap";
import {
  TABLE_CELL,
  TABLE_ROW,
  TABLE_SETUP,
  tableCellAlignment,
  tableFooterCount,
  tableHeaderRows,
  tableSectionRemaining,
  type TableCellAlignment,
} from "../schema/canvas";
import { bindingsOf } from "../bindings/service";
import { canvasKind, nodeName } from "../schema/schema";
import { finiteBlocked } from "./finite";

/** 光标 / 选区所在的表格与格。 */
export interface TableLocation {
  readonly table: Node;
  /** 表格节点前的位置。 */
  readonly tablePos: number;
  /** 光标（跨格选区取锚格）的实际行 / 行内格序号；整表节点选区时为 null。 */
  readonly row: number | null;
  readonly col: number | null;
}

/** 找出当前表格（光标在格里，或节点选区选中整表）；不在表格里给 null。 */
export function tableAt(state: EditorState): TableLocation | null {
  const $from =
    state.selection instanceof CellSelection
      ? state.doc.resolve(state.selection.$anchorCell.pos + 1)
      : state.selection.$from;
  for (let depth = $from.depth; depth >= 0; depth--) {
    const node = $from.node(depth);
    if (canvasKind(node.type) === "table" && !node.attrs[TABLE_SETUP]) {
      const tablePos = depth === 0 ? $from.pos : $from.before(depth);
      if (depth + 2 <= $from.depth && $from.node(depth + 1).type.name === TABLE_ROW)
        return { table: node, tablePos, row: $from.index(depth), col: $from.index(depth + 1) };
      return { table: node, tablePos, row: null, col: null };
    }
  }
  const node = state.doc.nodeAt(state.selection.from);
  if (node && canvasKind(node.type) === "table" && !node.attrs[TABLE_SETUP])
    return { table: node, tablePos: state.selection.from, row: null, col: null };
  return null;
}

/** 当前格的矩形使用逻辑列；公开 location 的 col 仍是行内实际格序号。 */
function rectangle(state: EditorState, loc: TableLocation): TableRect {
  const map = TableMap.get(loc.table);
  const tableStart = loc.tablePos + 1;
  if (state.selection instanceof CellSelection) {
    return {
      ...map.rectBetween(
        state.selection.$anchorCell.pos - tableStart,
        state.selection.$headCell.pos - tableStart,
      ),
      map,
      table: loc.table,
      tableStart,
    };
  }
  if (loc.row === null || loc.col === null)
    return {
      left: 0,
      right: map.width,
      top: 0,
      bottom: map.height,
      map,
      table: loc.table,
      tableStart,
    };
  return { ...map.findCell(cellPosition(state, loc)), map, table: loc.table, tableStart };
}

/** 当前锚格相对表格内容的位置，不把实际格序号当作逻辑列。 */
function cellPosition(state: EditorState, loc: TableLocation): number {
  if (state.selection instanceof CellSelection)
    return state.selection.$anchorCell.pos - loc.tablePos - 1;
  let pos = 1;
  for (let row = 0; row < loc.row!; row++) pos += loc.table.child(row).nodeSize;
  for (let col = 0; col < loc.col!; col++) pos += loc.table.child(loc.row!).child(col).nodeSize;
  return pos;
}

/** 按逻辑网格定位，rowspan 覆盖处落到拥有该格的实际单元格。 */
function selectCell(tr: Transaction, tablePos: number, row: number, col: number): void {
  const table = tr.doc.nodeAt(tablePos)!;
  const map = TableMap.get(table);
  const pos = map.map[Math.min(row, map.height - 1) * map.width + Math.min(col, map.width - 1)]!;
  const cell = table.nodeAt(pos)!;
  tr.setSelection(TextSelection.create(tr.doc, tablePos + 2 + pos + cell.content.size));
}

/** HTML 分组的边界不可穿过 rowspan。 */
function validTable(tr: Transaction, tablePos: number): boolean {
  const table = tr.doc.nodeAt(tablePos);
  if (!table || TableMap.get(table).problems?.length) return false;
  for (let row = 0; row < table.childCount; row++) {
    const remaining = tableSectionRemaining(row, table.childCount, tableHeaderRows(table), table.attrs.footerRowCount);
    for (let col = 0; col < table.child(row).childCount; col++)
      if (table.child(row).child(col).attrs.rowspan > remaining) return false;
  }
  return true;
}

function footerCount(table: Node): number {
  return tableFooterCount(table.attrs.footerRowCount, table.childCount, tableHeaderRows(table));
}

/** 修改结构和分组计数始终在同一事务中。 */
function setSectionCounts(tr: Transaction, loc: TableLocation, header: number, footer: number): void {
  const table = tr.doc.nodeAt(loc.tablePos)!;
  tr.setNodeMarkup(loc.tablePos, undefined, {
    ...table.attrs,
    hasHeader: header > 0 ? true : table.attrs.hasHeader === true ? false : table.attrs.hasHeader,
    headerRowCount: header > 1 ? header : 0,
    footerRowCount: tableFooterCount(footer, table.childCount, header),
  });
}

/** 添加结构时保留文字偏移与整表选择。 */
function preserveSelection(state: EditorState, tr: Transaction, loc: TableLocation): void {
  if (state.selection instanceof NodeSelection && state.selection.from === loc.tablePos)
    tr.setSelection(NodeSelection.create(tr.doc, loc.tablePos));
  else tr.setSelection(state.selection.map(tr.doc, tr.mapping));
}

/** 在当前矩形前后加行；整表选择时在末尾加行。 */
export function addRow(dir: -1 | 1, focusInserted = false): Command {
  return (state, dispatch) => {
    const loc = tableAt(state);
    if (!loc) return false;
    const rect = rectangle(state, loc);
    const headers = tableHeaderRows(loc.table);
    const footers = footerCount(loc.table);
    const start = rect.map.height - footers;
    const inHeader = loc.row !== null && loc.row < headers;
    const inFooter = loc.row !== null && loc.row >= start;
    const at = loc.row === null ? start : Math.max(inHeader ? 0 : inFooter ? start : headers,
      Math.min(inHeader ? headers : inFooter ? rect.map.height : start, dir < 0 ? rect.top : rect.bottom));
    if ((inHeader && headers >= 1000) || (inFooter && footers >= 1000)) return false;
    const tr = insertRow(state.tr, rect, at);
    setSectionCounts(tr, loc, headers + Number(inHeader), footers + Number(inFooter));
    if (!validTable(tr, loc.tablePos)) return false;
    if (focusInserted && loc.row !== null) selectCell(tr, loc.tablePos, at, 0);
    else preserveSelection(state, tr, loc);
    dispatch?.(tr.scrollIntoView());
    return true;
  };
}

/** 删除当前逻辑行，保留跨越该行的格及其内容。 */
export const removeRow: Command = (state, dispatch) => {
  const loc = tableAt(state);
  if (!loc || loc.row === null) return false;
  const rect = rectangle(state, loc);
  if (rect.map.height <= 1) return false;
  const tr = state.tr;
  deleteRow(tr, rect, rect.top);
  const headers = tableHeaderRows(loc.table);
  const footers = footerCount(loc.table);
  setSectionCounts(tr, loc, headers - Number(rect.top < headers), footers - Number(rect.top >= rect.map.height - footers));
  if (!validTable(tr, loc.tablePos)) return false;
  selectCell(tr, loc.tablePos, rect.top, rect.left);
  dispatch?.(tr.scrollIntoView());
  return true;
};

/** 在当前矩形前后加列；整表选择时在末尾加列。 */
export function addColumn(dir: -1 | 1): Command {
  return (state, dispatch) => {
    const loc = tableAt(state);
    if (!loc) return false;
    const rect = rectangle(state, loc);
    const at = loc.col === null ? rect.map.width : dir < 0 ? rect.left : rect.right;
    const tr = insertColumn(state.tr, rect, at);
    if (!validTable(tr, loc.tablePos)) return false;
    preserveSelection(state, tr, loc);
    dispatch?.(tr.scrollIntoView());
    return true;
  };
}

/** 删除当前逻辑列；跨列格缩短跨度而保留内容。 */
export const removeColumn: Command = (state, dispatch) => {
  const loc = tableAt(state);
  if (!loc || loc.col === null) return false;
  const rect = rectangle(state, loc);
  if (rect.map.width <= 1) return false;
  const tr = state.tr;
  deleteColumn(tr, rect, rect.left);
  if (!validTable(tr, loc.tablePos)) return false;
  selectCell(tr, loc.tablePos, rect.top, rect.left);
  dispatch?.(tr.scrollIntoView());
  return true;
};

/** 对齐当前实际格左沿所在的逻辑列，覆盖该列的合并格只处理一次。 */
export function setColumnAlignment(align: Exclude<TableCellAlignment, null>): Command {
  return (state, dispatch) => {
    const loc = tableAt(state);
    if (!loc || loc.row === null || loc.col === null) return false;
    if (!dispatch) return true;
    const anchor = cellPosition(state, loc);
    const map = TableMap.get(loc.table);
    const col = map.findCell(anchor).left;
    const current = tableCellAlignment(loc.table.nodeAt(anchor)!.attrs.align);
    const tr = state.tr;
    const seen = new Set<number>();
    for (let row = 0; row < map.height; row++) {
      const pos = map.map[row * map.width + col]!;
      if (seen.has(pos)) continue;
      seen.add(pos);
      const cell = loc.table.nodeAt(pos)!;
      tr.setNodeMarkup(loc.tablePos + 1 + pos, undefined, {
        ...cell.attrs,
        align: current === align ? null : align,
      });
    }
    dispatch?.(tr);
    return true;
  };
}

/** 切换表头；启用时不得把跨行格分隔进两个 HTML 分组。 */
export const toggleHeader: Command = (state, dispatch) => {
  const loc = tableAt(state);
  if (!loc || !("hasHeader" in loc.table.attrs)) return false;
  const bindings = bindingsOf(loc.table);
  if (bindings.hasHeader || bindings.headerRowCount || bindings.rows) return false;
  const hasHeader = tableHeaderRows(loc.table) > 0;
  const tr = state.tr.setNodeMarkup(loc.tablePos, undefined, {
    ...loc.table.attrs,
    hasHeader: !hasHeader,
    headerRowCount: 0,
    footerRowCount: tableFooterCount(loc.table.attrs.footerRowCount, loc.table.childCount, hasHeader ? 0 : 1),
  });
  if (!validTable(tr, loc.tablePos)) return false;
  preserveSelection(state, tr, loc);
  dispatch?.(tr);
  return true;
};

type TableSetting = "hasHeader" | "footerRowCount" | "hasFixedLayout";
const defaults = { hasHeader: false, footerRowCount: false, hasFixedLayout: true };

/** 设置面板添加空白表头或页脚，重置同时移除选中的分组并恢复定宽。 */
function changeTableSettings(keys: readonly TableSetting[], reset: boolean): Command {
  return (state, dispatch, view) => {
    const loc = tableAt(state);
    if (!loc || view?.editable === false || finiteBlocked(state, loc.tablePos)) return false;
    const { table, tablePos, row } = loc;
    const header = tableHeaderRows(table);
    const current = {
      hasHeader: header > 0,
      footerRowCount: footerCount(table) > 0,
      hasFixedLayout: table.attrs.hasFixedLayout === true,
    };
    const changed = keys.filter(key => !reset || current[key] !== defaults[key]);
    const bindings = bindingsOf(table);
    if (!changed.length || changed.some(key =>
      !(key in table.attrs) || bindings[key] || (key === "hasHeader" && bindings.headerRowCount) ||
      (key !== "hasFixedLayout" && bindings.rows))) return false;
    const next = { ...current };
    for (const key of changed) next[key] = reset ? defaults[key] : !current[key];

    const footer = footerCount(table);
    const end = table.childCount - footer;
    const removeHead = current.hasHeader && !next.hasHeader;
    const removeFoot = current.footerRowCount && !next.footerRowCount;
    const attrs = {
      ...table.attrs,
      ...(changed.includes("hasHeader") ? { hasHeader: next.hasHeader, headerRowCount: 0 } : {}),
      ...(changed.includes("footerRowCount") ? { footerRowCount: next.footerRowCount ? Math.max(1, footer) : 0 } : {}),
      ...(changed.includes("hasFixedLayout") ? { hasFixedLayout: next.hasFixedLayout } : {}),
    };
    const tr = state.tr;
    const start = tablePos + 1;
    if ((removeHead ? header : 0) + (removeFoot ? footer : 0) === table.childCount) {
      const cells = Array.from({ length: TableMap.get(table).width }, () => state.schema.nodes[TABLE_CELL]!.create());
      const emptyRow = state.schema.nodes[TABLE_ROW]!.create(null, cells);
      tr.replaceWith(tablePos, tablePos + table.nodeSize, table.type.create(attrs, emptyRow, table.marks));
    } else {
      if (removeFoot) {
        let from = start;
        for (let index = 0; index < end; index++) from += table.child(index).nodeSize;
        tr.delete(from, tablePos + table.nodeSize - 1);
      }
      if (removeHead) {
        let to = start;
        for (let index = 0; index < header; index++) to += table.child(index).nodeSize;
        tr.delete(start, to);
      }
      if (!current.hasHeader && next.hasHeader) insertRow(tr, rectangle(state, loc), 0);
      if (!current.footerRowCount && next.footerRowCount) insertRow(tr, rectangle(state, loc), table.childCount);
      tr.setNodeMarkup(tablePos, undefined, attrs);
    }
    if (changed.some(key => key !== "hasFixedLayout") && !validTable(tr, tablePos)) return false;
    if (row !== null && ((removeHead && row < header) || (removeFoot && row >= end))) {
      selectCell(tr, tablePos, removeHead && row < header ? 0 : tr.doc.nodeAt(tablePos)!.childCount - 1,
        rectangle(state, loc).left);
    } else preserveSelection(state, tr, loc);
    dispatch?.(tr.scrollIntoView());
    return true;
  };
}

export const toggleHeaderSection = changeTableSettings(["hasHeader"], false);
export const toggleFooter = changeTableSettings(["footerRowCount"], false);

/** 旧表格默认自动列宽，新表格入口显式启用定宽。 */
export const toggleFixedLayout = changeTableSettings(["hasFixedLayout"], false);
export const resetTableSettings = changeTableSettings(["hasHeader", "footerRowCount", "hasFixedLayout"], true);

/** 矩形合并：沿阅读顺序拼接内联内容，非空格之间保留换行。 */
export const mergeTableCells: Command = (state, dispatch) => {
  const loc = tableAt(state);
  if (!loc || !(state.selection instanceof CellSelection)) return false;
  const rect = rectangle(state, loc);
  const headers = tableHeaderRows(loc.table);
  if (rect.top < headers && rect.bottom > headers) return false;
  const footerStart = loc.table.childCount - footerCount(loc.table);
  if (rect.top < footerStart && rect.bottom > footerStart) return false;
  if (!mergeCells(state)) return false;
  if (!dispatch) return true;
  let content = Fragment.empty;
  const seen = new Set<number>();
  for (let row = rect.top; row < rect.bottom; row++) {
    for (let col = rect.left; col < rect.right; col++) {
      const pos = rect.map.map[row * rect.map.width + col]!;
      if (seen.has(pos)) continue;
      seen.add(pos);
      const cell = rect.table.nodeAt(pos)!;
      if (!cell.content.size) continue;
      if (content.size)
        content = content.append(Fragment.from(state.schema.nodes.hard_break!.create()));
      content = content.append(cell.content);
    }
  }
  return mergeCells(state, (tr) => {
    const pos = rect.tableStart + rect.map.map[rect.top * rect.map.width + rect.left]!;
    const cell = tr.doc.nodeAt(pos)!;
    tr.replaceWith(pos + 1, pos + 1 + cell.content.size, content);
    tr.setSelection(CellSelection.create(tr.doc, pos));
    dispatch?.(tr.scrollIntoView());
  });
};

/** 拆分仅保留左上格内容，其余格为空。 */
export const splitTableCell: Command = (state, dispatch) => splitCell(state, dispatch);

/** Tab 沿实际格走，跳过 rowspan 的重复网格位置。 */
export function goToCell(dir: -1 | 1): Command {
  return (state, dispatch) => {
    const loc = tableAt(state);
    if (!loc || loc.row === null || loc.col === null) return false;
    const rect = rectangle(state, loc);
    const positions: number[] = [];
    loc.table.forEach((row, offset) =>
      row.forEach((_cell, cellOffset) => positions.push(offset + 1 + cellOffset)),
    );
    const anchor = cellPosition(state, loc);
    const index = positions.indexOf(anchor) + dir;
    if (index < 0) return false;
    if (!dispatch) return true;
    const tr = state.tr;
    if (index < positions.length) {
      const pos = positions[index]!;
      tr.setSelection(
        TextSelection.create(
          tr.doc,
          rect.tableStart + pos + 1 + loc.table.nodeAt(pos)!.content.size,
        ),
      );
    } else {
      insertRow(tr, rect, rect.map.height);
      setSectionCounts(tr, loc, tableHeaderRows(loc.table), footerCount(loc.table) ? footerCount(loc.table) + 1 : 0);
      selectCell(tr, loc.tablePos, rect.map.height, 0);
    }
    dispatch?.(tr.scrollIntoView());
    return true;
  };
}

/** Enter 沿逻辑列走到 rowspan 之后的下一行，必要时追加行。 */
export const goToNextRow: Command = (state, dispatch) => {
  const loc = tableAt(state);
  if (!loc || loc.row === null || loc.col === null) return false;
  if (!dispatch) return true;
  const rect = rectangle(state, loc);
  const tr = state.tr;
  if (rect.bottom === rect.map.height) {
    insertRow(tr, rect, rect.map.height);
    setSectionCounts(tr, loc, tableHeaderRows(loc.table), footerCount(loc.table) ? footerCount(loc.table) + 1 : 0);
  }
  selectCell(tr, loc.tablePos, rect.bottom, rect.left);
  dispatch?.(tr.scrollIntoView());
  return true;
};

/** 格里按 Shift-Enter：插一个换行（格里放不下段落）。 */
const insertBreakInCell: Command = (state, dispatch) => {
  const loc = tableAt(state);
  if (!loc || loc.row === null) return false;
  const br = state.schema.nodes.hard_break;
  if (!br) return false;
  dispatch?.(state.tr.replaceSelectionWith(br.create()).scrollIntoView());
  return true;
};

/** 表格的键位（Tab / Shift-Tab / Enter / Shift-Enter），只在格里生效；放在通用键位之前。 */
export function tableKeymap(): Plugin {
  return keymap({
    Tab: goToCell(1),
    "Shift-Tab": goToCell(-1),
    Enter: goToNextRow,
    "Shift-Enter": insertBreakInCell,
  });
}

/** 节点名（给测试与视图用）。 */
export const TABLE_NODE = nodeName("core/table");
export { TABLE_CELL, TABLE_ROW };
