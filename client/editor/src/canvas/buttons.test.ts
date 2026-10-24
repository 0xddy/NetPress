import { EditorState, NodeSelection, TextSelection } from "prosemirror-state";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { createCodec, treeToDoc } from "../serialize/json";
import { addButton } from "./buttons";
import { createBlockNode } from "./blocks";

const schema = buildSchema(CORE_BLOCKS);
const definitions = indexDefinitions(CORE_BLOCKS);
const codec = createCodec(schema, definitions);

const ONE = `{"v":1,"blocks":[{"id":"bs","type":"core/buttons","children":[
  {"id":"b1","type":"core/button","attrs":{"text":"去看看","url":"https://x"}}]}]}`;

describe("按钮组", () => {
  it("新建的按钮组带一个空按钮", () => {
    const node = createBlockNode(codec, definitions.get("core/buttons")!)!;
    expect(node.childCount).toBe(1);
    expect(node.child(0).type.name).toBe(nodeName("core/button"));
  });

  it("光标在按钮里：在它后面加一个空按钮，光标进新按钮", () => {
    const doc = treeToDoc(codec, JSON.parse(ONE));
    // buttons(0) > button(1) 去(2)…
    const state = EditorState.create({ doc, selection: TextSelection.create(doc, 3) });
    let next: EditorState | null = null;
    expect(addButton(codec)(state, (tr) => (next = state.apply(tr)))).toBe(true);
    const buttons = next!.doc.child(0);
    expect(buttons.childCount).toBe(2);
    expect(buttons.child(1).textContent).toBe("");
    expect(next!.selection.$from.parent.type.name).toBe(nodeName("core/button"));
    expect(next!.selection.$from.index(0)).toBe(0);
    expect(next!.selection.$from.index(1)).toBe(1);
  });

  it("选中整个按钮组：加在末尾", () => {
    const doc = treeToDoc(codec, JSON.parse(ONE));
    const state = EditorState.create({ doc, selection: NodeSelection.create(doc, 0) });
    let next: EditorState | null = null;
    expect(addButton(codec)(state, (tr) => (next = state.apply(tr)))).toBe(true);
    expect(next!.doc.child(0).childCount).toBe(2);
    expect(next!.doc.child(0).child(0).textContent).toBe("去看看");
  });

  it("不在按钮组里时不可用", () => {
    const doc = treeToDoc(codec, {
      v: 1,
      blocks: [{ id: "p", type: "core/paragraph", attrs: { text: "x" } }],
    });
    expect(addButton(codec)(EditorState.create({ doc }))).toBe(false);
  });
});
