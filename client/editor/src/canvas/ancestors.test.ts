import { describe, expect, it } from "vitest";
import { EditorState, NodeSelection } from "prosemirror-state";
import { history, undo, redo } from "prosemirror-history";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { createCodec, treeToDoc } from "../serialize/json";
import { ancestorPlugin, allowsAncestor } from "./ancestors";

describe("术语模板的原生祖先约束", () => {
  it("允许跨容器编辑和历史，拒绝移出查询或非法粘贴，同时保留导入的孤立块", () => {
    const schema = buildSchema(CORE_BLOCKS);
    const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));
    const doc = treeToDoc(codec, {
      v: 1,
      blocks: [
        {
          id: "query",
          type: "core/terms-query",
          children: [
            {
              id: "group",
              type: "core/group",
              children: [
                {
                  id: "template",
                  type: "core/term-template",
                  children: [{ id: "name", type: "core/term-name" }],
                },
              ],
            },
          ],
        },
        {
          id: "orphan",
          type: "core/term-template",
          children: [{ id: "old-name", type: "core/term-name" }],
        },
        { id: "text", type: "core/paragraph", attrs: { text: "既有正文" } },
      ],
    });
    let state = EditorState.create({ doc, plugins: [history(), ancestorPlugin()] });
    const position = (id: string) => {
      let result = -1;
      state.doc.descendants((node, pos) => {
        if (node.attrs.id === id) result = pos;
      });
      return result;
    };
    const apply = (tr: typeof state.tr) => {
      state = state.apply(tr);
    };
    const template = state.doc.nodeAt(position("template"))!;
    expect(allowsAncestor(state.doc, position("template"), template.type)).toBe(true);
    expect(allowsAncestor(state.doc, state.doc.content.size, template.type)).toBe(false);
    const original = state.doc;
    let tr = state.tr.delete(position("template"), position("template") + template.nodeSize);
    tr = tr.insert(tr.doc.content.size, template);
    apply(tr);
    expect(state.doc).toBe(original);
    apply(
      state.tr.insert(
        state.doc.content.size,
        template.type.create({ id: "pasted-invalid" }, template.content),
      ),
    );
    expect(state.doc).toBe(original);
    // 复制整个合法查询保有祖先，模板可在其内任意容器下嵌套。
    const query = state.doc.firstChild!;
    apply(
      state.tr.insert(
        state.doc.content.size,
        query.type.create({ ...query.attrs, id: "query-copy" }, query.content),
      ),
    );
    expect(state.doc.childCount).toBe(4);
    expect(undo(state, apply)).toBe(true);
    expect(state.doc.eq(original)).toBe(true);
    expect(redo(state, apply)).toBe(true);
    expect(state.doc.childCount).toBe(4);
    apply(state.tr.insertText("继续", position("text") + 1));
    expect(state.doc.nodeAt(position("text"))!.textContent).toBe("继续既有正文");
    // 已存在的非法导入结构不会阻止编辑自身样式或其余正文。
    apply(state.tr.setNodeAttribute(position("orphan"), "className", "kept"));
    expect(state.doc.nodeAt(position("orphan"))!.attrs.className).toBe("kept");
    apply(
      state.tr.setSelection(NodeSelection.create(state.doc, position("orphan"))).deleteSelection(),
    );
    expect(position("orphan")).toBe(-1);
    expect(schema.nodes[nodeName("core/term-template")]!.spec.ancestor).toEqual([
      nodeName("core/terms-query"),
    ]);
  });
});
