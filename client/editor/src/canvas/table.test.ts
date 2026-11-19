import { history, undo, redo, closeHistory } from "prosemirror-history";
import { DOMParser, type Node } from "prosemirror-model";
import {
  EditorState,
  NodeSelection,
  TextSelection,
  type Command,
  type Selection,
  type Transaction,
} from "prosemirror-state";
import { CellSelection, TableMap } from "prosemirror-tables";
import { EditorView } from "prosemirror-view";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { tableHtmlSource, parseTableHtml } from "./table-html";
import { insertBlock } from "./blocks";
import { createCanvas } from "./create";
import { tableCaptionOpen, toggleTableCaption } from "./table-caption";
import {
  TABLE_NODE,
  addColumn,
  addRow,
  goToCell,
  goToNextRow,
  mergeTableCells,
  splitTableCell,
  removeColumn,
  removeRow,
  setColumnAlignment,
  tableAt,
  tableKeymap,
  toggleHeader,
  toggleHeaderSection,
  toggleFooter,
  toggleFixedLayout,
  resetTableSettings,
} from "./table";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));
const definitions = indexDefinitions(CORE_BLOCKS);

/** 甲 | 乙（粗体）/ 1 | 2，有表头。 */
const TABLE = `{"v":1,"blocks":[{"id":"t","type":"core/table","attrs":{"rows":[{"cells":["甲","<strong>乙</strong>"]},{"cells":["1","2"]}],"hasHeader":true}}]}`;
/** 只有一行一列。 */
const ONE = `{"v":1,"blocks":[{"id":"t","type":"core/table","attrs":{"rows":[{"cells":["只"]}]}}]}`;

function stateOf(json: string, select?: (doc: Node) => Selection): EditorState {
  const doc = treeToDoc(codec, JSON.parse(json));
  const plugins = [tableKeymap(), history()];
  return select
    ? EditorState.create({ doc, selection: select(doc), plugins })
    : EditorState.create({ doc, plugins });
}

function run(command: Command, state: EditorState): EditorState | null {
  let next: EditorState | null = null;
  const handled = command(state, (tr: Transaction) => {
    next = state.apply(tr);
  });
  return handled ? next : null;
}

/** 第 row 行第 col 格的内容起点（表格是文档第一块）。 */
function cellPos(doc: Node, row: number, col: number): number {
  const table = doc.child(0);
  let pos = 1;
  for (let i = 0; i < row; i++) pos += table.child(i).nodeSize;
  pos += 1;
  for (let j = 0; j < col; j++) pos += table.child(row).child(j).nodeSize;
  return pos + 1;
}

/** 光标落在第 row 行第 col 格里（offset 是格内偏移）。 */
function inCell(row: number, col: number, offset = 0): (doc: Node) => Selection {
  return (doc) => TextSelection.create(doc, cellPos(doc, row, col) + offset);
}

/** 表格序列化出来的 rows。 */
function cells(state: EditorState): string[][] {
  const rows = docToTree(codec, state.doc).blocks[0]?.attrs?.rows as
    { cells: string[] }[] | undefined;
  return (rows ?? []).map((row) => row.cells);
}

/** 光标在哪个格里。 */
function at(state: EditorState): [number | null, number | null] {
  const location = tableAt(state);
  return [location?.row ?? null, location?.col ?? null];
}

function viewOf(json: string, select?: (doc: Node) => Selection): EditorView {
  return new EditorView(document.createElement("div"), { state: stateOf(json, select) });
}

function key(view: EditorView, name: string, shift = false): boolean {
  return Boolean(
    view.someProp("handleKeyDown", (f) =>
      f(view, new KeyboardEvent("keydown", { key: name, shiftKey: shift })),
    ),
  );
}

function viewCells(view: EditorView): string[][] {
  return cells(view.state);
}

function viewAt(view: EditorView): [number | null, number | null] {
  return at(view.state);
}

