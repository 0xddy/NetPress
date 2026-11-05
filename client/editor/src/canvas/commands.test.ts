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

it("原生定位后的回车和列表退格使用最新文字选区，并能一次撤销", () => {
  const element = document.createElement("div");
  document.body.appendChild(element);
  const canvas = createCanvas(element, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{ id: "body", type: "core/paragraph", attrs: { text: "正文-BODY" } }] },
  });
  const view = canvas.view;
  const positionInDOM = (text: globalThis.Node, offset: number) => {
    const range = document.createRange();
    range.setStart(text, offset);
    range.collapse(true);
    const selection = document.getSelection()!;
    selection.removeAllRanges();
    selection.addRange(range);
  };
  const key = (name: string, keyCode: number, ctrlKey = false) => {
    const event = new KeyboardEvent("keydown", {
      key: name,
      keyCode,
      ctrlKey,
      bubbles: true,
      cancelable: true,
    });
    view.dom.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
  };
  try {
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3)));
    view.focus();
    const paragraph = view.dom.querySelector("p")!;
    // 浏览器先完成 Home/End 的原生定位，selectionchange 尚未交付时紧接编辑按键。
    positionInDOM(paragraph.firstChild!, paragraph.textContent!.length);
    key("Enter", 13);
    expect(canvas.getTree().blocks.map((block) => block.type)).toEqual([
      "core/paragraph",
      "core/paragraph",
    ]);
    expect(canvas.getTree().blocks.map((block) => block.attrs?.text ?? "")).toEqual([
      "正文-BODY",
      "",
    ]);
    key("z", 90, true);
    expect(canvas.getTree().blocks).toEqual([
      { id: "body", type: "core/paragraph", attrs: { text: "正文-BODY" } },
    ]);

    canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "list",
          type: "core/list",
          children: [
            { id: "a", type: "core/list-item", attrs: { text: "A-item" } },
            { id: "b", type: "core/list-item", attrs: { text: "B-item" } },
            { id: "c", type: "core/list-item", attrs: { text: "C-item" } },
          ],
        },
      ],
    });
    let second = -1;
    view.state.doc.descendants((node, pos) => {
      if (node.type.name === nodeName("core/list-item") && node.attrs.id === "b") second = pos;
    });
    expect(second).toBeGreaterThan(0);
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, second + 5)));
    view.focus();
    positionInDOM(view.dom.querySelectorAll("li > p")[1]!.firstChild!, 0);
    key("Backspace", 8);
    expect(view.state.doc.firstChild!.firstChild!.textContent).toBe("A-itemB-item");
    expect(view.state.doc.firstChild!.firstChild!.childCount).toBe(1);
    expect(
      canvas.getTree().blocks[0]!.children!.map((item) => [item.id, item.attrs?.text]),
    ).toEqual([
      ["a", "A-itemB-item"],
      ["c", "C-item"],
    ]);
    key("z", 90, true);
    expect(
      canvas.getTree().blocks[0]!.children!.map((item) => [item.id, item.attrs?.text]),
    ).toEqual([
      ["a", "A-item"],
      ["b", "B-item"],
      ["c", "C-item"],
    ]);

    canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "quote",
          type: "core/quote",
          attrs: { allowedBlocks: ["core/heading"] },
          children: [
            {
              id: "old-list",
              type: "core/list",
              children: [
                { id: "old-item", type: "core/list-item", attrs: { text: "允许编辑既有列表" } },
              ],
            },
          ],
        },
      ],
    });
    let textStart = -1;
    view.state.doc.descendants((node, pos) => {
      if (node.type.name === nodeName("core/paragraph") && node.textContent === "允许编辑既有列表")
        textStart = pos + 1;
    });
    expect(textStart).toBeGreaterThan(0);
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, textStart)));
    view.focus();
    const oldText = view.dom.querySelector("li > p")!;
    positionInDOM(oldText.firstChild!, oldText.textContent!.length);
    key("Enter", 13);
    expect(view.state.doc.firstChild!.firstChild!.childCount).toBe(2);
    key("z", 90, true);
    expect(view.state.doc.firstChild!.firstChild!.childCount).toBe(1);
    const protectedDoc = view.state.doc;
    const forbidden = view.state.tr.insert(
      protectedDoc.firstChild!.nodeSize - 1,
      view.state.schema.nodes[nodeName("core/paragraph")]!.create(
        null,
        view.state.schema.text("不可新增的直接段落"),
      ),
    );
    expect(forbidden.docChanged).toBe(true);
    view.dispatch(forbidden);
    expect(view.state.doc).toBe(protectedDoc);
  } finally {
    canvas.destroy();
    element.remove();
  }
});

it("原生选区同步保留整块导航与输入法合成边界", () => {
  const element = document.createElement("div");
  document.body.appendChild(element);
  const canvas = createCanvas(element, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{ id: "p", type: "core/paragraph", attrs: { text: "正文" } }] },
  });
  const view = canvas.view;
  const toEndInDOM = () => {
    const range = document.createRange();
    range.selectNodeContents(view.dom.querySelector("p")!);
    range.collapse(false);
    const selection = document.getSelection()!;
    selection.removeAllRanges();
    selection.addRange(range);
  };
  try {
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    view.focus();
    view.dom.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Escape", keyCode: 27, bubbles: true, cancelable: true }),
    );
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(view.dom.classList.contains("is-navigation-mode")).toBe(true);
    view.dom.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Enter", keyCode: 13, bubbles: true, cancelable: true }),
    );
    expect(view.state.doc.childCount).toBe(1);
    expect(view.state.selection).toBeInstanceOf(TextSelection);

    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    view.focus();
    view.dom.dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true, data: "中" }));
    expect(view.composing).toBe(true);
    toEndInDOM();
    const before = view.state;
    view.dom.dispatchEvent(
      new KeyboardEvent("keydown", {
        key: "Enter",
        keyCode: 13,
        isComposing: true,
        bubbles: true,
        cancelable: true,
      }),
    );
    expect(view.state).toBe(before);
    expect(view.state.doc.textContent).toBe("正文");
    view.dom.dispatchEvent(new CompositionEvent("compositionend", { bubbles: true, data: "中" }));
  } finally {
    canvas.destroy();
    element.remove();
  }
});
