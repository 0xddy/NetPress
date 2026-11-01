/**
 * 表格的命令（第 7 周）。表格在画布里是「表格节点 > 行节点 > 格节点（行内文字）」（见 schema/canvas.ts），
 * rows 属性由 serialize/json.ts 往返。这里只有结构操作与键盘：
 * - 加行 / 删行 / 加列 / 删列 / 表头开关：作用于光标所在的格（选中整表时行列操作作用于末尾）；
 * - Tab / Shift-Tab 在格之间走（最后一格再 Tab 加一行），Enter 到下一行同一列（最后一行加一行），Shift-Enter 换行。
 *
 * 【契约】下面的签名是工具栏与画布依赖的；实现与测试见任务卡（叶子任务）。
 */
import { Fragment, type Node, type NodeType } from "prosemirror-model";
import type { Command, EditorState } from "prosemirror-state";
import type { Plugin, Transaction } from "prosemirror-state";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { keymap } from "prosemirror-keymap";
import {
  TABLE_CELL,
  TABLE_ROW,
  tableCellAlignment,
  type TableCellAlignment,
} from "../schema/canvas";
import { canvasKind, nodeName } from "../schema/schema";

/** 光标 / 选区所在的表格与格。 */
export interface TableLocation {
  readonly table: Node;
  /** 表格节点前的位置。 */
  readonly tablePos: number;
  /** 光标所在的行 / 列序号；选中整表（节点选区）时为 null。 */
  readonly row: number | null;
  readonly col: number | null;
}

/** 找出当前表格（光标在格里，或节点选区选中整表）；不在表格里给 null。 */
export function tableAt(state: EditorState): TableLocation | null {
  const $from = state.selection.$from;
  for (let depth = $from.depth; depth >= 0; depth--) {
    const node = $from.node(depth);
    if (canvasKind(node.type) === "table") {
      const tablePos = depth === 0 ? $from.pos : $from.before(depth);
      if (depth + 2 <= $from.depth && $from.node(depth + 1).type.name === TABLE_ROW)
        return { table: node, tablePos, row: $from.index(depth), col: $from.index(depth + 1) };
      return { table: node, tablePos, row: null, col: null };
    }
  }
  const node = state.doc.nodeAt(state.selection.from);
  if (node && canvasKind(node.type) === "table")
    return { table: node, tablePos: state.selection.from, row: null, col: null };
  return null;
}

/** 光标要落到哪个格里：offset 为 null 表示落在格内容的末尾。 */
interface CellTarget {
  readonly row: number;
  readonly col: number;
  readonly offset: number | null;
}

/** 节点的孩子（可改的数组，拿去 splice）。 */
function children(node: Node): Node[] {
  const out: Node[] = [];
  node.forEach((child) => out.push(child));
  return out;
}

/** 列数：行不齐时按最宽的那行算。 */
function columnCount(table: Node): number {
  let width = 0;
  table.forEach((row) => {
    if (row.childCount > width) width = row.childCount;
  });
  return width;
}

function typeIn(table: Node, name: string): NodeType | undefined {
  return table.type.schema.nodes[name];
}

/** 一行空格（cols 个，至少一个）。 */
function emptyRow(table: Node, cols: number): Node | null {
  const row = typeIn(table, TABLE_ROW);
  const cell = typeIn(table, TABLE_CELL);
  if (!row || !cell) return null;
  const cells: Node[] = [];
  for (let i = 0; i < Math.max(1, cols); i++) cells.push(cell.create());
  return row.create(null, cells);
}

/** 第 row 行第 col 格的内容起点（tablePos 是表格节点前的位置）。 */
function cellStart(table: Node, tablePos: number, row: number, col: number): number {
  // 表格里、第一行之前
  let pos = tablePos + 1;
  for (let i = 0; i < row; i++) pos += table.child(i).nodeSize;
  // 行里、第一格之前
  pos += 1;
  const rowNode = table.child(row);
  for (let j = 0; j < col; j++) pos += rowNode.child(j).nodeSize;
  // 格里
  return pos + 1;
}

