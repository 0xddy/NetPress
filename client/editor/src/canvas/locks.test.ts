import type { Block, BlockTree } from "@netpress/editor-sdk";
import { splitBlock } from "prosemirror-commands";
import { closeHistory, redo, undo } from "prosemirror-history";
import { NodeSelection, TextSelection, type Command } from "prosemirror-state";
import { afterEach, expect, it } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { nodeName } from "../schema/schema";
import { canDrop, type DragSource } from "../list-view/drag";
import { createCanvas, type Canvas } from "./create";
import {
  duplicateBlocks,
  insertBlock,
  insertParagraph,
  moveBlocks,
  removeBlocks,
  transformBlock,
  wrapBlocks,
} from "./blocks";
import { canInsertChildren, canMoveBlock, canRemoveBlock, lockAt, setBlockLock } from "./locks";

const mounted: Canvas[] = [];
afterEach(() => {
  for (const canvas of mounted.splice(0)) canvas.destroy();
  document.body.replaceChildren();
});

function canvasOf(blocks: readonly Block[]): Canvas {
  const element = document.createElement("div");
  document.body.append(element);
  const canvas = createCanvas(element, { definitions: CORE_BLOCKS, tree: { v: 1, blocks } });
  mounted.push(canvas);
  return canvas;
}

function position(canvas: Canvas, id: string): number {
  let result = -1;
  canvas.view.state.doc.descendants((node, pos) => {
    if (node.attrs.id === id) result = pos;
  });
  expect(result).toBeGreaterThanOrEqual(0);
  return result;
}

function select(canvas: Canvas, id: string): void {
  canvas.view.dispatch(
    canvas.view.state.tr.setSelection(
      NodeSelection.create(canvas.view.state.doc, position(canvas, id)),
    ),
  );
}

function run(canvas: Canvas, command: Command): boolean {
  return command(canvas.view.state, canvas.view.dispatch, canvas.view);
}

function applyLock(
  canvas: Canvas,
  id: string,
  move: boolean,
  remove: boolean,
  template?: "all" | "insert" | false | null,
): void {
  expect(run(canvas, setBlockLock(id, { move, remove }, template))).toBe(true);
  canvas.view.dispatch(closeHistory(canvas.view.state.tr));
  expect(lockAt(canvas.view.state.doc, position(canvas, id))).toEqual({ move, remove });
}

const paragraph = (id: string, text: string): Block => ({
  id,
  type: "core/paragraph",
  attrs: { text },
});

function typeText(canvas: Canvas, text: string): void {
  const { view } = canvas;
  const { from, to } = view.state.selection;
  const insert = () => view.state.tr.insertText(text, from, to);
  if (!view.someProp("handleTextInput", (handler) => handler(view, from, to, text, insert)))
    view.dispatch(insert());
}

