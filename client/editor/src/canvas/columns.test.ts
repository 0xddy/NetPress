import { h, render } from "preact";
import { act } from "preact/test-utils";
import { closeHistory, history, undo } from "prosemirror-history";
import { ColumnsSettingsPanel } from "../inspector/ColumnsSettingsPanel";
import { createStore } from "../ui/store";
import { findById } from "../serialize/ids";
import { EditorState, NodeSelection, TextSelection } from "prosemirror-state";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { BINDINGS_ATTR, buildSchema } from "../schema/schema";
import { createCodec, treeToDoc } from "../serialize/json";
import { COLUMNS_PRESETS, applyColumnsPreset, columnsAt, currentPreset, setColumnsCount, setColumnsVerticalAlignment } from "./columns";
import { createCanvas, idsPlugin } from "./create";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

const TWO = `{"v":1,"blocks":[{"id":"c","type":"core/columns","children":[
  {"id":"c1","type":"core/column","children":[{"id":"p1","type":"core/paragraph","attrs":{"text":"左"}}]},
  {"id":"c2","type":"core/column","children":[{"id":"p2","type":"core/paragraph","attrs":{"text":"右"}}]}]}]}`;

const THREE = `{"v":1,"blocks":[{"id":"c","type":"core/columns","children":[
  {"id":"c1","type":"core/column","attrs":{"width":"33.33%"},"children":[{"id":"p1","type":"core/paragraph","attrs":{"text":"左"}}]},
  {"id":"c2","type":"core/column","attrs":{"width":"33.33%"},"children":[{"id":"p2","type":"core/paragraph","attrs":{"text":"中"}}]},
  {"id":"c3","type":"core/column","attrs":{"width":"33.33%"},"children":[{"id":"p3","type":"core/paragraph","attrs":{"text":"右"}}]}]}]}`;

/** 整块选中多列。 */
function selected(json: string): EditorState {
  const doc = treeToDoc(codec, JSON.parse(json));
  return EditorState.create({
    doc,
    plugins: [idsPlugin(), history()],
    selection: NodeSelection.create(doc, 0),
  });
}

function preset(id: string) {
  return COLUMNS_PRESETS.find((p) => p.id === id)!;
}

function run(state: EditorState, id: string): EditorState {
  let next: EditorState | null = null;
  expect(applyColumnsPreset(codec, preset(id))(state, (tr) => (next = state.apply(tr)))).toBe(true);
  return next!;
}

function widthsOf(state: EditorState): unknown[] {
  const widths: unknown[] = [];
  state.doc.child(0).forEach((c) => widths.push(c.attrs.width));
  return widths;
}