/** 把光标放进表格的某个格（行列越界就贴到边上；按新文档定位，不用旧位置）。 */
function setCellSelection(tr: Transaction, tablePos: number, target: CellTarget): void {
  const table = tr.doc.nodeAt(tablePos);
  if (!table || table.childCount === 0) return;
  const row = Math.min(Math.max(target.row, 0), table.childCount - 1);
  const rowNode = table.child(row);
  if (rowNode.childCount === 0) return;
  const col = Math.min(Math.max(target.col, 0), rowNode.childCount - 1);
  const size = rowNode.child(col).content.size;
  const offset = target.offset === null ? size : Math.min(Math.max(target.offset, 0), size);
  tr.setSelection(TextSelection.create(tr.doc, cellStart(table, tablePos, row, col) + offset));
}

/**
 * 换掉整张表（Node.copy 保留类型、属性与 id），再把光标放到目标格；
 * target 为 null（选中整表时）就把整表重新选上。
 */
function replaceTable(
  state: EditorState,
  loc: TableLocation,
  rows: readonly Node[],
  target: CellTarget | null,
): Transaction {
  const tr = state.tr;
  const next = loc.table.copy(Fragment.from(rows.slice()));
  tr.replaceWith(loc.tablePos, loc.tablePos + loc.table.nodeSize, next);
  if (target) setCellSelection(tr, loc.tablePos, target);
  else tr.setSelection(NodeSelection.create(tr.doc, loc.tablePos));
  return tr.scrollIntoView();
}

/** 只动光标（不改文档）。 */
function moveTo(state: EditorState, loc: TableLocation, target: CellTarget): Transaction {
  const tr = state.tr;
  setCellSelection(tr, loc.tablePos, target);
  return tr.scrollIntoView();
}

/** 光标在格里时它在格内容里的偏移（加行加列后光标留在原处）。 */
function cellOffset(state: EditorState): number {
  return state.selection.$from.parentOffset;
}

/** 在当前行上面（-1）/ 下面（1）加一行；选中整表时加在末尾。 */
export function addRow(dir: -1 | 1): Command {
  return (state, dispatch) => {
    const loc = tableAt(state);
    if (!loc) return false;
    const row = loc.row;
    const cols = row === null ? columnCount(loc.table) : loc.table.child(row).childCount;
    const fresh = emptyRow(loc.table, cols);
    if (!fresh) return false;
    if (dispatch) {
      const at = row === null ? loc.table.childCount : dir < 0 ? row : row + 1;
      const rows = children(loc.table);
      rows.splice(at, 0, fresh);
      // 新行插在前面时原来那一行往下挪了一格
      const target: CellTarget | null =
        row === null || loc.col === null
          ? null
          : { row: at <= row ? row + 1 : row, col: loc.col, offset: cellOffset(state) };
      dispatch(replaceTable(state, loc, rows, target));
    }
    return true;
  };
}

/** 删除当前行（只剩一行时不删）。 */
export const removeRow: Command = (state, dispatch) => {
  const loc = tableAt(state);
  const row = loc?.row ?? null;
  if (!loc || row === null || loc.table.childCount <= 1) return false;
  if (dispatch) {
    const rows = children(loc.table);
    rows.splice(row, 1);
    // 光标落到相邻行的同一列（删的是末行就往上）
    dispatch(
      replaceTable(state, loc, rows, {
        row: Math.min(row, rows.length - 1),
        col: loc.col ?? 0,
        offset: null,
      }),
    );
  }
  return true;
};

/** 在当前列左边（-1）/ 右边（1）加一列；选中整表时加在末尾。 */
export function addColumn(dir: -1 | 1): Command {
  return (state, dispatch) => {
    const loc = tableAt(state);
    if (!loc) return false;
    const cell = typeIn(loc.table, TABLE_CELL);
    if (!cell) return false;
    if (dispatch) {
      const col = loc.col;
      const rows = children(loc.table).map((row) => {
        const cells = children(row);
        const at = col === null ? cells.length : Math.min(dir < 0 ? col : col + 1, cells.length);
        cells.splice(at, 0, cell.create());
        return row.copy(Fragment.from(cells));
      });
      const target: CellTarget | null =
        loc.row === null || col === null
          ? null
          : { row: loc.row, col: dir < 0 ? col + 1 : col, offset: cellOffset(state) };
      dispatch(replaceTable(state, loc, rows, target));
    }
    return true;
  };
}