describe("表格往返", () => {
  it("在表头加行后保持多行分组、发布源码、正文与撤销", () => {
    const original = stateOf(TABLE, inCell(0, 0));
    const inserted = run(addRow(1, true), original)!;
    expect(at(inserted)).toEqual([1, 0]);
    expect(inserted.doc.firstChild!.attrs.headerRowCount).toBe(2);
    expect(cells(inserted)).toEqual([["甲", "<strong>乙</strong>"], ["", ""], ["1", "2"]]);
    const exported = tableHtmlSource(codec, inserted.doc.firstChild!);
    const shell = document.createElement("template");
    shell.innerHTML = exported;
    expect(shell.content.querySelectorAll("thead tr")).toHaveLength(2);
    expect(parseTableHtml(codec, inserted.doc.firstChild!, shell.content.firstElementChild!))
      .toEqual(inserted.doc.firstChild);
    const pasted = DOMParser.fromSchema(schema).parse(shell.content);
    expect(pasted.firstChild!.attrs.headerRowCount).toBe(2);
    expect(treeToDoc(codec, docToTree(codec, inserted.doc)).eq(inserted.doc)).toBe(true);
    expect(run(removeRow, inserted)!.doc.eq(original.doc)).toBe(true);
    expect(run(undo, inserted)!.doc.eq(original.doc)).toBe(true);
  });

  it("图注空态只属于当前编辑会话，撤销恢复已有图注，画布使用 th", async () => {
    const host = document.body.appendChild(document.createElement("div"));
    const canvas = createCanvas(host, { definitions: CORE_BLOCKS, tree: JSON.parse(TABLE) });
    const { view } = canvas;
    const toggle = toggleTableCaption("t");
    try {
      expect(host.querySelectorAll("table th")).toHaveLength(2);
      expect(toggle(view.state, view.dispatch, view)).toBe(true);
      await Promise.resolve();
      expect(host.querySelector("figcaption [role=textbox]")).not.toBeNull();
      expect(tableCaptionOpen(view.state, view.state.doc.firstChild!)).toBe(true);
      expect(docToTree(codec, view.state.doc)).toEqual(JSON.parse(TABLE));
      view.dispatch(view.state.tr.setNodeAttribute(0, "caption", "<strong>Caption</strong>"));
      expect(host.querySelector("figcaption strong")?.textContent).toBe("Caption");
      expect(toggle(view.state, view.dispatch, view)).toBe(true);
      expect(host.querySelector<HTMLElement>("figcaption")?.hidden).toBe(true);
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(host.querySelector("figcaption strong")?.textContent).toBe("Caption");
      view.setProps({ editable: () => false });
      expect(toggle(view.state, view.dispatch, view)).toBe(false);
    } finally { view.destroy(); host.remove(); }
  });

  it("添加独立的空表头并一次重置设置，保留正文、光标与撤销", () => {
    const body = stateOf(ONE, inCell(0, 0, 1));
    const header = run(toggleHeaderSection, body)!;
    expect(cells(header)).toEqual([[""], ["只"]]);
    expect(at(header)).toEqual([1, 0]);
    const grouped = run(toggleFooter, header)!;
    expect(cells(grouped)).toEqual([[""], ["只"], [""]]);
    const before = grouped.apply(closeHistory(grouped.tr));
    const reset = run(resetTableSettings, before)!;
    expect(cells(reset)).toEqual([["只"]]);
    expect(at(reset)).toEqual([0, 0]);
    expect(reset.doc.firstChild!.attrs).toMatchObject({ hasHeader: false, footerRowCount: 0, hasFixedLayout: true });
    expect(run(undo, reset)!.doc.eq(before.doc)).toBe(true);
  });

  it("rows 顺序、富文本与表头往返字节相同", () => {
    const tree = JSON.parse(TABLE) as unknown;
    const doc = treeToDoc(codec, tree as never);
    expect(JSON.stringify(docToTree(codec, doc))).toBe(JSON.stringify(tree));
    const grouped = JSON.stringify({ v: 1, blocks: [{ id: "t", type: "core/table", attrs: {
      rows: [{ cells: ["头", "H"] }, { cells: ["体", "B"] }, { cells: ["脚一", "F1"] }, { cells: ["脚二", "F2"] }],
      hasHeader: true, footerRowCount: 2, hasFixedLayout: true,
    } }] });
    const original = stateOf(grouped, inCell(2, 0));
    const count = (value: EditorState) => value.doc.firstChild!.attrs.footerRowCount;
    expect(count(original)).toBe(2);
    expect(stateOf(TABLE).doc.firstChild!.attrs.hasFixedLayout).toBe(false);
    expect(run(toggleFixedLayout, original)!.doc.firstChild!.attrs.hasFixedLayout).toBe(false);
    expect(run(undo, run(toggleFixedLayout, original)!)!.doc.eq(original.doc)).toBe(true);
    const added = run(addRow(-1), original)!;
    expect(count(added)).toBe(3);
    expect(cells(added)[2]).toEqual(["", ""]);
    expect(count(run(removeRow, added)!)).toBe(2);
    const whole = stateOf(grouped, doc => NodeSelection.create(doc, 0));
    const bodyAdded = run(addRow(1), whole)!;
    expect(count(bodyAdded)).toBe(2);
    expect(cells(bodyAdded)).toEqual([["头", "H"], ["体", "B"], ["", ""], ["脚一", "F1"], ["脚二", "F2"]]);
    const last = stateOf(grouped, inCell(3, 1));
    expect(count(run(goToCell(1), last)!)).toBe(3);
    expect(count(run(goToNextRow, last)!)).toBe(3);
    expect(count(run(removeRow, original)!)).toBe(1);
    expect(cells(run(addColumn(1), original)!).every(row => row.length === 3)).toBe(true);
    expect(cells(run(removeColumn, original)!).every(row => row.length === 1)).toBe(true);
    const off = run(toggleFooter, original)!;
    expect(count(off)).toBe(0);
    expect(cells(off)).toEqual([["头", "H"], ["体", "B"]]);
    expect(run(undo, off)!.doc.eq(original.doc)).toBe(true);
    expect(cells(run(toggleFooter, off)!)).toEqual([["头", "H"], ["体", "B"], ["", ""]]);
    expect(mergeTableCells(stateOf(grouped, rectangleSelection(1, 0, 2, 1)))).toBe(false);
    expect(mergeTableCells(stateOf(grouped, rectangleSelection(0, 0, 2, 1)))).toBe(false);
    const merged = run(mergeTableCells, stateOf(grouped, rectangleSelection(2, 0, 3, 1)))!;
    expectRectangle(merged, 2, 4);
    expect(merged.doc.firstChild!.child(2).firstChild!.attrs.rowspan).toBe(2);
    const source = tableHtmlSource(codec, merged.doc.firstChild!);
    const root = document.createElement("template");
    root.innerHTML = source;
    expect(root.content.querySelectorAll("tfoot > tr")).toHaveLength(2);
    expect(root.content.querySelectorAll("thead > tr")).toHaveLength(1);
    expect(parseTableHtml(codec, merged.doc.firstChild!, root.content.firstElementChild!)!.eq(merged.doc.firstChild!)).toBe(true);
    root.innerHTML = source.replace('rowspan="2"', 'rowspan="3"');
    expect(parseTableHtml(codec, merged.doc.firstChild!, root.content.firstElementChild!)).toBeNull();
    const saved = docToTree(codec, merged.doc);
    expect(treeToDoc(codec, saved).eq(merged.doc)).toBe(true);
  });

  it("rows 缺省时给一行一格", () => {
    const state = stateOf(`{"v":1,"blocks":[{"id":"t","type":"core/table"}]}`);
    expect(cells(state)).toEqual([[""]]);
    expect(state.doc.child(0).type.name).toBe(TABLE_NODE);
  });
});

