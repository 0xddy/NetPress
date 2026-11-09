import type { Block, BlockTree } from "@netpress/editor-sdk";
import { splitBlock } from "prosemirror-commands";
import { closeHistory, redo, redoDepth, undo, undoDepth } from "prosemirror-history";
import { NodeSelection, TextSelection, type Command } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { nodeName } from "../schema/schema";
import { canDrop, type DragSource } from "../list-view/drag";
import { buildTree } from "../list-view/tree";
import { replaceTemplateDesign, replaceWithPattern } from "../patterns/commands";
import type { PatternInfo } from "../patterns/service";
import { createCanvas, type Canvas, type CanvasOptions } from "./create";
import { blockEditingMode, editedSectionId, editingModeKey, editingSection, enterDesignEditing, exitDesignEditing, setTemplatePartContentOnly } from "./editing-mode";
import { finiteAttrs, finiteBlocked } from "./finite";
import { attachNote, clearNote } from "./editor-notes";
import { createStore } from "../ui/store";
import { canvasPreferences } from "./preferences";
import { SiblingSelection } from "./block-selection";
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

function canvasOf(blocks: readonly Block[], options: Partial<CanvasOptions> = {}): Canvas {
  const element = document.createElement("div");
  document.body.append(element);
  const canvas = createCanvas(element, { definitions: CORE_BLOCKS, tree: { v: 1, blocks }, ...options });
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

it("原位部件提升内容行，限制结构并保留可编辑的导航项与段落", () => {
  const canvas = canvasOf([{
    id: "layout", type: "core/group", children: [
      { id: "p1", type: "core/paragraph", attrs: { text: "第一段" } },
      { id: "p2", type: "core/paragraph", attrs: { text: "第二段" } },
      { id: "space", type: "core/spacer" },
      { id: "nav", type: "core/navigation", children: [
        { id: "link-a", type: "core/navigation-link", attrs: { label: "A", url: "/a" } },
        { id: "link-b", type: "core/navigation-link", attrs: { label: "B", url: "/b" } },
      ] },
    ],
  }], { partContentOnly: true });
  const view = canvas.view;
  const original = canvas.getTree();
  const tree = () => buildTree(canvas.codec, view.state.doc, new Set(["nav"]), undefined, [], view.state);
  const at = (id: string) => position(canvas, id);
  expect(tree().map(row => [row.id, row.depth, row.posInSet, row.setSize])).toEqual([
    ["p1", 0, 1, 3], ["p2", 0, 2, 3], ["nav", 0, 3, 3], ["link-a", 1, 1, 2], ["link-b", 1, 2, 2],
  ]);
  expect(blockEditingMode(view.state, at("layout"))).toBe("disabled");
  expect(canMoveBlock(view.state, at("p1"))).toBe(false);
  expect(canRemoveBlock(view.state, at("p1"))).toBe(true);
  expect(canMoveBlock(view.state, at("link-a"))).toBe(true);
  const layout = at("layout");
  expect(canInsertChildren(view.state, layout, [canvas.schema.nodes.core_paragraph!])).toBe(true);
  expect(canInsertChildren(view.state, layout, [canvas.schema.nodes.core_group!])).toBe(false);
  view.dispatch(view.state.tr.setSelection(SiblingSelection.betweenBlocks(view.state.doc, at("p1"), at("p2"))));
  expect(view.state.selection).toBeInstanceOf(SiblingSelection);
  expect(run(canvas, removeBlocks)).toBe(false);
  const first = view.state.doc.nodeAt(at("p1"))!;
  const second = view.state.doc.nodeAt(at("p2"))!;
  view.dispatch(view.state.tr.delete(at("p1"), at("p1") + first.nodeSize + second.nodeSize));
  expect(canvas.getTree()).toEqual(original);
  select(canvas, "layout");
  expect(view.state.selection.from).toBe(at("p1") + 1);
  setTemplatePartContentOnly(view, false);
  expect(tree().map(row => row.id)).toEqual(["layout"]);
  expect(canMoveBlock(view.state, at("layout"))).toBe(true);
  canvas.setTree(original);
  expect(blockEditingMode(view.state, at("layout"))).toBe("default");
  setTemplatePartContentOnly(view, true);
  expect(blockEditingMode(view.state, at("layout"))).toBe("disabled");
  expect(undoDepth(view.state)).toBe(0);
  expect(canvas.getTree()).toEqual(original);
});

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

it("切换整页设计可以替换受保护的区块，普通替换和手工删除仍受锁约束", () => {
  const locked = (id: string, text: string): Block => ({ ...paragraph(id, text), attrs: { text, lock: { remove: true } } });
  const canvas = canvasOf([locked("original", "原有模板")]);
  const design: PatternInfo = {
    name: "theme/design", title: "设计", description: null, categories: [], keywords: [], source: "theme", synced: false, id: null,
    content: { v: 1, blocks: [locked("design", "替代模板")] },
  };
  expect(run(canvas, replaceWithPattern(canvas.codec, design))).toBe(false);
  expect(run(canvas, replaceTemplateDesign(canvas.codec, design))).toBe(true);
  expect(canvas.view.state.doc.textContent).toBe("替代模板");
  expect(canRemoveBlock(canvas.view.state, 0)).toBe(false);
  expect(run(canvas, undo)).toBe(true);
  expect(canvas.view.state.doc.textContent).toBe("原有模板");
  expect(run(canvas, redo)).toBe(true);
  expect(canvas.view.state.doc.textContent).toBe("替代模板");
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
      // 绑定锚点以覆盖绑定往返；行内正文保持可编辑，避免与绑定内容只读契约冲突。
      bindings: { anchor: { source: "core/site", args: { key: "name" } } },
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
  expect(restored.bindings).toEqual({ anchor: { source: "core/site", args: { key: "name" } } });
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
  designEditingScenario();
});

/** 同一站点的仅内容区段从内容编辑、设计编辑到退出和重开共用一条场景。 */
function designEditingScenario(): void {
  const section: Block = {
    id: "section", type: "core/group", attrs: { templateLock: "contentOnly", extension: { keep: true } },
    children: [
      paragraph("content", "区段正文"),
      { id: "container", type: "core/group", attrs: { templateLock: false }, children: [paragraph("nested-content", "嵌套正文")] },
      { ...paragraph("editing-locked", "编辑锁"), attrs: { text: "编辑锁", lock: { editing: true } } },
      ...(["all", "insert", "contentOnly"] as const).map(templateLock => ({
        id: `nested-${templateLock}`, type: "core/group", attrs: { templateLock },
        children: [paragraph(`leaf-${templateLock}`, "保留嵌套锁")],
      })),
    ],
  };
  const changes: BlockTree[] = [];
  const transactions: { changed: boolean; history: unknown }[] = [];
  const canvas = canvasOf([paragraph("outside", "范围之外"), section], {
    onChange: tree => changes.push(tree),
    onTransaction: tr => transactions.push({ changed: tr.docChanged, history: tr.getMeta("addToHistory") }),
  });
  const mode = (id: string) => blockEditingMode(canvas.view.state, position(canvas, id));
  const textSelection = (id: string) => canvas.view.dispatch(canvas.view.state.tr.setSelection(
    TextSelection.create(canvas.view.state.doc, position(canvas, id) + 1),
  ));
  const key = (key: string, options: KeyboardEventInit = {}) => {
    const event = new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true, ...options });
    canvas.view.dom.dispatchEvent(event);
    return event;
  };
  expect(mode("section")).toBe("default");
  expect(mode("content")).toBe("contentOnly");
  expect(mode("container")).toBe("disabled");
  expect(mode("nested-content")).toBe("contentOnly");
  expect(mode("editing-locked")).toBe("disabled");
  expect(editingSection(canvas.view.state, position(canvas, "nested-content"))?.id).toBe("section");
  expect(run(canvas, enterDesignEditing("content"))).toBe(false);
  expect(run(canvas, enterDesignEditing("nested-contentOnly"))).toBe(false);
  expect(finiteBlocked(canvas.view.state, position(canvas, "content"), false)).toBe(false);
  expect(finiteBlocked(canvas.view.state, position(canvas, "content"), true)).toBe(true);
  expect(finiteBlocked(canvas.view.state, position(canvas, "container"), false)).toBe(true);
  expect(finiteBlocked(canvas.view.state, position(canvas, "container"), true)).toBe(true);
  expect(canInsertChildren(canvas.view.state, position(canvas, "container"))).toBe(false);
  select(canvas, "nested-content");
  const readMore = canvas.codec.definitions.get("core/read-more")!;
  expect(run(canvas, insertBlock(canvas.codec, readMore))).toBe(false);
  expect(run(canvas, duplicateBlocks)).toBe(false);
  expect(run(canvas, transformBlock(canvas.codec, "core/heading"))).toBe(false);

  // 内容可输入和注解；普通属性事务按已有契约生效，不另造属性白名单。
  textSelection("content");
  typeText(canvas, "内容可写");
  expect(canvas.view.state.doc.nodeAt(position(canvas, "content"))!.textContent).toBe("内容可写区段正文");
  expect(run(canvas, finiteAttrs("content", { align: "center" }))).toBe(true);
  const store = createStore(canvas, null);
  const note = { blockId: "content", from: 0, to: 0, text: "", inline: false };
  expect(attachNote(store, note, 201)).toBe(true);
  expect(clearNote(store, 201, true)).toBe(true);
  expect(attachNote(store, { ...note, blockId: "container" }, 202)).toBe(false);

  // 进入退出只改变瞬态；已有正文、选区、作者偏好及撤销/重做栈均保留。
  canvas.view.dispatch(closeHistory(canvas.view.state.tr));
  const original = canvas.getTree();
  const selection = canvas.view.state.selection.toJSON();
  const preferences = canvasPreferences(canvas.view.state);
  const history = [undoDepth(canvas.view.state), redoDepth(canvas.view.state)];
  const savedCount = changes.length;
  const transactionCount = transactions.length;
  expect(run(canvas, enterDesignEditing("section"))).toBe(true);
  expect(editedSectionId(canvas.view.state)).toBe("section");
  expect(mode("outside")).toBe("disabled");
  expect(mode("content")).toBe("default");
  expect(mode("container")).toBe("default");
  expect(mode("editing-locked")).toBe("disabled");
  expect(run(canvas, exitDesignEditing)).toBe(true);
  expect(canvas.getTree()).toEqual(original);
  expect(canvas.view.state.selection.toJSON()).toEqual(selection);
  expect(canvasPreferences(canvas.view.state)).toEqual(preferences);
  expect([undoDepth(canvas.view.state), redoDepth(canvas.view.state)]).toEqual(history);
  expect(changes).toHaveLength(savedCount);
  expect(transactions.slice(transactionCount)).toEqual([
    { changed: false, history: false }, { changed: false, history: false },
  ]);

  // 只读入口和 Escape 的焦点、输入法范围都使用真实画布。
  canvas.view.setProps({ editable: () => false });
  expect(run(canvas, enterDesignEditing("section"))).toBe(false);
  canvas.view.setProps({ editable: () => true });
  expect(run(canvas, enterDesignEditing("section"))).toBe(true);
  const outsideInput = document.createElement("input");
  document.body.append(outsideInput);
  outsideInput.focus();
  outsideInput.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
  key("Escape");
  expect(editedSectionId(canvas.view.state)).toBe("section");
  canvas.view.focus();
  key("Escape", { isComposing: true });
  expect(editedSectionId(canvas.view.state)).toBe("section");
  const composing = vi.spyOn(canvas.view, "composing", "get").mockReturnValue(true);
  try {
    key("Escape");
    expect(editedSectionId(canvas.view.state)).toBe("section");
  } finally { composing.mockRestore(); }
  const beforeEscape = canvas.view.state.selection.toJSON();
  expect(key("Escape").defaultPrevented).toBe(true);
  expect(editedSectionId(canvas.view.state)).toBeNull();
  expect(canvas.view.state.selection.toJSON()).toEqual(beforeEscape);
  expect(editingModeKey.get(canvas.view.state)!.props.handleKeyDown!.call(
    editingModeKey.get(canvas.view.state)!, canvas.view, new KeyboardEvent("keydown", { key: "Escape" }),
  )).toBe(false);

  // 主画布和镜像共享瞬态，独立画布即使 ID 相同也不会串模式。
  const other = canvasOf([section]);
  const host = document.createElement("div");
  document.body.append(host);
  const mirror = canvas.createMirror(host);
  expect(enterDesignEditing("section")(mirror.view.state, mirror.view.dispatch, mirror.view)).toBe(true);
  expect(mirror.view.state).toBe(canvas.view.state);
  expect(editedSectionId(other.view.state)).toBeNull();
  expect(blockEditingMode(other.view.state, position(other, "content"))).toBe("contentOnly");
  const beforeBlocked = canvas.getTree();
  textSelection("outside");
  typeText(canvas, "禁止输入");
  const outsidePos = position(canvas, "outside");
  canvas.view.dispatch(canvas.view.state.tr.setNodeMarkup(outsidePos, undefined, {
    ...canvas.view.state.doc.nodeAt(outsidePos)!.attrs, align: "right",
  }));
  expect(run(canvas, finiteAttrs("outside", { align: "right" }))).toBe(false);
  expect(attachNote(store, { ...note, blockId: "outside" }, 203)).toBe(false);
  expect(run(canvas, finiteAttrs("editing-locked", { align: "right" }))).toBe(false);
  expect(canvas.getTree()).toEqual(beforeBlocked);
  expect(canInsertChildren(canvas.view.state, null)).toBe(false);
  expect(canInsertChildren(canvas.view.state, position(canvas, "section"))).toBe(true);
  expect(canInsertChildren(canvas.view.state.doc, position(canvas, "section"))).toBe(false);
  for (const lock of ["all", "insert", "contentOnly"] as const) {
    expect(canInsertChildren(canvas.view.state, position(canvas, `nested-${lock}`))).toBe(false);
    expect(canRemoveBlock(canvas.view.state, position(canvas, `leaf-${lock}`))).toBe(false);
  }
  expect(canMoveBlock(canvas.view.state, position(canvas, "leaf-all"))).toBe(false);
  expect(canMoveBlock(canvas.view.state, position(canvas, "leaf-insert"))).toBe(true);
  select(canvas, "outside");
  expect(run(canvas, insertBlock(canvas.codec, readMore))).toBe(false);
  select(canvas, "nested-content");
  expect(run(canvas, insertBlock(canvas.codec, readMore))).toBe(true);
  expect(canvas.view.state.doc.nodeAt(position(canvas, "container"))!.lastChild?.type.name).toBe(nodeName("core/read-more"));
  select(canvas, "content");
  expect(run(canvas, insertParagraph("after"))).toBe(true);
  const inserted = canvas.getTree().blocks[1]!.children![1]!;
  expect(inserted.type).toBe("core/paragraph");
  select(canvas, "content");
  expect(run(canvas, transformBlock(canvas.codec, "core/heading"))).toBe(true);
  canvas.view.dispatch(canvas.view.state.tr.setSelection(SiblingSelection.betweenBlocks(
    canvas.view.state.doc, position(canvas, "content"), position(canvas, inserted.id!),
  )));
  canvas.view.focus();
  expect(key("g", { ctrlKey: true }).defaultPrevented).toBe(true);
  const wrapper = canvas.getTree().blocks[1]!.children![0]!;
  expect(wrapper.type).toBe("core/group");
  expect(wrapper.children![0]!.id).toBe("content");
  expect(wrapper.children![1]!.id).toBe(inserted.id);
  expect(mirror.view.state).toBe(canvas.view.state);
  expect(exitDesignEditing(mirror.view.state, mirror.view.dispatch, mirror.view)).toBe(true);
  expect(editedSectionId(canvas.view.state)).toBeNull();
  const designed = canvas.getTree();
  canvas.setTree(designed);
  expect(canvas.getTree()).toEqual(designed);
  expect(editedSectionId(canvas.view.state)).toBeNull();
  expect(undoDepth(canvas.view.state)).toBe(0);

  // 删除唯一根时补默认段落；撤销重做恢复正文但不复活设计模式。
  const single = canvasOf([section]);
  const singleTree = single.getTree();
  expect(run(single, enterDesignEditing("section"))).toBe(true);
  select(single, "section");
  expect(run(single, removeBlocks)).toBe(true);
  expect(single.getTree().blocks).toHaveLength(1);
  expect(single.getTree().blocks[0]!.type).toBe("core/paragraph");
  expect(editedSectionId(single.view.state)).toBeNull();
  expect(undoDepth(single.view.state)).toBe(1);
  expect(run(single, undo)).toBe(true);
  expect(single.getTree()).toEqual(singleTree);
  expect(editedSectionId(single.view.state)).toBeNull();
  expect(run(single, redo)).toBe(true);
  expect(editedSectionId(single.view.state)).toBeNull();
  single.setTree({ v: 1, blocks: [{ ...paragraph("typed-section", "可转换的区段"), attrs: { text: "可转换的区段", templateLock: "contentOnly" } }] });
  const typedTree = single.getTree();
  expect(run(single, enterDesignEditing("typed-section"))).toBe(true);
  select(single, "typed-section");
  expect(run(single, transformBlock(single.codec, "core/heading"))).toBe(true);
  expect(single.getTree().blocks[0]!.type).toBe("core/heading");
  expect(single.getTree().blocks[0]!.id).toBe("typed-section");
  expect(editedSectionId(single.view.state)).toBeNull();
  expect(run(single, undo)).toBe(true);
  expect(single.getTree()).toEqual(typedTree);
  expect(editedSectionId(single.view.state)).toBeNull();
  expect(run(single, redo)).toBe(true);
  expect(single.getTree().blocks[0]!.type).toBe("core/heading");
  expect(editedSectionId(single.view.state)).toBeNull();

  // 隔离编辑器默认不打开内嵌样板；版本化模板会明确启用。
  const pattern: Block = { id: "pattern", type: "core/group", attrs: { metadata: { patternName: "site/banner" } }, children: [
    { id: "pattern-title", type: "core/post-title" },
    { id: "pattern-locked-date", type: "core/post-date", attrs: { lock: { editing: true } } },
    paragraph("pattern-text", "样板正文"),
  ] };
  const normal = canvasOf([pattern, { id: "part", type: "core/template-part", attrs: { slug: "header" } }]);
  expect(blockEditingMode(normal.view.state, position(normal, "pattern-text"))).toBe("contentOnly");
  expect(normal.getTree().blocks[1]).toEqual({ id: "part", type: "core/template-part", attrs: { slug: "header" } });
  expect(editingSection(normal.view.state, position(normal, "part"))).toBeNull();
  expect(run(normal, enterDesignEditing("part"))).toBe(false);
  expect(run(normal, enterDesignEditing("pattern"))).toBe(true);
  expect(run(normal, exitDesignEditing)).toBe(true);
  const isolated = canvasOf([pattern, section], { isIsolatedEditor: true });
  expect(blockEditingMode(isolated.view.state, position(isolated, "pattern-text"))).toBe("default");
  expect(editingSection(isolated.view.state, position(isolated, "pattern-text"))).toBeNull();
  expect(run(isolated, enterDesignEditing("pattern"))).toBe(false);
  expect(blockEditingMode(isolated.view.state, position(isolated, "content"))).toBe("contentOnly");
  expect(run(isolated, enterDesignEditing("section"))).toBe(true);

  const template = canvasOf([pattern, section], { isIsolatedEditor: true, inlinePatternSections: true });
  expect(blockEditingMode(template.view.state, position(template, "pattern-text"))).toBe("contentOnly");
  expect(blockEditingMode(template.view.state, position(template, "pattern-title"))).toBe("contentOnly");
  expect(editingSection(template.view.state, position(template, "pattern-title"))?.id).toBe("pattern");
  expect(blockEditingMode(template.view.state, position(template, "pattern-locked-date"))).toBe("disabled");
  expect(run(template, enterDesignEditing("pattern"))).toBe(true);
  expect(blockEditingMode(template.view.state, position(template, "pattern-text"))).toBe("default");
  expect(blockEditingMode(template.view.state, position(template, "pattern-title"))).toBe("default");
  expect(blockEditingMode(template.view.state, position(template, "pattern-locked-date"))).toBe("disabled");
  expect(run(template, exitDesignEditing)).toBe(true);
  expect(template.getTree().blocks[0]).toEqual(pattern);
}
