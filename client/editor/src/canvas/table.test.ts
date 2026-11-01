import { history, undo, redo } from "prosemirror-history";
import { DOMParser, type Node } from "prosemirror-model";
import {
  EditorState,
  NodeSelection,
  TextSelection,
  type Command,
  type Selection,
  type Transaction,
} from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { insertBlock } from "./blocks";
import {
  TABLE_NODE,
  addColumn,
  addRow,
  goToCell,
  goToNextRow,
  removeColumn,
  removeRow,
  setColumnAlignment,
  tableAt,
  tableKeymap,
  toggleHeader,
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
  it("rows 顺序、富文本与表头往返字节相同", () => {
    const tree = JSON.parse(TABLE) as unknown;
    const doc = treeToDoc(codec, tree as never);
    expect(JSON.stringify(docToTree(codec, doc))).toBe(JSON.stringify(tree));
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
  it("新建表格是 2×2，光标在第一格", () => {
    const next = run(
      insertBlock(codec, definitions.get("core/table")!),
      stateOf(`{"v":1,"blocks":[]}`),
    )!;
    expect(cells(next)).toEqual([
      ["", ""],
      ["", ""],
    ]);
    expect(at(next)).toEqual([0, 0]);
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
