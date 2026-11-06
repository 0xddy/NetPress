import { enterDesignEditing } from "./editing-mode";
import { attachNote, clearNote, mapNoteAnchor, noteIds, type NoteAnchor } from "./editor-notes";
import { createStore } from "../ui/store";
import { EditorState, Plugin, NodeSelection, TextSelection, type Transaction } from "prosemirror-state";
import type { Decoration } from "prosemirror-view";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { createCanvas } from "./create";
import { splitHeadingToParagraph, toggleTopLevelBlockSelection } from "./commands";
import { decorationsKey, decorationsPlugin, PLACEHOLDER } from "./decorations";
import { SiblingSelection } from "./block-selection";
import { undo } from "prosemirror-history";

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

    // 点击既有列表时，DOM 文字光标可能先于 PM 的整块选区更新；外层限制不能吞掉 Enter。
    canvas.setTree({ v: 1, blocks: [
      { id: "outside", type: "core/paragraph", attrs: { text: "引用外正文" } },
      { id: "limited", type: "core/quote", attrs: { allowedBlocks: ["core/paragraph"] }, children: [
        { id: "existing-heading", type: "core/heading", attrs: { text: "既有标题", level: 3 } },
        { id: "existing-code", type: "core/code", attrs: { text: "已有代码" } },
        { id: "existing-list", type: "core/list", children: [
          { id: "existing-item", type: "core/list-item", attrs: { text: "孙级列表项" } },
        ] },
      ] },
    ] });
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    view.focus();
    const limitedText = view.dom.querySelector("li > p")!;
    positionInDOM(limitedText.firstChild!, limitedText.textContent!.length);
    const limitedBefore = canvas.getTree();
    key("Enter", 13);
    const limitedAfter = canvas.getTree();
    expect(limitedAfter.blocks.find(block => block.id === "limited")?.children?.find(block => block.id === "existing-list")?.children).toHaveLength(2);
    expect(limitedAfter.blocks).toHaveLength(2);
    expect(limitedAfter.blocks[1]!.children!.slice(0, 2)).toEqual(limitedBefore.blocks[1]!.children!.slice(0, 2));
    key("z", 90, true);
    expect(canvas.getTree()).toEqual(limitedBefore);

    // 快捷键只消费真正适用的范围；NBSP 保留格式，成组保留身份且一步撤销。
    canvas.setTree({ v: 1, blocks: [
      { id: "shortcut-a", type: "core/paragraph", attrs: { text: "甲" } },
      { id: "shortcut-b", type: "core/paragraph", attrs: { text: "乙" } },
    ] });
    view.focus();
    const shortcut = (name: string, shiftKey = false) => {
      const event = new KeyboardEvent("keydown", { key: name, code: name === " " ? "Space" : "KeyG", ctrlKey: true, shiftKey, bubbles: true, cancelable: true });
      view.dom.dispatchEvent(event);
      return event.defaultPrevented;
    };
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 2)).setStoredMarks([view.state.schema.marks.strong!.create()]));
    expect(shortcut(" ", true)).toBe(true);
    expect(view.state.doc.firstChild!.textContent).toBe("甲\u00a0");
    expect(view.state.doc.firstChild!.lastChild!.marks.some(mark => mark.type.name === "strong")).toBe(true);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.firstChild!.textContent).toBe("甲");
    expect(shortcut("g")).toBe(false);
    view.dispatch(view.state.tr.setSelection(SiblingSelection.betweenBlocks(view.state.doc, 0, 3)));
    expect(shortcut("g")).toBe(true);
    expect(canvas.getTree().blocks[0]?.type).toBe("core/group");
    expect(canvas.getTree().blocks[0]?.children?.map(block => block.id)).toEqual(["shortcut-a", "shortcut-b"]);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree().blocks.map(block => block.id)).toEqual(["shortcut-a", "shortcut-b"]);
    // 批注关联与格式共存，解决保留关联，删除只移除该线程，一次撤销恢复。
    canvas.setTree({ v: 1, blocks: [{ id: "note-p", type: "core/paragraph", attrs: {
      text: "<strong>批注正文</strong>", metadata: { noteId: 11, custom: "保留" }, extraValue: "保留未知属性",
    } }] });
    const noteStore = createStore(canvas, null);
    const noteAnchor: NoteAnchor = { blockId: "note-p", from: 1, to: 3, text: "批注", inline: true };
    expect(noteIds([11, "11", -1, 0, 1.5, "12", null, 12, "unsafe", Number.MAX_SAFE_INTEGER + 1])).toEqual([11, 12]);
    expect(noteIds("13")).toEqual([13]);
    expect(attachNote(noteStore, noteAnchor, 12)).toBe(true);
    expect(attachNote(noteStore, noteAnchor, 13)).toBe(true);
    expect(canvas.getTree().blocks[0]?.attrs?.metadata).toEqual({ noteId: [11, 12, 13], custom: "保留" });
    expect(canvas.getTree().blocks[0]?.attrs?.extraValue).toBe("保留未知属性");
    expect(view.state.doc.firstChild!.firstChild!.marks.map(mark => mark.type.name)).toEqual(expect.arrayContaining(["strong", "note", "note"]));
    expect(clearNote(noteStore, 12, false)).toBe(true);
    expect(canvas.getTree().blocks[0]?.attrs?.metadata).toEqual({ noteId: [11, 12, 13], custom: "保留" });
    expect(view.state.doc.firstChild!.firstChild!.marks.filter(mark => mark.type.name === "note").map(mark => mark.attrs.id)).toEqual([13]);
    expect(clearNote(noteStore, 13, true)).toBe(true);
    expect(canvas.getTree().blocks[0]?.attrs?.metadata).toEqual({ noteId: [11, 12], custom: "保留" });
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree().blocks[0]?.attrs?.metadata).toEqual({ noteId: [11, 12, 13], custom: "保留" });
    const pendingAnchor: NoteAnchor = { ...noteAnchor };
    const lateTyping = view.state.tr.insertText("晚", 2);
    mapNoteAnchor(pendingAnchor, lateTyping);
    expect(pendingAnchor.inline).toBe(false);
    view.dispatch(lateTyping);
    expect(attachNote(noteStore, pendingAnchor, 14)).toBe(true);
    expect(view.state.doc.textContent).toContain("晚");
    expect(view.state.doc.firstChild!.firstChild!.marks.filter(mark => mark.type.name === "note").map(mark => mark.attrs.id)).not.toContain(14);
    const roundTrip = canvas.getTree();
    canvas.setTree(roundTrip);
    expect(canvas.getTree()).toEqual(roundTrip);
    // 事务过滤不能冒充写入成功；contentOnly 允许内容注解，显式编辑锁仍禁用。
    const originalPlugins = view.state.plugins;
    view.updateState(view.state.reconfigure({ plugins: [...originalPlugins, new Plugin({ filterTransaction: tr => !tr.docChanged })] }));
    expect(attachNote(noteStore, { ...noteAnchor, inline: false }, 15)).toBe(false);
    expect(clearNote(noteStore, 13, true)).toBe(false);
    expect(canvas.getTree()).toEqual(roundTrip);
    view.updateState(view.state.reconfigure({ plugins: originalPlugins }));
    canvas.setTree({ v: 1, blocks: [{ id: "note-p", type: "core/paragraph", attrs: { text: "批注正文", templateLock: "contentOnly" } }] });
    expect(attachNote(noteStore, noteAnchor, 15)).toBe(true);
    expect(clearNote(noteStore, 15, true)).toBe(true);
    // 全部批注面板解决同篇范围外的批注，只清注解，不解除设计编辑范围。
    canvas.setTree({ v: 1, blocks: [
      { id: "note-p", type: "core/paragraph", attrs: { text: '<mark class="wp-note" data-id="15">批注正文</mark>', metadata: { noteId: 15 } } },
      { id: "note-scope", type: "core/group", attrs: { templateLock: "contentOnly" }, children: [{ id: "note-inner", type: "core/paragraph", attrs: { text: "范围内" } }] },
    ] });
    expect(enterDesignEditing("note-scope")(view.state, view.dispatch, view)).toBe(true);
    expect(clearNote(noteStore, 15, true)).toBe(true);
    expect(view.state.doc.firstChild!.textContent).toBe("批注正文");
    canvas.setTree({ v: 1, blocks: [{ id: "note-p", type: "core/paragraph", attrs: { text: "批注正文", lock: { editing: true }, metadata: { noteId: "15", custom: "保留" } } }] });
    expect(attachNote(noteStore, noteAnchor, 16)).toBe(false);
    expect(clearNote(noteStore, 15, true)).toBe(false);
    expect(canvas.getTree().blocks[0]?.attrs?.metadata).toEqual({ noteId: "15", custom: "保留" });
    view.setProps({ editable: () => false });
    expect(attachNote(noteStore, noteAnchor, 15)).toBe(false);
    expect(clearNote(noteStore, 13, true)).toBe(false);
    const readonlyDoc = view.state.doc;
    expect(shortcut(" ", true)).toBe(false);
    expect(shortcut("g")).toBe(false);
    expect(view.state.doc).toBe(readonlyDoc);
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