describe("加行", () => {
  it("上面加一行，光标留在原来的格里", () => {
    const next = run(addRow(-1), stateOf(TABLE, inCell(1, 1)))!;
    expect(cells(next)).toEqual([
      ["甲", "<strong>乙</strong>"],
      ["", ""],
      ["1", "2"],
    ]);
    expect(at(next)).toEqual([2, 1]);
  });

  it("下面加一行，光标与格内偏移都不动", () => {
    const next = run(addRow(1), stateOf(TABLE, inCell(0, 0, 1)))!;
    expect(cells(next)).toEqual([
      ["甲", "<strong>乙</strong>"],
      ["", ""],
      ["1", "2"],
    ]);
    expect(at(next)).toEqual([0, 0]);
    expect(next.selection.$from.parentOffset).toBe(1);
  });

  it("选中整表时加在末尾，整表还选着", () => {
    const next = run(
      addRow(1),
      stateOf(TABLE, (doc) => NodeSelection.create(doc, 0)),
    )!;
    expect(cells(next)).toEqual([
      ["甲", "<strong>乙</strong>"],
      ["1", "2"],
      ["", ""],
    ]);
    expect(next.selection).toBeInstanceOf(NodeSelection);
    expect(next.selection.from).toBe(0);
  });

  it("不在表格里不做", () => {
    const paragraph = stateOf(
      `{"v":1,"blocks":[{"id":"p","type":"core/paragraph","attrs":{"text":"字"}}]}`,
      (doc) => TextSelection.create(doc, 1),
    );
    expect(run(addRow(1), paragraph)).toBeNull();
  });
});

