import { EditorState, TextSelection } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions, type BlockDefinition } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { buildCatalog, catalogItems, searchCatalog } from "./catalog";
import { insertFromSlash, slashItems, slashKey, slashPlugin, type SlashOptions } from "./slash";

/** 分组加一个「卡片」变体（本地镜像里没有变体）。 */
const group: BlockDefinition = {
  ...indexDefinitions(CORE_BLOCKS).get("core/group")!,
  variations: [
    { name: "card", title: "卡片", attributes: { tagName: "section", backgroundColor: "primary" } },
  ],
};
const DEFINITIONS: readonly BlockDefinition[] = CORE_BLOCKS.map((d) =>
  d.name === "core/group" ? group : d,
);

const schema = buildSchema(DEFINITIONS);
const codec = createCodec(schema, indexDefinitions(DEFINITIONS));
const catalog = buildCatalog(DEFINITIONS);
const inserted: string[] = [];
const options: SlashOptions = {
  codec,
  search: (query) => searchCatalog(catalog, query),
  onInsert: (key) => inserted.push(key),
};

function viewOf(json = `{"v":1,"blocks":[]}`): EditorView {
  const state = EditorState.create({
    doc: treeToDoc(codec, JSON.parse(json)),
    plugins: [slashPlugin(options)],
  });
  return new EditorView(document.createElement("div"), { state });
}

function type(view: EditorView, text: string): void {
  view.dispatch(view.state.tr.insertText(text));
}

function key(view: EditorView, name: string): boolean {
  return Boolean(
    view.someProp("handleKeyDown", (f) => f(view, new KeyboardEvent("keydown", { key: name }))),
  );
}

describe("斜杠菜单", () => {
  it("空段落里输入 / 开始筛选，边打边筛", () => {
    const view = viewOf();
    type(view, "/");
    expect(slashKey.getState(view.state)).toMatchObject({ active: true, query: "", index: 0 });
    type(view, "标");
    expect(slashKey.getState(view.state)?.query).toBe("标");
    expect(slashItems(options, view.state).items.map((i) => i.key)).toEqual([
      "core/heading", "core/heading#h1", "core/heading#h2", "core/heading#h3",
      "core/heading#h4", "core/heading#h5", "core/heading#h6",
      "core/icon#default", "core/social-links",
    ]);
  });

  it("斜杠沿用标题目录，按 H4 插入时保存四级", () => {
    const view = viewOf();
    try {
      type(view, "/");
      expect(slashItems(options, view.state).items.filter((item) => item.definition.name === "core/heading")
        .map((item) => item.key)).toEqual(["core/heading"]);
      type(view, "Heading");
      expect(slashItems(options, view.state).items.map((item) => item.key)).toEqual(
        searchCatalog(catalog, "Heading").map((item) => item.key),
      );
      view.dispatch(view.state.tr.insertText("H4", 2, view.state.selection.from));
      expect(slashItems(options, view.state).items.map((item) => item.key)).toEqual(["core/heading#h4"]);
      expect(key(view, "Enter")).toBe(true);
      expect(docToTree(codec, view.state.doc).blocks).toMatchObject([
        { type: "core/heading", attrs: { level: 4 } },
      ]);
      expect(view.state.doc.textContent).toBe("");
    } finally {
      view.destroy();
    }
  });

  it("↑↓ 选、回车插入并把 / 词删掉", () => {
    const view = viewOf();
    type(view, "/");
    const all = slashItems(options, view.state);
    expect(all.items.length).toBe(9);
    expect(all.total).toBeGreaterThan(9);
    expect(key(view, "ArrowDown")).toBe(true);
    expect(slashKey.getState(view.state)?.index).toBe(1);
    expect(key(view, "ArrowUp")).toBe(true);
    expect(key(view, "ArrowUp")).toBe(true);
    expect(slashKey.getState(view.state)?.index).toBe(8);
    type(view, "引");
    expect(key(view, "Enter")).toBe(true);
    const blocks = docToTree(codec, view.state.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual(["core/quote"]);
    expect(view.state.doc.textContent).toBe("");
    expect(inserted.at(-1)).toBe("core/quote");
    expect(slashKey.getState(view.state)?.active).toBe(false);
  });

  it("变体也在候选里，回车插出来带变体属性", () => {
    const view = viewOf();
    type(view, "/卡片");
    const { items } = slashItems(options, view.state);
    expect(items.map((i) => i.key)).toEqual(["core/group#card"]);
    expect(items[0]!.title).toBe("卡片");
    expect(key(view, "Enter")).toBe(true);
    const node = view.state.doc.child(0);
    expect(node.type.name).toBe(nodeName("core/group"));
    expect(node.attrs.tagName).toBe("section");
    expect(node.attrs.backgroundColor).toBe("primary");
    expect(inserted.at(-1)).toBe("core/group#card");
  });

  it("Esc 关掉并留下输入的字，文字变了再弹", () => {
    const view = viewOf();
    type(view, "/列");
    expect(key(view, "Escape")).toBe(true);
    expect(slashKey.getState(view.state)?.active).toBe(false);
    expect(view.state.doc.textContent).toBe("/列");
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3)));
    expect(slashKey.getState(view.state)?.active).toBe(false);
    type(view, "表");
    expect(slashKey.getState(view.state)).toMatchObject({ active: true, query: "列表" });
  });

  it("不在段落开头、有空格、在标题里都不算", () => {
    const view = viewOf();
    type(view, "你好 /");
    expect(slashKey.getState(view.state)?.active).toBe(false);
    const heading = viewOf(
      `{"v":1,"blocks":[{"id":"h","type":"core/heading","attrs":{"text":"","level":2}}]}`,
    );
    type(heading, "/");
    expect(slashKey.getState(heading.state)?.active).toBe(false);
    const spaced = viewOf();
    type(spaced, "/a b");
    expect(slashKey.getState(spaced.state)?.active).toBe(false);
  });

  it("没有候选时回车交给缺省；点菜单项也能插", () => {
    const view = viewOf();
    type(view, "/没有这个");
    expect(key(view, "Enter")).toBeFalsy();
    const other = viewOf(
      `{"v":1,"blocks":[{"id":"a","type":"core/paragraph","attrs":{"text":"前面"}},{"id":"b","type":"core/paragraph"}]}`,
    );
    other.dispatch(
      other.state.tr.setSelection(
        TextSelection.create(other.state.doc, other.state.doc.content.size - 1),
      ),
    );
    type(other, "/");
    const separator = catalogItems(indexDefinitions(DEFINITIONS).get("core/separator")!)[0]!;
    expect(insertFromSlash(other, options, separator)).toBe(true);
    expect(docToTree(codec, other.state.doc).blocks.map((b) => b.type)).toEqual([
      "core/paragraph",
      "core/separator",
    ]);
  });
});
