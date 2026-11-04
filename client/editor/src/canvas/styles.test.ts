import type { Block, BlockTree } from "@netpress/editor-sdk";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { AllSelection, NodeSelection, TextSelection, type Command } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { normalizeElements } from "../schema/elements";
import { blockClipboardText, parseBlockClipboard } from "../serialize/clipboard";
import { moveBlocks, removeBlocks } from "./blocks";
import { createCanvas, type Canvas } from "./create";
import { canCopyBlockStyles, pasteBlockStyles, styleTargets } from "./styles";

let canvas: Canvas;
afterEach(() => {
  canvas?.destroy();
  document.body.replaceChildren();
});

it("背景样式复制保留媒体元数据，尊重独立绑定并安全往返和撤销", () => {
  const host = document.createElement("div");
  document.body.append(host);
  canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        {
          id: "quote",
          type: "core/quote",
          attrs: { text: "原文", backgroundSize: "contain" },
          bindings: { backgroundSize: { source: "test/size" } },
        },
      ],
    },
  });
  const image = { url: "/quote.png", id: 7, title: "图片", source: "core-media" };
  const paste = (attrs: Record<string, unknown>) =>
    pasteBlockStyles(
      canvas.codec,
      ["quote"],
      [{ id: "source", type: "core/quote", attrs }],
    )(canvas.view.state, canvas.view.dispatch);
  expect(
    paste({
      backgroundImage: image,
      backgroundSize: "cover",
      backgroundPosition: "25% 50%",
      backgroundRepeat: "no-repeat",
      backgroundAttachment: "fixed",
    }),
  ).toBe(true);
  expect(canvas.getTree().blocks[0]).toMatchObject({
    attrs: { backgroundImage: image, backgroundSize: "contain", backgroundPosition: "25% 50%" },
    bindings: { backgroundSize: { source: "test/size" } },
  });
  expect(host.querySelector("blockquote")!.style.backgroundImage).toContain("/quote.png");
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(canvas.view.state.doc.firstChild!.attrs.backgroundImage).toBeNull();
  expect(
    paste({
      backgroundImage: { url: 'https://evil.test/a";color:red' },
      backgroundPosition: "-2% 0%",
    }),
  ).toBe(true);
  expect(canvas.view.state.doc.firstChild!.attrs.backgroundImage).toBeNull();
  expect(canvas.view.state.doc.firstChild!.attrs.backgroundPosition).toBeNull();
  canvas.view.dispatch(
    canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
      backgroundImage: { source: "test/image" },
      backgroundSize: { source: "test/size" },
    }),
  );
  paste({ backgroundImage: image, backgroundSize: "180px" });
  expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
    backgroundImage: null,
    backgroundSize: "contain",
  });
});

it("元素样式复制净化结构并保护绑定，往返与撤销不改正文", () => {
  const host = document.createElement("div");
  document.body.append(host);
  canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{ id: "quote", type: "core/quote", attrs: { text: "正文" } }] },
  });
  const elements = {
    link: {
      color: { text: "var(--wp--preset--color--primary)" },
      ":hover": { color: { text: "#123456" } },
    },
    h2: { color: { background: "#abcdef" } },
    script: { color: { text: "#fff" } },
  };
  const paste = () =>
    pasteBlockStyles(
      canvas.codec,
      ["quote"],
      [{ id: "source", type: "core/quote", attrs: { elements } }],
    )(canvas.view.state, canvas.view.dispatch);
  expect(paste()).toBe(true);
  expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
    text: "正文",
    elements: normalizeElements(elements),
  });
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(canvas.view.state.doc.firstChild!.attrs.elements).toBeNull();
  canvas.view.dispatch(
    canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
      elements: { source: "test/elements" },
    }),
  );
  paste();
  expect(canvas.view.state.doc.firstChild!.attrs.elements).toBeNull();
});