describe("删行", () => {
  it("删当前行，光标落到相邻行同一列", () => {
    const next = run(removeRow, stateOf(TABLE, inCell(0, 1)))!;
    expect(cells(next)).toEqual([["1", "2"]]);
    expect(at(next)).toEqual([0, 1]);
  });

  it("删末行时光标往上一行", () => {
    const next = run(removeRow, stateOf(TABLE, inCell(1, 0)))!;
    expect(cells(next)).toEqual([["甲", "<strong>乙</strong>"]]);
    expect(at(next)).toEqual([0, 0]);
  });

  it("只剩一行时禁用", () => {
    expect(run(removeRow, stateOf(ONE, inCell(0, 0)))).toBeNull();
  });

  it("选中整表时不删行", () => {
    expect(
      run(
        removeRow,
        stateOf(TABLE, (doc) => NodeSelection.create(doc, 0)),
      ),
    ).toBeNull();
  });
});

describe("加列", () => {
  it("左边加一列，光标留在原来的格里", () => {
    const next = run(addColumn(-1), stateOf(TABLE, inCell(1, 1)))!;
    expect(cells(next)).toEqual([
      ["甲", "", "<strong>乙</strong>"],
      ["1", "", "2"],
    ]);
    expect(at(next)).toEqual([1, 2]);
  });

  it("右边加一列，光标与格内偏移都不动", () => {
    const next = run(addColumn(1), stateOf(TABLE, inCell(0, 0, 1)))!;
    expect(cells(next)).toEqual([
      ["甲", "", "<strong>乙</strong>"],
      ["1", "", "2"],
    ]);
    expect(at(next)).toEqual([0, 0]);
    expect(next.selection.$from.parentOffset).toBe(1);
  });

  it("选中整表时每行末尾加一格", () => {
    const next = run(
      addColumn(1),
      stateOf(TABLE, (doc) => NodeSelection.create(doc, 0)),
    )!;
    expect(cells(next)).toEqual([
      ["甲", "<strong>乙</strong>", ""],
      ["1", "2", ""],
    ]);
    expect(next.selection).toBeInstanceOf(NodeSelection);
  });
});

describe("删列", () => {
  it("每行删当前列，光标落到相邻列", () => {
    const next = run(removeColumn, stateOf(TABLE, inCell(0, 0)))!;
    expect(cells(next)).toEqual([["<strong>乙</strong>"], ["2"]]);
    expect(at(next)).toEqual([0, 0]);
  });

  it("删末列时光标往左一列", () => {
    const next = run(removeColumn, stateOf(TABLE, inCell(1, 1)))!;
    expect(cells(next)).toEqual([["甲"], ["1"]]);
    expect(at(next)).toEqual([1, 0]);
  });

  it("只剩一列时禁用", () => {
    expect(run(removeColumn, stateOf(ONE, inCell(0, 0)))).toBeNull();
  });
});