it("单项锁定约束菜单和原生事务，文字与样式可编辑，复制、历史和重开保留数据", () => {
  const canvas = canvasOf([
    paragraph("first", "一"),
    {
      ...paragraph("locked", "二"),
      attrs: { text: "二", extension: { keep: true } },
      bindings: { text: { source: "core/site", args: { key: "name" } } },
    },
    paragraph("last", "三"),
  ]);
  select(canvas, "locked");
  applyLock(canvas, "locked", true, true);
  select(canvas, "locked");
  expect(run(canvas, moveBlocks(-1))).toBe(false);
  expect(run(canvas, removeBlocks)).toBe(false);
  expect(run(canvas, transformBlock(canvas.codec, "core/heading"))).toBe(false);
  expect(run(canvas, wrapBlocks(canvas.codec, "core/group"))).toBe(false);

  let pos = position(canvas, "locked");
  canvas.view.dispatch(canvas.view.state.tr.insertText("改", pos + 1));
  expect(canvas.view.state.doc.nodeAt(pos)!.textContent).toBe("改二");
  canvas.view.dispatch(
    canvas.view.state.tr.addMark(pos + 1, pos + 2, canvas.schema.marks.strong!.create()),
  );
  expect(canvas.view.state.doc.nodeAt(pos)!.firstChild!.marks).toHaveLength(1);
  canvas.view.dispatch(
    canvas.view.state.tr.setNodeMarkup(pos, undefined, {
      ...canvas.view.state.doc.nodeAt(pos)!.attrs,
      align: "center",
    }),
  );
  expect(canvas.view.state.doc.nodeAt(pos)!.attrs.align).toBe("center");
  select(canvas, "locked");
  const preserved = canvas.getTree();
  canvas.view.dispatch(canvas.view.state.tr.deleteSelection());
  expect(canvas.getTree()).toEqual(preserved);
  canvas.view.dispatch(
    canvas.view.state.tr.replaceSelectionWith(
      canvas.schema.nodes[nodeName("core/paragraph")]!.create(null, canvas.schema.text("粘贴替换")),
    ),
  );
  expect(canvas.getTree()).toEqual(preserved);

  // 复制可以产生新的锁定区块，撤销不受新副本的移除锁阻挡。
  canvas.view.dispatch(closeHistory(canvas.view.state.tr));
  expect(run(canvas, duplicateBlocks)).toBe(true);
  expect(canvas.getTree().blocks).toHaveLength(4);
  const copied = canvas.getTree().blocks[2]!;
  expect(copied.attrs?.lock).toEqual({ move: true, remove: true });
  expect(copied.id).not.toBe("locked");
  expect(run(canvas, undo)).toBe(true);
  expect(canvas.getTree()).toEqual(preserved);

  // 移除锁允许在同一容器移动；其它区块也可越过锁定块。
  applyLock(canvas, "locked", false, true);
  select(canvas, "locked");
  expect(run(canvas, moveBlocks(1))).toBe(true);
  expect(canvas.getTree().blocks.map((block) => block.id)).toEqual(["first", "last", "locked"]);
  applyLock(canvas, "locked", true, false);
  select(canvas, "last");
  expect(run(canvas, moveBlocks(1))).toBe(true);
  expect(canvas.getTree().blocks.map((block) => block.id)).toEqual(["first", "locked", "last"]);
  select(canvas, "locked");
  expect(run(canvas, removeBlocks)).toBe(true);
  expect(canvas.getTree().blocks.map((block) => block.id)).toEqual(["first", "last"]);
  expect(run(canvas, undo)).toBe(true);
  expect(lockAt(canvas.view.state.doc, position(canvas, "locked"))).toEqual({
    move: true,
    remove: false,
  });

  applyLock(canvas, "locked", false, false);
  expect(run(canvas, undo)).toBe(true);
  expect(lockAt(canvas.view.state.doc, position(canvas, "locked")).move).toBe(true);
  expect(run(canvas, redo)).toBe(true);
  const saved: BlockTree = canvas.getTree();
  canvas.setTree(saved);
  expect(canvas.getTree()).toEqual(saved);
  const restored = saved.blocks.find((block) => block.id === "locked")!;
  expect(restored.attrs?.extension).toEqual({ keep: true });
  expect(restored.bindings).toEqual({ text: { source: "core/site", args: { key: "name" } } });
  pos = position(canvas, "locked");
  expect(
    canMoveBlock(canvas.view.state.doc, pos) && canRemoveBlock(canvas.view.state.doc, pos),
  ).toBe(true);

  // 快捷键和 Markdown 转换保留锁；不能变换时仍能正常输入触发字符。
  const typing = canvasOf([
    { ...paragraph("typing", "#"), attrs: { text: "#", lock: { move: true, remove: true } } },
  ]);
  typing.view.dispatch(
    typing.view.state.tr.setSelection(TextSelection.create(typing.view.state.doc, 2)),
  );
  typeText(typing, " ");
  expect(typing.getTree().blocks[0]!.attrs?.text).toBe("# ");
  applyLock(typing, "typing", true, false);
  typing.view.dom.dispatchEvent(
    new KeyboardEvent("keydown", {
      key: "2",
      ctrlKey: true,
      shiftKey: true,
      bubbles: true,
      cancelable: true,
    }),
  );
  expect(typing.getTree().blocks[0]!.type).toBe("core/heading");
  expect(typing.getTree().blocks[0]!.id).toBe("typing");
  expect(typing.getTree().blocks[0]!.attrs?.lock).toEqual({ move: true, remove: false });
  expect(run(typing, transformBlock(typing.codec, "core/paragraph"))).toBe(true);
  select(typing, "typing");
  expect(run(typing, wrapBlocks(typing.codec, "core/group"))).toBe(true);
  expect(typing.getTree().blocks[0]!.type).toBe("core/group");
  expect(typing.getTree().blocks[0]!.children![0]!.attrs?.lock).toEqual({
    move: true,
    remove: false,
  });

  const markdown = canvasOf([
    { id: "markdown", type: "core/paragraph", attrs: { text: ">", lock: { move: true } } },
  ]);
  markdown.view.dispatch(
    markdown.view.state.tr.setSelection(TextSelection.create(markdown.view.state.doc, 2)),
  );
  typeText(markdown, " ");
  expect(markdown.getTree().blocks[0]!.type).toBe("core/quote");
  expect(markdown.getTree().blocks[0]!.id).toBe("markdown");
  expect(markdown.getTree().blocks[0]!.attrs?.lock).toEqual({ move: true });
});

