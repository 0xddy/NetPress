import { EditorState, NodeSelection, TextSelection, type Transaction } from "prosemirror-state";
import type { Decoration } from "prosemirror-view";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { createCanvas } from "./create";
import { splitHeadingToParagraph, toggleTopLevelBlockSelection } from "./commands";
import { decorationsKey, decorationsPlugin, PLACEHOLDER } from "./decorations";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

function stateOf(json: string, plugins = [decorationsPlugin()]): EditorState {
  return EditorState.create({ doc: treeToDoc(codec, JSON.parse(json)), plugins });
}

function run(
  command: ReturnType<typeof splitHeadingToParagraph>,
  state: EditorState,
): EditorState | null {
  let next: EditorState | null = null;
  const handled = command(state, (tr: Transaction) => {
    next = state.apply(tr);
  });
  return handled ? next : null;
}

describe("标题末尾回车", () => {
  const doc = `{ "v": 1, "blocks": [ { "id": "h", "type": "core/heading", "attrs": { "text": "题目", "level": 2 } } ] }`;

  it("新块是段落", () => {
    const state = stateOf(doc);
    const end = state.doc.child(0).nodeSize - 1; // 标题内容末尾
    const atEnd = state.apply(state.tr.setSelection(TextSelection.create(state.doc, end)));
    const next = run(splitHeadingToParagraph(schema), atEnd);
    expect(next).not.toBeNull();
    const tree = docToTree(codec, next!.doc);
    expect(tree.blocks.map((b) => b.type)).toEqual(["core/heading", "core/paragraph"]);
    expect(tree.blocks[0]!.attrs!.text).toBe("题目");
  });

  it("光标不在末尾时交给缺省行为", () => {
    const state = stateOf(doc);
    const middle = state.apply(state.tr.setSelection(TextSelection.create(state.doc, 2)));
    expect(run(splitHeadingToParagraph(schema), middle)).toBeNull();
  });

  it("段落里不管", () => {
    const state = stateOf(
      `{ "v": 1, "blocks": [ { "id": "p", "type": "core/paragraph", "attrs": { "text": "一段" } } ] }`,
    );
    const end = state.apply(state.tr.setSelection(TextSelection.create(state.doc, 3)));
    expect(run(splitHeadingToParagraph(schema), end)).toBeNull();
  });
});

describe("Esc 选中顶层区块", () => {
  it("从文字选中整块，再按一次回到文字", () => {
    const state = stateOf(
      `{ "v": 1, "blocks": [ { "id": "p", "type": "core/paragraph", "attrs": { "text": "一段" } }, { "id": "q", "type": "core/paragraph", "attrs": { "text": "两段" } } ] }`,
    );
    const inSecond = state.apply(
      state.tr.setSelection(TextSelection.create(state.doc, state.doc.child(0).nodeSize + 2)),
    );
    const selected = run(toggleTopLevelBlockSelection(), inSecond)!;
    expect(selected.selection).toBeInstanceOf(NodeSelection);
    expect((selected.selection as NodeSelection).node.textContent).toBe("两段");
    const back = run(toggleTopLevelBlockSelection(), selected)!;
    expect(back.selection).toBeInstanceOf(TextSelection);
    expect(back.selection.$from.parent.textContent).toBe("两段");
  });
});

function classesOf(decorations: readonly Decoration[]): string {
  return decorations
    .map((d) => {
      // Decoration.type 不在公开类型里：节点装饰的属性挂在它上面
      const type = (d as unknown as { type: { attrs?: Record<string, string> } }).type;
      return `${type.attrs?.class ?? ""} ${type.attrs?.["data-placeholder"] ?? ""}`;
    })
    .join(" ");
}

describe("装饰", () => {
  it("唯一的空段落带占位，光标所在块带选中态", () => {
    const state = stateOf(`{ "v": 1, "blocks": [] }`);
    const found = decorationsKey.getState(state)!.find();
    expect(found).toHaveLength(1);
    const classes = classesOf(found);
    expect(classes).toContain("npe-selected");
    expect(classes).toContain("npe-empty");
    expect(classes).toContain(PLACEHOLDER);
  });

  it("每个空段落都带占位（同 WordPress），有字的块不带", () => {
    const state = stateOf(
      `{ "v": 1, "blocks": [ { "id": "p", "type": "core/paragraph", "attrs": { "text": "一段" } }, { "id": "e", "type": "core/paragraph" } ] }`,
    );
    // 光标缺省在第一块：第一块选中；空段落不管光标在不在都有占位
    const found = decorationsKey.getState(state)!.find();
    expect(classesOf(found)).toContain("npe-selected");
    expect(classesOf(found)).toContain("npe-empty");
    expect(classesOf(found)).toContain(PLACEHOLDER);
    // 有字的那一块上没有占位
    const first = found.find((decoration) => decoration.from === 0)!;
    expect(classesOf([first])).not.toContain("npe-empty");
    const end = state.apply(
      state.tr.setSelection(TextSelection.create(state.doc, state.doc.content.size - 1)),
    );
    expect(classesOf(decorationsKey.getState(end)!.find())).toContain("npe-empty");
  });

  it("节点名映射", () => {
    expect(nodeName("core/paragraph")).toBe("core_paragraph");
  });
});

it("Markdown 源码回车连续换行，继续编辑与重开仍保留同一源码块", () => {
  const element = document.createElement("div");
  document.body.appendChild(element);
  const canvas = createCanvas(element, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{ id: "md", type: "core/markdown", attrs: { source: "# 开始" } }] },
  });
  try {
    const view = canvas.view;
    view.dispatch(view.state.tr.setSelection(TextSelection.atEnd(view.state.doc)));
    const enter = () => {
      const event = new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true });
      expect(view.someProp("handleKeyDown", (handler) => handler(view, event))).toBe(true);
    };
    enter();
    enter();
    view.dispatch(view.state.tr.insertText("  <tag> &amp;"));
    const source = "# 开始\n\n  <tag> &amp;";
    expect(canvas.getTree().blocks).toEqual([
      { id: "md", type: "core/markdown", attrs: { source } },
    ]);
    canvas.setTree(canvas.getTree());
    expect(view.state.doc.firstChild!.textContent).toBe(source);
    view.dispatch(view.state.tr.setSelection(TextSelection.atEnd(view.state.doc)));
    enter();
    view.dispatch(view.state.tr.insertText("继续"));
    expect(canvas.getTree().blocks[0]!.attrs!.source).toBe(source + "\n继续");
    expect(view.dom.querySelector("pre[data-np-markdown] > code")!.textContent).toBe(
      source + "\n继续",
    );
  } finally {
    canvas.destroy();
    element.remove();
  }
});