describe("多列的布局预设", () => {
  it("增减栏数保留显式宽度的比例、隐式宽度和已输入的正文", () => {
    const resize = (state: EditorState, count: number) => {
      let next = state;
      expect(setColumnsCount(codec, count)(state, tr => { next = state.apply(tr); })).toBe(true);
      return next;
    };
    const sized = run(selected(TWO), "33-67");
    const added = resize(sized, 3);
    expect(widthsOf(added)).toEqual(["22.22%", "44.45%", "33.33%"]);
    expect(widthsOf(resize(added, 2))).toEqual(widthsOf(sized));
    expect(widthsOf(resize(selected(TWO), 3))).toEqual(["", "", ""]);
    expect(resize(sized, 1).doc.textContent).toBe("左右");
  });

  it("父级对齐应用到各栏，单栏覆盖时保留同级栏的设置和选区", () => {
    let state = selected(TWO);
    const apply = (value: string) => {
      expect(setColumnsVerticalAlignment(value)(state, tr => { state = state.apply(tr); })).toBe(true);
    };
    apply("bottom");
    const parent = state.doc.child(0);
    expect([parent, parent.child(0), parent.child(1)].map(node => node.attrs.verticalAlign))
      .toEqual(["bottom", "bottom", "bottom"]);
    state = state.apply(state.tr.setSelection(NodeSelection.create(state.doc, 1)));
    apply("stretch");
    const updated = state.doc.child(0);
    expect([updated, updated.child(0), updated.child(1)].map(node => node.attrs.verticalAlign))
      .toEqual([null, "stretch", "bottom"]);
    expect(state.selection).toBeInstanceOf(NodeSelection);
    expect(state.selection.from).toBe(1);
  });

  it("没填宽度的两栏算「两栏均分」；填了宽度按宽度匹配", () => {
    const state = selected(TWO);
    expect(currentPreset(state.doc.child(0))?.id).toBe("50-50");
    const after = run(state, "33-67");
    expect(currentPreset(after.doc.child(0))?.id).toBe("33-67");
    expect(widthsOf(after)).toEqual(["33.33%", "66.67%"]);
    expect(after.selection).toBeInstanceOf(NodeSelection);
  });

  it("两栏换三栏：加一栏空栏，原栏的 id 不变", async () => {
    const three = run(selected(TWO), "33-33-33");
    const columns = three.doc.child(0);
    expect(columns.childCount).toBe(3);
    expect(columns.child(2).textContent).toBe("");
    expect(columns.child(0).attrs.id).toBe("c1");
    expect(widthsOf(three)).toEqual(["33.33%", "33.33%", "33.33%"]);
    const host = document.createElement("div"), ui = document.createElement("div");
    document.body.append(host, ui);
    const canvas = createCanvas(host, { definitions: CORE_BLOCKS, tree: JSON.parse(TWO) });
    const store = createStore(canvas, null);
    const select = (id: string) => {
      const found = findById(canvas.view.state.doc, id)!;
      canvas.view.dispatch(canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, found.pos)));
    };
    const show = async () => act(() => {
      const node = canvas.view.state.selection instanceof NodeSelection ? canvas.view.state.selection.node : canvas.view.state.doc.firstChild!;
      render(h(ColumnsSettingsPanel, { store, node, definition: definitionsFor(node.type.name), prefix: "cols", announce: () => {} }), ui);
    });
    const definitionsFor = (name: string) => CORE_BLOCKS.find(item => item.name.replace("/", "_") === name)!;
    const input = async (selector: string, value: string) => {
      await act(() => {
        const element = ui.querySelector<HTMLInputElement>(selector)!;
        element.value = value;
        element.dispatchEvent(new Event("input", { bubbles: true }));
      });
      await show();
    };
    try {
      select("c");
      await show();
      await input('input[type="number"]', "6");
      expect(canvas.view.state.doc.firstChild!.childCount).toBe(6);
      const ids = Array.from({ length: 6 }, (_, index) => canvas.view.state.doc.firstChild!.child(index).attrs.id);
      expect(new Set(ids).size).toBe(6);
      expect(ids.every(Boolean)).toBe(true);
      await input('input[type="number"]', "1");
      expect(canvas.view.state.doc.firstChild!.firstChild!.textContent).toBe("左右");
      undo(canvas.view.state, canvas.view.dispatch);
      expect(canvas.view.state.doc.firstChild!.childCount).toBe(6);
      select("c1");
      await show();
      for (const unit of ["px", "%", "em", "rem", "vw", "vh"]) {
        await act(() => {
          const element = ui.querySelector<HTMLSelectElement>('.npe-layout__unit select')!;
          element.value = unit;
          element.dispatchEvent(new Event("change", { bubbles: true }));
        });
        await show();
        await input('.npe-layout__unit input', "24");
        expect(findById(canvas.view.state.doc, "c1")!.node.attrs.width).toBe(`24${unit}`);
      }
      const alignments = ui.querySelectorAll<HTMLInputElement>('input[type="radio"][name="cols-vertical-align"]');
      expect([...alignments].map(element => element.value)).toEqual(["top", "center", "bottom", "stretch"]);
      for (const value of ["center", "bottom", "top", "stretch"]) {
        await act(() => {
          const element = ui.querySelector<HTMLInputElement>(`input[name="cols-vertical-align"][value="${value}"]`)!;
          expect(element.disabled).toBe(false);
          element.click();
        });
        await show();
        expect(findById(canvas.view.state.doc, "c1")!.node.attrs.verticalAlign).toBe(value);
        expect(ui.querySelector<HTMLInputElement>(`input[name="cols-vertical-align"][value="${value}"]`)!.checked).toBe(true);
      }
      await show();
      const stale = ui.querySelector<HTMLInputElement>('.npe-layout__unit input')!;
      const before = canvas.view.state.doc;
      canvas.view.setProps({ editable: () => false });
      await act(() => { stale.value = "99"; stale.dispatchEvent(new Event("input", { bubbles: true })); });
      expect(canvas.view.state.doc.eq(before)).toBe(true);
    } finally {
      await act(() => render(null, ui));
      canvas.view.destroy(); host.remove(); ui.remove();
    }
  });

  it("三栏换两栏：第三栏的内容并进第二栏", () => {
    const two = run(selected(THREE), "50-50");
    const columns = two.doc.child(0);
    expect(columns.childCount).toBe(2);
    expect(columns.child(1).childCount).toBe(2);
    expect(columns.child(1).textContent).toBe("中右");
    expect(widthsOf(two)).toEqual(["50%", "50%"]);
    const source = selected(THREE);
    const single = { id: "single", label: "single", widths: ["100%"] };
    let one = source;
    applyColumnsPreset(codec, single)(source, tr => { one = source.apply(closeHistory(tr)); });
    expect(one.doc.firstChild!.childCount).toBe(1);
    expect(one.doc.firstChild!.firstChild!.textContent).toBe("左中右");
    expect(one.doc.firstChild!.firstChild!.attrs.id).toBe("c1");
    let restored = one;
    undo(one, tr => { restored = one.apply(tr); });
    expect(restored.doc.eq(source.doc)).toBe(true);
    expect(applyColumnsPreset(codec, { ...single, widths: [] })(source)).toBe(false);
    expect(applyColumnsPreset(codec, { ...single, widths: Array<string>(7).fill("14%") })(source)).toBe(false);
    const bound = source.apply(source.tr.setNodeMarkup(1, undefined, { ...source.doc.firstChild!.firstChild!.attrs, [BINDINGS_ATTR]: { width: { source: "test" } } }));
    expect(applyColumnsPreset(codec, single)(bound)).toBe(false);
    let lastPos = 1;
    for (let i = 0; i < 2; i++) lastPos += source.doc.firstChild!.child(i).nodeSize;
    const locked = source.apply(source.tr.setNodeMarkup(lastPos, undefined, { ...source.doc.nodeAt(lastPos)!.attrs, lock: { remove: true } }));
    expect(applyColumnsPreset(codec, single)(locked)).toBe(false);
  });

  it("光标在栏里也找得到多列；不在多列里时命令不可用", () => {
    const doc = treeToDoc(codec, JSON.parse(TWO));
    const inside = EditorState.create({ doc, selection: TextSelection.create(doc, 3) });
    expect(columnsAt(codec, inside)?.pos).toBe(0);
    expect(applyColumnsPreset(codec, preset("50-50"))(inside)).toBe(true);
    const plain = EditorState.create({
      doc: treeToDoc(codec, {
        v: 1,
        blocks: [{ id: "p", type: "core/paragraph", attrs: { text: "x" } }],
      }),
    });
    expect(columnsAt(codec, plain)).toBeNull();
    expect(applyColumnsPreset(codec, preset("50-50"))(plain)).toBe(false);
  });
});