it("样式剪贴板按能力与稳定身份配对，批量和嵌套粘贴保留正文、绑定及元数据并支持历史与重开", async () => {
  const element = document.createElement("div");
  document.body.append(element);
  const definitions: readonly BlockDefinition[] = CORE_BLOCKS.map((definition) => {
    if (definition.name === "core/paragraph" || definition.name === "core/heading")
      return {
        ...definition,
        supports: {
          ...definition.supports,
          backgroundColor: true,
          textColor: true,
          padding: definition.name === "core/paragraph",
          margin: definition.name === "core/paragraph" ? ["top", "bottom"] : ["top"],
          anchor: true,
        },
        styles: [
          { name: "boxed", label: "带框" },
          { name: "quiet", label: "素雅" },
        ],
      };
    if (definition.name === "core/image")
      return {
        ...definition,
        supports: { ...definition.supports, backgroundColor: true, padding: true },
        styles: [{ name: "rounded", label: "圆角" }],
      };
    if (definition.name === "core/separator")
      return {
        ...definition,
        styles: [],
        supports: {
          align: [],
          backgroundColor: false,
          textColor: false,
          padding: false,
          margin: [],
          className: false,
        },
      };
    if (definition.name === "core/code")
      return {
        ...definition,
        supports: { backgroundColor: true, padding: true, className: false },
      };
    return definition;
  });
  const copiedStyles = {
    align: "center",
    backgroundColor: "primary",
    textColor: "contrast",
    padding: "30",
    marginTop: "20",
    marginBottom: "40",
    className: "promo custom-card",
    style: "boxed",
  };
  const source: Block = {
    id: "source",
    type: "core/paragraph",
    name: "来源名称",
    visibility: false,
    attrs: {
      text: "来源<strong>正文</strong>",
      ...copiedStyles,
      anchor: "source-anchor",
      lock: { remove: true },
      future: { value: "来源元数据" },
    },
    bindings: { text: { source: "core/field", args: { key: "source" } } },
  };
  const preservedAttrs = {
    text: "保留<strong>正文</strong>",
    textColor: "bound-color",
    anchor: "target-anchor",
    lock: { move: true, remove: true },
    templateLock: "all",
    future: { value: 7 },
  };
  const locked: Block = {
    id: "locked",
    type: "core/paragraph",
    name: "目标名称",
    v: 3,
    visibility: { viewport: { mobile: false, futureDevice: false } },
    ignoredHookedBlocks: ["future/after"],
    attrs: {
      ...preservedAttrs,
      align: "right",
      backgroundColor: "old",
      padding: "10",
      marginTop: "10",
      marginBottom: "10",
      className: "old-class",
      style: "quiet",
    },
    bindings: {
      text: { source: "core/field", args: { key: "body" } },
      textColor: { source: "theme/color", args: { key: "accent" } },
    },
  };
  const group: Block = {
    id: "group",
    type: "core/group",
    attrs: {
      className: "old-group",
      style: "legacy-group",
      templateLock: "all",
      tagName: "section",
    },
    children: [
      {
        id: "quote",
        type: "core/quote",
        attrs: { text: "引用首段", citation: "原出处", className: "old-quote" },
        children: [{ id: "quote-child", type: "core/paragraph", attrs: { text: "引用子段" } }],
      },
      { id: "unpaired-child", type: "core/paragraph", attrs: { text: "未配对子段" } },
    ],
  };
  const initial: BlockTree = {
    v: 1,
    ignoredHookedBlocks: ["future/banner"],
    blocks: [
      source,
      group,
      locked,
      {
        id: "heading",
        type: "core/heading",
        attrs: {
          text: "目标标题",
          level: 3,
          padding: "unsupported-padding",
          marginBottom: "unsupported-margin",
        },
      },
      {
        id: "image",
        type: "core/image",
        attrs: {
          src: "/image.png",
          alt: "替代文字",
          caption: "图片说明",
          align: "right",
          style: "rounded",
          textColor: "unsupported-color",
        },
      },
      {
        id: "disabled",
        type: "core/separator",
        attrs: { ...copiedStyles, style: "legacy", className: "disabled-class" },
      },
      {
        id: "unknown",
        type: "missing/block",
        name: "未知区块",
        visibility: false,
        attrs: { ...copiedStyles, future: { value: 9 } },
        children: [{ id: "unknown-child", type: "missing/child", attrs: { value: 1 } }],
      },
      { id: "moving", type: "core/paragraph", attrs: { text: "移动后保留" } },
      { id: "deleted", type: "core/paragraph", attrs: { text: "读取期间删除" } },
      { id: "other", type: "core/paragraph", attrs: { text: "其他正文" } },
      {
        id: "limited",
        type: "core/code",
        attrs: {
          text: "代码正文",
          backgroundColor: "surface",
          padding: "50",
          className: "legacy-code",
          style: "legacy-code",
        },
      },
    ],
  };
  const onChange = vi.fn<(tree: BlockTree) => void>();
  canvas = createCanvas(element, { definitions, tree: initial, onChange });
  let { view, codec } = canvas;
  const run = (command: Command) => command(view.state, view.dispatch, view);
  const find = (id: string) => canvas.getTree().blocks.find((block) => block.id === id)!;
  const position = (id: string) => {
    let found = -1;
    view.state.doc.descendants((node, pos) => {
      if (node.attrs.id === id) found = pos;
    });
    expect(found, id).toBeGreaterThanOrEqual(0);
    return found;
  };
  const node = (id: string) => view.state.doc.nodeAt(position(id))!;
  const select = (id: string) => {
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, position(id))));
  };
  const paste = (ids: readonly string[], sources: readonly Block[]) => {
    expect(run(pasteBlockStyles(codec, ids, sources))).toBe(true);
    // 界面在粘贴完成后关闭历史，避免后续输入并入这次事务。
    view.dispatch(closeHistory(view.state.tr));
  };

  expect(canvas.getTree()).toEqual(initial);
  select("source");
  const clipboard = blockClipboardText(codec, view.state.selection.content());
  const parsed = parseBlockClipboard(clipboard)!;
  expect(parsed).toEqual({ v: 1, blocks: [source] });
  expect(
    canCopyBlockStyles(
      codec,
      styleTargets(view.state).map((target) => target.node),
    ),
  ).toBe(true);
  expect(canCopyBlockStyles(codec, [])).toBe(false);
  expect(canCopyBlockStyles(codec, [node("disabled")])).toBe(false);
  expect(canCopyBlockStyles(codec, [node("limited")])).toBe(true);
  expect(canCopyBlockStyles(codec, [node("source"), node("unknown")])).toBe(false);
  view.dispatch(
    view.state.tr.setSelection(
      TextSelection.create(view.state.doc, position("source") + 3, position("source") + 5),
    ),
  );
  expect(blockClipboardText(codec, view.state.selection.content())).toBe("正文");
  expect(styleTargets(view.state).map((target) => target.id)).toEqual(["source"]);
  expect(styleTargets(view.state)[0]!.node.eq(node("source"))).toBe(true);
  for (const text of [
    "普通文字",
    "{",
    "null",
    "[]",
    '{"v":2,"blocks":[]}',
    '{"v":"1","blocks":[]}',
    '{"v":1,"blocks":{}}',
    '{"v":1,"blocks":[{}]}',
    '{"v":1,"blocks":[{"type":"core/paragraph","attrs":[]}]}',
    '{"v":1,"blocks":[{"type":"core/group","children":[null]}]}',
  ])
    expect(parseBlockClipboard(text), text).toBeNull();
  expect(parseBlockClipboard('{"v":1,"blocks":[]}')).toEqual({ v: 1, blocks: [] });
  view.dispatch(view.state.tr.setSelection(new AllSelection(view.state.doc)));
  expect(parseBlockClipboard(blockClipboardText(codec, view.state.selection.content()))).toEqual({
    v: 1,
    blocks: initial.blocks,
  });
  expect(styleTargets(view.state).map((target) => target.id)).toEqual(
    initial.blocks.map((block) => block.id),
  );
  // 跨过容器内部的部分文字选区仍定位完整根，子树只在粘贴时遍历。
  view.dispatch(
    view.state.tr.setSelection(
      TextSelection.create(view.state.doc, position("quote-child") + 2, position("locked") + 2),
    ),
  );
  expect(styleTargets(view.state).map((target) => target.id)).toEqual(["group", "locked"]);
  select("locked");
  expect(run(moveBlocks(1))).toBe(false);
  expect(run(removeBlocks)).toBe(false);

  // 单来源向不同类型广播，整棵树断言同时保护正文、身份和未知元数据。
  view.dispatch(view.state.tr.insertText("先写", position("other") + 1));
  const beforePaste = canvas.getTree();
  const depth = undoDepth(view.state);
  const changes = onChange.mock.calls.length;
  const batchIds = ["locked", "heading", "image", "disabled", "unknown"];
  expect(pasteBlockStyles(codec, batchIds, parsed.blocks)(view.state)).toBe(true);
  expect(canvas.getTree()).toEqual(beforePaste);
  paste(batchIds, parsed.blocks);
  const expectedLocked = {
    ...locked,
    attrs: { ...locked.attrs, ...copiedStyles, textColor: preservedAttrs.textColor },
  };
  const expectedHeading = {
    ...initial.blocks[3]!,
    attrs: {
      ...initial.blocks[3]!.attrs,
      align: "center",
      backgroundColor: "primary",
      textColor: "contrast",
      marginTop: "20",
      className: "promo custom-card",
      style: "boxed",
    },
  };
  const expectedImage = {
    ...initial.blocks[4]!,
    attrs: {
      ...initial.blocks[4]!.attrs,
      backgroundColor: "primary",
      padding: "30",
      marginTop: "20",
      marginBottom: "40",
      className: "promo custom-card",
    },
  };
  const expectedBatch = beforePaste.blocks.map((block) => {
    if (block.id === "locked") return expectedLocked;
    if (block.id === "heading") return expectedHeading;
    if (block.id === "image") return expectedImage;
    return block;
  });
  expect(canvas.getTree()).toEqual({ ...beforePaste, blocks: expectedBatch });
  expect(undoDepth(view.state)).toBe(depth + 1);
  expect(onChange).toHaveBeenCalledTimes(changes + 1);
  expect(onChange).toHaveBeenLastCalledWith(canvas.getTree());
  const afterPaste = canvas.getTree();
  view.dispatch(view.state.tr.insertText("后写", position("other") + 1));
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(afterPaste);
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(beforePaste);
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(initial);
  expect(run(redo)).toBe(true);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(afterPaste);

  // 反向跨类型也隔离图片的布局对齐，来源不支持的属性不能经额外属性偷渡。
  paste(["heading"], [{ ...expectedImage, attrs: { ...expectedImage.attrs, align: "left" } }]);
  expect(find("heading")).toEqual(expectedHeading);
  const beforeUnsupported = canvas.getTree();
  paste(["locked"], [find("disabled"), find("unknown")]);
  paste(["locked"], [find("unknown")]);
  expect(canvas.getTree()).toEqual(beforeUnsupported);

  // 多来源按位取最短数量；多出的目标和来源都不广播。
  const secondSource: Block = {
    ...source,
    id: "second-source",
    attrs: {
      ...source.attrs,
      backgroundColor: "secondary",
      className: "secondary",
      style: "quiet",
    },
  };
  const deletedBefore = find("deleted");
  paste(["heading", "moving", "deleted"], [source, secondSource]);
  expect([find("heading"), find("moving"), find("deleted")]).toEqual([
    expectedHeading,
    {
      ...initial.blocks[7]!,
      attrs: {
        text: "移动后保留",
        ...copiedStyles,
        backgroundColor: "secondary",
        className: "secondary",
        style: "quiet",
      },
    },
    deletedBefore,
  ]);
  paste(
    ["moving", "deleted"],
    [source, secondSource, { ...source, attrs: { className: "excess" } }],
  );
  expect([find("moving").attrs?.className, find("deleted").attrs?.className]).toEqual([
    "promo custom-card",
    "secondary",
  ]);

  // 禁用自定义类且未登记变体时，只复制双方支持的颜色与间距，不能清空现有变体。
  const movingBeforeLimited = find("moving");
  const limitedBefore = find("limited");
  paste(["moving"], [limitedBefore]);
  expect(find("moving")).toEqual({
    ...movingBeforeLimited,
    attrs: { ...movingBeforeLimited.attrs, backgroundColor: "surface", padding: "50" },
  });
  paste(["limited"], [source]);
  expect(find("limited")).toEqual({
    ...limitedBefore,
    attrs: { ...limitedBefore.attrs, backgroundColor: "primary", padding: "30" },
  });

  // 普通容器和 textblocks 逐层按位，合成首段不参与配对，两层分别覆盖数量不等。
  const synthetic = node("quote").firstChild!;
  const nestedSource: Block = {
    id: "source-group",
    type: "core/group",
    attrs: { align: "full", className: "group-style" },
    children: [
      {
        id: "source-quote",
        type: "core/quote",
        attrs: { text: "来源首段", citation: "来源出处", className: "quote-style" },
        children: [source, secondSource],
      },
    ],
  };
  paste(["group"], [nestedSource]);
  expect(find("group")).toEqual({
    ...group,
    attrs: { templateLock: "all", tagName: "section", align: "full", className: "group-style" },
    children: [
      {
        ...group.children![0]!,
        attrs: { ...group.children![0]!.attrs, className: "quote-style" },
        children: [
          {
            id: "quote-child",
            type: "core/paragraph",
            attrs: { text: "引用子段", ...copiedStyles },
          },
        ],
      },
      group.children![1]!,
    ],
  });
  expect(node("quote").firstChild!.eq(synthetic)).toBe(true);

  // 显式空值清除目标样式并回到默认对齐，绑定属性仍保持其原始值。
  paste(
    ["locked"],
    [{ ...source, attrs: Object.fromEntries(Object.keys(copiedStyles).map((key) => [key, null])) }],
  );
  expect(find("locked")).toEqual({ ...locked, attrs: preservedAttrs });

  // 真正序列化保存并重建同一站点，变体、嵌套样式和非样式数据一起往返。
  const saved = canvas.getTree();
  canvas.destroy();
  canvas = createCanvas(element, {
    definitions,
    tree: JSON.parse(JSON.stringify(saved)),
    onChange,
  });
  ({ view, codec } = canvas);
  expect(canvas.getTree()).toEqual(saved);
  expect(run(undo)).toBe(false);

  // 模拟异步读取剪贴板：移动后仍按捕获的 ID 定位，已删除目标直接跳过。
  view.dispatch(
    view.state.tr.setSelection(
      TextSelection.create(view.state.doc, position("moving") + 1, position("deleted") + 3),
    ),
  );
  const capturedIds = styleTargets(view.state).map((target) => target.id);
  expect(capturedIds).toEqual(["moving", "deleted"]);
  let finishRead!: (text: string) => void;
  const pendingRead = new Promise<string>((resolve) => {
    finishRead = resolve;
  });
  const pendingPaste = pendingRead.then((text) =>
    paste(capturedIds, parseBlockClipboard(text)!.blocks),
  );
  const oldPosition = position("moving");
  select("moving");
  expect(run(moveBlocks(1))).toBe(true);
  expect(run(moveBlocks(1))).toBe(true);
  select("deleted");
  expect(run(removeBlocks)).toBe(true);
  expect(position("moving")).not.toBe(oldPosition);
  select("other");
  const beforeAsync = canvas.getTree();
  finishRead(clipboard);
  await pendingPaste;
  expect(canvas.getTree()).toEqual({
    ...beforeAsync,
    blocks: beforeAsync.blocks.map((block) =>
      block.id === "moving"
        ? {
            ...block,
            attrs: {
              ...block.attrs,
              ...copiedStyles,
            },
          }
        : block,
    ),
  });
  expect(run(pasteBlockStyles(codec, ["deleted"], [source]))).toBe(false);
  expect(run(pasteBlockStyles(codec, ["moving"], []))).toBe(false);

  // 多来源的异步操作也保留捕获时的配对，重排与删除不能令来源错位。
  view.dispatch(
    view.state.tr.setSelection(
      TextSelection.create(view.state.doc, position("other") + 1, position("moving") + 3),
    ),
  );
  const pairedIds = styleTargets(view.state).map((target) => target.id);
  expect(pairedIds).toEqual(["other", "moving"]);
  const pendingPairRead = new Promise<string>((resolve) => {
    finishRead = resolve;
  });
  const pendingPairPaste = pendingPairRead.then((text) =>
    paste(pairedIds, parseBlockClipboard(text)!.blocks),
  );
  select("moving");
  expect(run(moveBlocks(-1))).toBe(true);
  select("other");
  expect(run(removeBlocks)).toBe(true);
  const beforePaired = canvas.getTree();
  finishRead(JSON.stringify({ v: 1, blocks: [source, secondSource] }));
  await pendingPairPaste;
  expect(canvas.getTree()).toEqual({
    ...beforePaired,
    blocks: beforePaired.blocks.map((block) => {
      if (block.id === "moving")
        return {
          ...block,
          attrs: {
            ...block.attrs,
            ...copiedStyles,
            backgroundColor: "secondary",
            className: "secondary",
            style: "quiet",
          },
        };
      return block;
    }),
  });
});