it("模板锁限制内部增删与移动，显式覆盖、父块操作、未知块及首次打开均有一致语义", () => {
  const canvas = canvasOf([
    paragraph("before", "前"),
    {
      id: "group",
      type: "core/group",
      attrs: { templateLock: "all" },
      children: [
        paragraph("one", "甲"),
        paragraph("two", "乙"),
        {
          id: "inner",
          type: "core/group",
          attrs: { templateLock: false },
          children: [paragraph("free", "丙")],
        },
      ],
    },
    paragraph("after", "后"),
  ]);
  select(canvas, "one");
  const original = canvas.getTree();
  expect(run(canvas, moveBlocks(1))).toBe(false);
  expect(run(canvas, removeBlocks)).toBe(false);
  expect(run(canvas, duplicateBlocks)).toBe(false);
  expect(run(canvas, insertParagraph("after"))).toBe(false);
  expect(run(canvas, insertBlock(canvas.codec, CORE_BLOCKS[0]!))).toBe(false);
  const textPos = position(canvas, "one") + 1;
  canvas.view.dispatch(
    canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, textPos)),
  );
  run(canvas, splitBlock);
  expect(canvas.getTree()).toEqual(original);
  canvas.view.dispatch(canvas.view.state.tr.insertText("可编辑", textPos));
  expect(canvas.view.state.doc.nodeAt(position(canvas, "one"))!.textContent).toBe("可编辑甲");

  // 内层明确 false 解除继承，内层容器自身仍受外层锁约束。
  expect(canInsertChildren(canvas.view.state.doc, position(canvas, "inner"))).toBe(true);
  expect(canRemoveBlock(canvas.view.state.doc, position(canvas, "inner"))).toBe(false);
  select(canvas, "free");
  expect(run(canvas, duplicateBlocks)).toBe(true);
  expect(canvas.view.state.doc.nodeAt(position(canvas, "inner"))!.childCount).toBe(2);

  applyLock(canvas, "group", false, false, "insert");
  select(canvas, "one");
  expect(run(canvas, moveBlocks(1))).toBe(true);
  expect(run(canvas, removeBlocks)).toBe(false);
  const from = position(canvas, "one");
  const node = canvas.view.state.doc.nodeAt(from)!;
  const source: DragSource = {
    from,
    to: from + node.nodeSize,
    nodes: [node],
    rows: new Set([0]),
    first: 0,
  };
  expect(canDrop(canvas.view.state.doc, source, position(canvas, "group"), 0)).toBe(true);
  expect(canDrop(canvas.view.state.doc, source, null, 0)).toBe(false);

  // 单块显式 false 覆盖继承；父块可整体移动或删除，不被子块反向锁住。
  applyLock(canvas, "one", false, false);
  select(canvas, "one");
  expect(run(canvas, removeBlocks)).toBe(true);
  select(canvas, "group");
  canvas.view.dispatch(closeHistory(canvas.view.state.tr));
  expect(run(canvas, moveBlocks(-1))).toBe(true);
  expect(canvas.getTree().blocks[0]!.id).toBe("group");
  expect(run(canvas, removeBlocks)).toBe(true);
  expect(run(canvas, undo)).toBe(true);
  expect(canvas.getTree().blocks[1]!.id).toBe("group");

  // 旧正文没有 ID 时，初次打开即获得稳定身份；未知区块的原始锁也生效。
  const imported = canvasOf(
    JSON.parse(
      JSON.stringify([
        {
          type: "core/group",
          attrs: { templateLock: "all" },
          children: [{ type: "missing/card", attrs: { lock: { remove: true }, extra: 7 } }],
        },
      ]),
    ) as Block[],
  );
  const saved = imported.getTree();
  expect(saved.blocks[0]!.id).toBeTruthy();
  const unknownId = saved.blocks[0]!.children![0]!.id!;
  expect(unknownId).toBeTruthy();
  select(imported, unknownId);
  expect(run(imported, removeBlocks)).toBe(false);
  imported.view.dispatch(imported.view.state.tr.deleteSelection());
  expect(imported.getTree()).toEqual(saved);
});