describe("表头开关", () => {
  it("在格里切换，内容不动", () => {
    const off = run(toggleHeader, stateOf(TABLE, inCell(0, 0)))!;
    expect(off.doc.child(0).attrs.hasHeader).toBe(false);
    expect(cells(off)).toEqual([
      ["甲", "<strong>乙</strong>"],
      ["1", "2"],
    ]);
    const on = run(toggleHeader, off)!;
    expect(on.doc.child(0).attrs.hasHeader).toBe(true);
  });

  it("选中整表也能切，选区还在整表上", () => {
    const next = run(
      toggleHeader,
      stateOf(ONE, (doc) => NodeSelection.create(doc, 0)),
    )!;
    expect(next.doc.child(0).attrs.hasHeader).toBe(true);
    expect(next.selection).toBeInstanceOf(NodeSelection);
    expect(next.selection.from).toBe(0);
  });

  it("不在表格里不做", () => {
    expect(
      run(
        toggleHeader,
        stateOf(
          `{"v":1,"blocks":[{"id":"p","type":"core/paragraph","attrs":{"text":"字"}}]}`,
          (doc) => TextSelection.create(doc, 1),
        ),
      ),
    ).toBeNull();
  });
});

describe("走格（命令）", () => {
  it("下一格、行末跳下一行开头", () => {
    const second = run(goToCell(1), stateOf(TABLE, inCell(0, 0)))!;
    expect(at(second)).toEqual([0, 1]);
    const nextRow = run(goToCell(1), second)!;
    expect(at(nextRow)).toEqual([1, 0]);
  });

  it("光标落在目标格内容末尾", () => {
    const next = run(goToCell(1), stateOf(TABLE, inCell(0, 0)))!;
    expect(next.selection.$from.parentOffset).toBe(1);
    expect(next.selection.empty).toBe(true);
  });

  it("上一格、行首回上一行末格；第一格禁用", () => {
    const back = run(goToCell(-1), stateOf(TABLE, inCell(1, 0)))!;
    expect(at(back)).toEqual([0, 1]);
    expect(run(goToCell(-1), stateOf(TABLE, inCell(0, 0)))).toBeNull();
  });

  it("选中整表时不走格", () => {
    expect(
      run(
        goToCell(1),
        stateOf(TABLE, (doc) => NodeSelection.create(doc, 0)),
      ),
    ).toBeNull();
  });

  it("下一行同一列；末行加一行", () => {
    const down = run(goToNextRow, stateOf(TABLE, inCell(0, 1)))!;
    expect(at(down)).toEqual([1, 1]);
    const added = run(goToNextRow, down)!;
    expect(cells(added)).toEqual([
      ["甲", "<strong>乙</strong>"],
      ["1", "2"],
      ["", ""],
    ]);
    expect(at(added)).toEqual([2, 1]);
  });
});

describe("表格键位", () => {
  it("Tab 走到下一格，末格再 Tab 加一行", () => {
    const view = viewOf(TABLE, inCell(1, 1));
    expect(key(view, "Tab")).toBe(true);
    expect(viewCells(view)).toEqual([
      ["甲", "<strong>乙</strong>"],
      ["1", "2"],
      ["", ""],
    ]);
    expect(viewAt(view)).toEqual([2, 0]);
    view.destroy();
  });

  it("Shift-Tab 回退；第一格不管", () => {
    const view = viewOf(TABLE, inCell(0, 1));
    expect(key(view, "Tab", true)).toBe(true);
    expect(viewAt(view)).toEqual([0, 0]);
    expect(key(view, "Tab", true)).toBe(false);
    view.destroy();
  });

  it("Enter 到下一行同一列，末行加一行", () => {
    const view = viewOf(TABLE, inCell(0, 0));
    expect(key(view, "Enter")).toBe(true);
    expect(viewAt(view)).toEqual([1, 0]);
    expect(key(view, "Enter")).toBe(true);
    expect(viewCells(view)).toEqual([
      ["甲", "<strong>乙</strong>"],
      ["1", "2"],
      ["", ""],
    ]);
    expect(viewAt(view)).toEqual([2, 0]);
    view.destroy();
  });

  it("Shift-Enter 在格里插一个换行", () => {
    const view = viewOf(TABLE, inCell(0, 0, 1));
    expect(key(view, "Enter", true)).toBe(true);
    expect(viewCells(view)).toEqual([
      ["甲<br>", "<strong>乙</strong>"],
      ["1", "2"],
    ]);
    view.destroy();
  });

  it("不在表格里时键位一概不接（让列表缩进等接着处理）", () => {
    const view = viewOf(
      `{"v":1,"blocks":[{"id":"p","type":"core/paragraph","attrs":{"text":"字"}}]}`,
      (doc) => TextSelection.create(doc, 1),
    );
    expect(key(view, "Tab")).toBe(false);
    expect(key(view, "Tab", true)).toBe(false);
    expect(key(view, "Enter")).toBe(false);
    expect(key(view, "Enter", true)).toBe(false);
    view.destroy();
  });
});

