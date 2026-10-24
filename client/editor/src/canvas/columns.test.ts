import { EditorState, NodeSelection, TextSelection } from "prosemirror-state";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec, treeToDoc } from "../serialize/json";
import { COLUMNS_PRESETS, applyColumnsPreset, columnsAt, currentPreset } from "./columns";
import { idsPlugin } from "./create";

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
    plugins: [idsPlugin()],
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
  it("没填宽度的两栏算「两栏均分」；填了宽度按宽度匹配", () => {
    const state = selected(TWO);
    expect(currentPreset(state.doc.child(0))?.id).toBe("50-50");
    const after = run(state, "33-67");
    expect(currentPreset(after.doc.child(0))?.id).toBe("33-67");
    expect(widthsOf(after)).toEqual(["33.33%", "66.67%"]);
    expect(after.selection).toBeInstanceOf(NodeSelection);
  });

  it("两栏换三栏：加一栏空栏，原栏的 id 不变", () => {
    const three = run(selected(TWO), "33-33-33");
    const columns = three.doc.child(0);
    expect(columns.childCount).toBe(3);
    expect(columns.child(2).textContent).toBe("");
    expect(columns.child(0).attrs.id).toBe("c1");
    expect(widthsOf(three)).toEqual(["33.33%", "33.33%", "33.33%"]);
  });

  it("三栏换两栏：第三栏的内容并进第二栏", () => {
    const two = run(selected(THREE), "50-50");
    const columns = two.doc.child(0);
    expect(columns.childCount).toBe(2);
    expect(columns.child(1).childCount).toBe(2);
    expect(columns.child(1).textContent).toBe("中右");
    expect(widthsOf(two)).toEqual(["50%", "50%"]);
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