/** 删除当前列（只剩一列时不删）。 */
export const removeColumn: Command = (state, dispatch) => {
  const loc = tableAt(state);
  const col = loc?.col ?? null;
  if (!loc || col === null || columnCount(loc.table) <= 1) return false;
  if (dispatch) {
    const rows = children(loc.table).map((row) => {
      // 行里只剩一格就留着（schema 要求每行至少一格）
      if (row.childCount <= 1 || col >= row.childCount) return row;
      const cells = children(row);
      cells.splice(col, 1);
      return row.copy(Fragment.from(cells));
    });
    // 光标落到相邻列（删的是末列就往左，setCellSelection 会贴边）
    dispatch(replaceTable(state, loc, rows, { row: loc.row ?? 0, col, offset: null }));
  }
  return true;
};

/** 设置当前格所在整列的文字方向；重选当前方向清除，不选中格时不操作。 */
export function setColumnAlignment(align: Exclude<TableCellAlignment, null>): Command {
  return (state, dispatch) => {
    const loc = tableAt(state);
    if (!loc || loc.row === null || loc.col === null) return false;
    if (dispatch) {
      const current = tableCellAlignment(loc.table.child(loc.row).child(loc.col).attrs.align);
      const next = current === align ? null : align;
      const tr = state.tr;
      loc.table.forEach((row, rowOffset) => {
        row.forEach((cell, cellOffset, col) => {
          if (col === loc.col)
            tr.setNodeMarkup(loc.tablePos + 2 + rowOffset + cellOffset, undefined, {
              ...cell.attrs,
              align: next,
            });
        });
      });
      dispatch(tr);
    }
    return true;
  };
}

/** 切换「第一行是表头」。 */
export const toggleHeader: Command = (state, dispatch) => {
  const loc = tableAt(state);
  if (!loc || !("hasHeader" in loc.table.attrs)) return false;
  if (dispatch) {
    const tr = state.tr.setNodeMarkup(loc.tablePos, undefined, {
      ...loc.table.attrs,
      hasHeader: loc.table.attrs.hasHeader !== true,
    });
    // 选中整表时 setNodeMarkup 会把节点选区映射到节点里面，这里把整块选中的状态留住
    if (state.selection instanceof NodeSelection && state.selection.from === loc.tablePos)
      tr.setSelection(NodeSelection.create(tr.doc, loc.tablePos));
    dispatch(tr);
  }
  return true;
};

/** 光标到下一格（1）/ 上一格（-1）；最后一格再往后走就加一行。 */
export function goToCell(dir: -1 | 1): Command {
  return (state, dispatch) => {
    const loc = tableAt(state);
    if (!loc) return false;
    const row = loc.row;
    const col = loc.col;
    if (row === null || col === null) return false;
    const rowNode = loc.table.child(row);
    if (dir < 0) {
      if (col > 0) {
        dispatch?.(moveTo(state, loc, { row, col: col - 1, offset: null }));
        return true;
      }
      // 行首往前：上一行的最后一格；第一格再往前就不管了（让后面的键位处理）
      if (row === 0) return false;
      const prev = loc.table.child(row - 1);
      dispatch?.(moveTo(state, loc, { row: row - 1, col: prev.childCount - 1, offset: null }));
      return true;
    }
    if (col + 1 < rowNode.childCount) {
      dispatch?.(moveTo(state, loc, { row, col: col + 1, offset: null }));
      return true;
    }
    // 行末跳下一行开头
    if (row + 1 < loc.table.childCount) {
      dispatch?.(moveTo(state, loc, { row: row + 1, col: 0, offset: null }));
      return true;
    }
    // 最后一格：先加一行再进去
    const fresh = emptyRow(loc.table, rowNode.childCount);
    if (!fresh) return false;
    if (dispatch) {
      const rows = children(loc.table);
      rows.push(fresh);
      dispatch(replaceTable(state, loc, rows, { row: row + 1, col: 0, offset: null }));
    }
    return true;
  };
}

/** 光标到下一行同一列；最后一行就加一行。 */
export const goToNextRow: Command = (state, dispatch) => {
  const loc = tableAt(state);
  if (!loc) return false;
  const row = loc.row;
  const col = loc.col;
  if (row === null || col === null) return false;
  if (row + 1 < loc.table.childCount) {
    dispatch?.(moveTo(state, loc, { row: row + 1, col, offset: null }));
    return true;
  }
  const fresh = emptyRow(loc.table, loc.table.child(row).childCount);
  if (!fresh) return false;
  if (dispatch) {
    const rows = children(loc.table);
    rows.push(fresh);
    dispatch(replaceTable(state, loc, rows, { row: row + 1, col, offset: null }));
  }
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