describe("新建与粘贴", () => {
  it("新表格先选尺寸，未完成状态可保存重开，已有无 rows 表格仍可编辑", () => {
    const next = run(
      insertBlock(codec, definitions.get("core/table")!),
      stateOf(`{"v":1,"blocks":[]}`),
    )!;
    const tree = docToTree(codec, next.doc);
    expect(next.selection).toBeInstanceOf(NodeSelection);
    expect(tableAt(next)).toBeNull();
    expect(tree.blocks[0]?.attrs).toMatchObject({ rows: [], hasFixedLayout: true });
    expect(docToTree(codec, treeToDoc(codec, tree))).toEqual(tree);
    const legacy = stateOf(`{"v":1,"blocks":[{"id":"old","type":"core/table"}]}`);
    expect(cells(legacy)).toEqual([[""]]);
  });

  it("粘贴 HTML 表格：一个表格节点、2 行 2 格、有表头", () => {
    const container = document.createElement("div");
    container.innerHTML =
      "<table><thead><tr><th>a</th><th>b</th></tr></thead><tbody><tr><td>1</td><td>2</td></tr></tbody></table>";
    const doc = DOMParser.fromSchema(schema).parse(container);
    expect(doc.childCount).toBe(1);
    const table = doc.child(0);
    expect(table.type.name).toBe(TABLE_NODE);
    expect(table.attrs.hasHeader).toBe(true);
    expect(table.childCount).toBe(2);
    expect(table.child(0).childCount).toBe(2);
    expect(
      (docToTree(codec, doc).blocks[0]?.attrs?.rows as { cells: string[] }[]).map((r) => r.cells),
    ).toEqual([
      ["a", "b"],
      ["1", "2"],
    ]);
  });
});

describe("列文字对齐", () => {
  it("从当前格作用整列，可清除、撤销重做、保存重开，结构移动保留方向", () => {
    let state = stateOf(TABLE, inCell(1, 1));
    const rows = (current: EditorState) => docToTree(codec, current.doc).blocks[0]!.attrs!.rows;
    state = run(setColumnAlignment("right"), state)!;
    expect(rows(state)).toEqual([
      { cells: ["甲", "<strong>乙</strong>"], alignments: [null, "right"] },
      { cells: ["1", "2"], alignments: [null, "right"] },
    ]);
    expect(at(state)).toEqual([1, 1]);
    const saved = JSON.stringify(docToTree(codec, state.doc));
    expect(rows(stateOf(saved))).toEqual(rows(state));
    const undone = run(undo, state)!;
    expect(rows(undone)).toEqual(rows(stateOf(TABLE)));
    expect(rows(run(redo, undone)!)).toEqual(rows(state));
    expect(rows(run(setColumnAlignment("right"), state)!)).toEqual(rows(stateOf(TABLE)));
    state = run(addColumn(-1), state)!;
    expect(state.doc.child(0).child(0).child(2).attrs.align).toBe("right");
    expect(state.doc.child(0).child(0).child(1).attrs.align).toBeNull();
    state = run(removeColumn, state)!;
    expect(rows(state)).toEqual([{ cells: ["甲", ""] }, { cells: ["1", ""] }]);
    const selected = stateOf(saved, (doc) => NodeSelection.create(doc, 0));
    expect(setColumnAlignment("center")(selected)).toBe(false);
  });
});

