import { EditorState, NodeSelection, TextSelection } from "prosemirror-state";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { createCodec, treeToDoc } from "../serialize/json";
import { indentListItem, outdentListItem, setListOrdered } from "./lists";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

const LIST = `{"v":1,"blocks":[{"id":"l","type":"core/list","children":[
  {"id":"i1","type":"core/list-item","attrs":{"text":"一"}},
  {"id":"i2","type":"core/list-item","attrs":{"text":"二"}}]}]}`;

/** 光标在第二项的文字里。 */
function state() {
  const doc = treeToDoc(codec, JSON.parse(LIST));
  // list(0) > item1(1) > p(2) 一(3) /p(4) /item1(5) > item2(6) > p(7) 二(8)
  return EditorState.create({ doc, selection: TextSelection.create(doc, 8) });
}

function apply(s: EditorState, command: (st: EditorState, d: (tr: never) => void) => boolean) {
  let next: EditorState | null = null;
  const ok = command(s, ((tr: never) => (next = s.apply(tr))) as never);
  return { ok, state: next ?? s };
}

describe("列表的工具栏命令", () => {
  it("有序 / 无序切换只改属性；已是该类型时不可用", () => {
    const s = state();
    expect(apply(s, setListOrdered(codec, false) as never).ok).toBe(false);
    const { ok, state: next } = apply(s, setListOrdered(codec, true) as never);
    expect(ok).toBe(true);
    expect(next.doc.child(0).attrs.ordered).toBe(true);
    expect(next.doc.child(0).childCount).toBe(2);
    expect(next.doc.child(0).textContent).toBe("一二");
  });

  it("缩进把第二项变成第一项的子列表；再减少缩进回来", () => {
    const s = state();
    const { ok, state: nested } = apply(s, indentListItem(codec) as never);
    expect(ok).toBe(true);
    const list = nested.doc.child(0);
    expect(list.childCount).toBe(1);
    const first = list.child(0);
    expect(first.childCount).toBe(2);
    expect(first.child(1).type.name).toBe(nodeName("core/list"));
    expect(first.child(1).textContent).toBe("二");

    const { ok: back, state: flat } = apply(nested, outdentListItem(codec) as never);
    expect(back).toBe(true);
    expect(flat.doc.child(0).childCount).toBe(2);
  });

  it("第一项不能再缩进；顶层项不能再减少缩进", () => {
    const doc = treeToDoc(codec, JSON.parse(LIST));
    const first = EditorState.create({ doc, selection: TextSelection.create(doc, 3) });
    expect(indentListItem(codec)(first)).toBe(false);
    expect(outdentListItem(codec)(first)).toBe(false);
  });

  it("减少嵌套父列表的缩进保留全部子项与相邻行，选中末个移出的项", () => {
    const doc = treeToDoc(codec, {
      v: 1,
      blocks: [
        {
          id: "outer",
          type: "core/list",
          children: [
            {
              id: "parent",
              type: "core/list-item",
              attrs: { text: "父" },
              children: [
                {
                  id: "nested",
                  type: "core/list",
                  children: [
                    { id: "a", type: "core/list-item", attrs: { text: "甲" } },
                    { id: "b", type: "core/list-item", attrs: { text: "乙" } },
                  ],
                },
              ],
            },
            { id: "last", type: "core/list-item", attrs: { text: "后" } },
          ],
        },
      ],
    });
    let pos = -1;
    doc.descendants((node, start) => {
      if (node.attrs.id === "nested") pos = start;
    });
    const selected = EditorState.create({ doc, selection: NodeSelection.create(doc, pos) });
    const flat = apply(selected, outdentListItem(codec) as never);
    expect(flat.ok).toBe(true);
    expect(flat.state.doc.firstChild!.content.content.map((node) => node.attrs.id)).toEqual([
      "parent",
      "a",
      "b",
      "last",
    ]);
    expect((flat.state.selection as NodeSelection).node.attrs.id).toBe("b");
  });
});
