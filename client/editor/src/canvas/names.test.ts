import type { Block } from "@netpress/editor-sdk";
import { closeHistory, redo, undo } from "prosemirror-history";
import { NodeSelection, TextSelection, type Command } from "prosemirror-state";
import { afterEach, expect, it } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { createCanvas, type Canvas } from "./create";
import { duplicateBlocks, moveBlocks, removeBlocks, transformBlock } from "./blocks";
import { setBlockName } from "./names";
import { setBlockLock } from "./locks";

let canvas: Canvas;
afterEach(() => {
  canvas?.destroy();
  document.body.replaceChildren();
});

it("显示名称在锁定、移动、转换、复制、历史和重开中保留，正文与扩展属性不变", () => {
  const element = document.createElement("div");
  document.body.append(element);
  const blocks: Block[] = [
    { id: "named", type: "core/paragraph", attrs: { text: "正文", future: { value: 1 } } },
    { id: "other", type: "core/paragraph", attrs: { text: "后文" } },
    { id: "disabled", type: "core/image", name: "图片名称", attrs: { src: "/image.png" } },
    { id: "unknown", type: "missing/block", name: "保留未知名称", attrs: { value: 7 } },
  ];
  canvas = createCanvas(element, {
    definitions: CORE_BLOCKS.map((definition) =>
      definition.name === "core/image"
        ? { ...definition, supports: { ...definition.supports, renaming: false } }
        : definition,
    ),
    tree: { v: 1, blocks },
  });
  const { view, codec } = canvas;
  const run = (command: Command) => command(view.state, view.dispatch, view);
  const find = (id: string) => canvas.getTree().blocks.find((block) => block.id === id)!;
  const select = (id: string) => {
    let found = -1;
    view.state.doc.descendants((node, pos) => {
      if (node.attrs.id === id) found = pos;
    });
    expect(found).toBeGreaterThanOrEqual(0);
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found)));
  };
  const rename = (name: string) => {
    expect(run(setBlockName(codec, "named", name))).toBe(true);
    view.dispatch(closeHistory(view.state.tr));
  };

  expect(find("named").name).toBeUndefined();
  select("named");
  expect(run(setBlockLock("named", { move: true, remove: true }))).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  rename('  引言 <img src=x onerror="alert(1)">  ');
  expect(find("named").name).toBe('  引言 <img src=x onerror="alert(1)">  ');
  expect(find("named").attrs).toMatchObject({ text: "正文", future: { value: 1 } });
  expect(view.dom.querySelector("img[onerror]")).toBeNull();
  expect(run(moveBlocks(1))).toBe(false);
  expect(run(removeBlocks)).toBe(false);
  expect(run(undo)).toBe(true);
  expect(find("named").name).toBeUndefined();
  expect(run(redo)).toBe(true);
  expect(find("named").name).toContain("引言");
  expect(run(setBlockName(codec, "missing", "无效"))).toBe(false);
  expect(run(setBlockName(codec, "disabled", "无效"))).toBe(false);
  expect(run(setBlockName(codec, "unknown", "无效"))).toBe(false);

  expect(run(setBlockLock("named", { move: false, remove: false }))).toBe(true);
  rename("引言");
  expect(run(transformBlock(codec, "core/heading", { level: 3 }))).toBe(true);
  expect(find("named")).toMatchObject({
    type: "core/heading",
    name: "引言",
    attrs: { text: "正文", level: 3, future: { value: 1 } },
  });
  expect(run(moveBlocks(1))).toBe(true);
  expect(canvas.getTree().blocks[1]?.id).toBe("named");
  expect(run(duplicateBlocks)).toBe(true);
  const copies = canvas.getTree().blocks.filter((block) => block.name === "引言");
  expect(copies).toHaveLength(2);
  expect(copies[0]!.id).not.toBe(copies[1]!.id);
  const stored = canvas.getTree();
  canvas.setTree(JSON.parse(JSON.stringify(stored)));
  expect(canvas.getTree()).toEqual(stored);
  expect(find("unknown")).toEqual(blocks[3]);
  rename("");
  expect(find("named").name).toBeUndefined();
  expect(find("named").attrs?.text).toBe("正文");
  expect(run(setBlockName(codec, "named", ""))).toBe(false);
  expect(run(undo)).toBe(true);
  expect(find("named").name).toBe("引言");

  // Markdown 外包转换把名称交给外层，不与前一个命名引用合并。
  canvas.setTree({
    v: 1,
    blocks: [
      { id: "quote", type: "core/quote", name: "前引用", attrs: { text: "前文" } },
      { id: "markdown", type: "core/paragraph", name: "后引用", attrs: { text: ">" } },
    ],
  });
  const at = view.state.doc.firstChild!.nodeSize + 2;
  view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, at)));
  expect(
    view.someProp("handleTextInput", (handler) =>
      handler(view, at, at, " ", () => view.state.tr.insertText(" ")),
    ),
  ).toBe(true);
  expect(canvas.getTree().blocks).toHaveLength(2);
  expect(find("markdown")).toMatchObject({ type: "core/quote", name: "后引用" });
  expect(view.state.doc.lastChild!.firstChild!.attrs.npName).toBeNull();
});