/** 按逻辑矩形选择，覆盖格共用同一个实际格位置。 */
function rectangleSelection(
  top: number,
  left: number,
  bottom: number,
  right: number,
): (doc: Node) => Selection {
  return (doc) => {
    const map = TableMap.get(doc.child(0));
    return CellSelection.create(
      doc,
      1 + map.map[top * map.width + left]!,
      1 + map.map[bottom * map.width + right]!,
    );
  };
}

const BODY_TABLE = TABLE.replace('"hasHeader":true', '"hasHeader":false');
const SPAN_TABLE = JSON.stringify({
  v: 1,
  blocks: [
    {
      id: "t",
      type: "core/table",
      attrs: {
        rows: [
          { cells: ["甲", "乙"], spans: [{ rowspan: 2 }, null] },
          { cells: ["丙"] },
          { cells: ["丁", "戊"] },
        ],
        hasHeader: false,
      },
    },
  ],
});

function expectRectangle(state: EditorState, width: number, height: number): void {
  const map = TableMap.get(state.doc.child(0));
  expect(map.problems).toBeNull();
  expect([map.width, map.height]).toEqual([width, height]);
}

describe("矩形合并与跨度编辑", () => {
  it("2×2 合并保留富文本阅读顺序，拆分保留起始格内容，分别可撤销重做", () => {
    const original = stateOf(BODY_TABLE, rectangleSelection(0, 0, 1, 1));
    expect(mergeTableCells(original)).toBe(true);
    let merged = run(mergeTableCells, original)!;
    expectRectangle(merged, 2, 2);
    expect(cells(merged)).toEqual([["甲<br><strong>乙</strong><br>1<br>2"], []]);
    const cell = merged.doc.child(0).child(0).child(0);
    expect([cell.attrs.colspan, cell.attrs.rowspan]).toEqual([2, 2]);
    expect(at(merged)).toEqual([0, 0]);
    expect(run(undo, merged)!.doc.eq(original.doc)).toBe(true);
    expect(run(redo, run(undo, merged)!)!.doc.eq(merged.doc)).toBe(true);
    expect(stateOf(JSON.stringify(docToTree(codec, merged.doc))).doc.eq(merged.doc)).toBe(true);
    merged = merged.apply(closeHistory(merged.tr));
    expect(splitTableCell(merged)).toBe(true);
    const split = run(splitTableCell, merged)!;
    expectRectangle(split, 2, 2);
    expect(cells(split)).toEqual([
      ["甲<br><strong>乙</strong><br>1<br>2", ""],
      ["", ""],
    ]);
    expect(run(undo, split)!.doc.eq(merged.doc)).toBe(true);
    expect(run(redo, run(undo, split)!)!.doc.eq(split.doc)).toBe(true);
    expect(splitTableCell(stateOf(ONE, inCell(0, 0)))).toBe(false);
    expect(mergeTableCells(stateOf(BODY_TABLE, inCell(0, 0)))).toBe(false);
  });

  it("空格不添加多余分隔符，单行表头可合并但跨表头边界禁用", () => {
    const forbidden = stateOf(TABLE, rectangleSelection(0, 0, 1, 1));
    expect(mergeTableCells(forbidden)).toBe(false);
    expect(run(mergeTableCells, forbidden)).toBeNull();
    const header = run(mergeTableCells, stateOf(TABLE, rectangleSelection(0, 0, 0, 1)))!;
    expect(cells(header)).toEqual([["甲<br><strong>乙</strong>"], ["1", "2"]]);
    expectRectangle(header, 2, 2);
    const sparse = BODY_TABLE.replace('"1","2"', '"","2"');
    expect(cells(run(mergeTableCells, stateOf(sparse, rectangleSelection(0, 0, 1, 1)))!)).toEqual([
      ["甲<br><strong>乙</strong><br>2"],
      [],
    ]);
    const vertical = run(mergeTableCells, stateOf(BODY_TABLE, rectangleSelection(0, 0, 1, 0)))!;
    expect(toggleHeader(vertical)).toBe(false);
    const across = run(toggleHeader, forbidden)!;
    expect(across.selection).toBeInstanceOf(CellSelection);
    expect(across.doc.child(0).attrs.hasHeader).toBe(false);
    expect(run(toggleHeader, across)!.doc.child(0).attrs.hasHeader).toBe(true);
  });

  it("行列增删保持 rowspan 内容与矩形，定位逻辑列", () => {
    const original = stateOf(SPAN_TABLE, inCell(1, 0));
    const inserted = run(addRow(-1), original)!;
    expectRectangle(inserted, 2, 4);
    expect(inserted.doc.child(0).child(0).child(0).attrs.rowspan).toBe(3);
    expect(cells(inserted)).toEqual([["甲", "乙"], [""], ["丙"], ["丁", "戊"]]);
    expect(at(inserted)).toEqual([2, 0]);
    const removed = run(removeRow, stateOf(SPAN_TABLE, inCell(0, 0)))!;
    expectRectangle(removed, 2, 2);
    expect(cells(removed)).toEqual([
      ["甲", "丙"],
      ["丁", "戊"],
    ]);
    const extraColumn = run(addColumn(-1), original)!;
    expectRectangle(extraColumn, 3, 3);
    expect(cells(extraColumn)).toEqual([
      ["甲", "", "乙"],
      ["", "丙"],
      ["丁", "", "戊"],
    ]);
    expect(at(extraColumn)).toEqual([1, 1]);
    const deletedColumn = run(removeColumn, original)!;
    expectRectangle(deletedColumn, 1, 3);
    expect(cells(deletedColumn)).toEqual([["甲"], [], ["丁"]]);
    const horizontal = run(mergeTableCells, stateOf(BODY_TABLE, rectangleSelection(0, 0, 0, 1)))!;
    const shrunk = run(removeColumn, horizontal)!;
    expectRectangle(shrunk, 1, 2);
    expect(cells(shrunk)).toEqual([["甲<br><strong>乙</strong>"], ["2"]]);
  });

  it("Tab 走实际格，Enter 越过 rowspan，列对齐覆盖合并格", () => {
    let state = run(goToNextRow, stateOf(SPAN_TABLE, inCell(0, 0)))!;
    expect(at(state)).toEqual([2, 0]);
    expect(at(run(goToCell(-1), state)!)).toEqual([1, 0]);
    expect(at(run(goToCell(1), stateOf(SPAN_TABLE, inCell(0, 1)))!)).toEqual([1, 0]);
    state = run(goToCell(1), stateOf(SPAN_TABLE, inCell(2, 1)))!;
    expectRectangle(state, 2, 4);
    expect(at(state)).toEqual([3, 0]);
    const aligned = run(setColumnAlignment("right"), stateOf(SPAN_TABLE, inCell(1, 0)))!;
    expect(aligned.doc.child(0).child(0).child(0).attrs.align).toBeNull();
    for (let row = 0; row < 3; row++)
      expect(aligned.doc.child(0).child(row).lastChild!.attrs.align).toBe("right");
    const selected = stateOf(SPAN_TABLE, rectangleSelection(2, 1, 0, 0));
    expect(at(selected)).toEqual([2, 1]);
    const selectedAligned = run(setColumnAlignment("center"), selected)!;
    expect(selectedAligned.doc.child(0).child(0).child(0).attrs.align).toBeNull();
    expect(selectedAligned.doc.child(0).child(0).child(1).attrs.align).toBe("center");
    const spanAligned = run(setColumnAlignment("left"), stateOf(SPAN_TABLE, inCell(2, 0)))!;
    expect(spanAligned.doc.child(0).child(0).child(0).attrs.align).toBe("left");
  });
});
