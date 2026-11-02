import type { Block, BlockTree } from "@netpress/editor-sdk";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { loadPalette } from "../inspector/palette";
import { CORE_BLOCKS } from "../schema/definitions";
import { blockClipboardText, parseBlockClipboard } from "../serialize/clipboard";
import { setBlockAttrs } from "./blocks";
import { createCanvas, type Canvas } from "./create";
import { canCopyBlockStyles, pasteBlockStyles, styleTargets } from "./styles";

let canvas: Canvas;
afterEach(() => {
  canvas?.destroy();
  document.body.replaceChildren();
});

it("主题排版在真实画布中修改、撤销、跨类型复制与重开，保留正文、绑定和未知数据", async () => {
  const theme = {
    colors: [{ slug: "ink", name: "墨色", value: "#222222" }],
    fontSizes: [{ slug: "body", name: "正文", value: "18px" }],
    fontFamilies: [
      { slug: "body", name: "正文字体", value: "sans-serif" },
      { slug: "editorial", name: "衬线字体", value: "Georgia, serif" },
    ],
    spacing: [],
  };
  const fetcher = vi
    .fn<typeof fetch>()
    .mockResolvedValueOnce(new Response(JSON.stringify(theme)))
    .mockResolvedValueOnce(
      new Response(JSON.stringify({ colors: [], fontSizes: [], spacing: [] })),
    );
  const palette = await loadPalette("/api/v1", fetcher);
  expect(palette).toEqual(theme);
  expect(fetcher).toHaveBeenNthCalledWith(1, "/api/v1/blocks/palette", {
    credentials: "same-origin",
    headers: { Accept: "application/json" },
  });
  // 老主题可以完全没有字体预设，已有文章的排版属性仍能保存和重开。
  expect(await loadPalette("/api/v1", fetcher)).toEqual({
    colors: [],
    fontSizes: [],
    fontFamilies: [],
    spacing: [],
  });
  const presetStyles = {
    fontSize: palette.fontSizes[0]!.slug,
    fontFamily: palette.fontFamilies![0]!.slug,
    fontWeight: "400",
    fontStyle: "normal",
    lineHeight: "1.5",
    letterSpacing: "0",
    textDecoration: "none",
    textTransform: "none",
    backgroundColor: "paper",
    textColor: palette.colors[0]!.slug,
  };
  const presetCss = {
    "font-size": "var(--np-font-size-body)",
    "font-family": "var(--np-font-family-body)",
    "font-weight": "400",
    "font-style": "normal",
    "line-height": "1.5",
    "letter-spacing": "0px",
    "text-decoration": "none",
    "text-transform": "none",
  };
  const source: Block = {
    id: "source",
    type: "core/paragraph",
    name: "来源段落",
    v: 2,
    attrs: {
      text: "来源<strong>正文</strong>",
      ...presetStyles,
      blockWidth: "wide",
      lock: { move: true },
      future: { editorial: "来源扩展" },
    },
    bindings: { text: { source: "core/field", args: { key: "body" } } },
  };
  const heading: Block = {
    id: "heading",
    type: "core/heading",
    name: "保留标题名称",
    v: 3,
    visibility: { viewport: { mobile: false } },
    ignoredHookedBlocks: ["future/after"],
    attrs: {
      text: "目标<em>标题</em>",
      level: 3,
      anchor: "chapter",
      fontWeight: "500",
      lock: { move: true, remove: true },
      future: { editorial: "目标扩展" },
    },
    bindings: {
      text: { source: "core/field", args: { key: "title" } },
      fontWeight: { source: "theme/typography", args: { key: "headingWeight" } },
    },
  };
  const list: Block = {
    id: "list",
    type: "core/list",
    name: "保留列表名称",
    attrs: { ordered: true, start: 4, templateLock: "all" },
    children: [
      {
        id: "item",
        type: "core/list-item",
        attrs: { text: "保留<strong>列表正文</strong>", ...presetStyles },
      },
    ],
  };
  const invalid: Block = {
    id: "invalid",
    type: "core/paragraph",
    attrs: {
      text: "旧文章中的未知与非法排版值",
      fontSize: "Bad Slug",
      customFontSize: "18px;color:red",
      fontFamily: "body\n",
      fontWeight: "1001",
      fontStyle: "oblique",
      lineHeight: "1.5em",
      letterSpacing: "calc(1em)",
      textDecoration: "blink",
      textTransform: "future-case",
      fontVariant: "small-caps",
    },
  };
  const unsupported: Block = {
    id: "unsupported",
    type: "core/markdown",
    attrs: { source: "没有排版能力", ...presetStyles, customFontSize: "24px" },
  };
  const unknown: Block = {
    id: "unknown",
    type: "future/typography",
    attrs: { ...presetStyles, customFontSize: "24px", future: { value: 7 } },
  };
  const initial: BlockTree = {
    v: 1,
    ignoredHookedBlocks: ["future/banner"],
    blocks: [source, heading, list, invalid, unsupported, unknown],
  };
  const element = document.createElement("div");
  document.body.append(element);
  const onChange = vi.fn<(tree: BlockTree) => void>();
  canvas = createCanvas(element, { definitions: CORE_BLOCKS, tree: initial, onChange });
  let { view, codec } = canvas;
  const run = (command: Command) => command(view.state, view.dispatch, view);
  const position = (id: string) => {
    let found = -1;
    view.state.doc.descendants((node, pos) => {
      if (node.attrs.id === id) found = pos;
    });
    expect(found, id).toBeGreaterThanOrEqual(0);
    return found;
  };
  const dom = (id: string) => view.nodeDOM(position(id)) as HTMLElement;
  const css = (id: string) => {
    const style = dom(id).style;
    return Object.fromEntries(
      Array.from(style).map((name) => [name, style.getPropertyValue(name)]),
    );
  };
  const select = (id: string) => {
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, position(id))));
  };

  expect(canvas.getTree()).toEqual(initial);
  expect(view.state.doc.nodeAt(position("source"))!.attrs.dropCap).toBe(false);
  expect(dom("source").classList.contains("has-drop-cap")).toBe(false);
  expect(css("source")).toEqual(presetCss);
  expect(css("item")).toEqual(presetCss);
  expect(dom("item").tagName).toBe("LI");
  expect(dom("item").querySelector("p")!.getAttribute("style")).toBeNull();
  for (const id of ["source", "item"]) {
    expect(dom(id).classList.contains("has-paper-background-color")).toBe(true);
    expect(dom(id).classList.contains("has-ink-color")).toBe(true);
  }
  for (const id of ["invalid", "unsupported", "unknown"])
    expect(dom(id).getAttribute("style"), id).toBeNull();

  // 检查器的一次属性补丁同时更新全部排版；自定义字号优先，预设仍随正文保存。
  const patch = {
    customFontSize: "22px",
    fontFamily: palette.fontFamilies![1]!.slug,
    fontWeight: "700",
    fontStyle: "italic",
    lineHeight: "1.8",
    letterSpacing: "-0.025em",
    textDecoration: "underline",
    textTransform: "uppercase",
    dropCap: true,
  };
  const customCss = {
    "font-size": "22px",
    "font-family": "var(--np-font-family-editorial)",
    "font-weight": "700",
    "font-style": "italic",
    "line-height": "1.8",
    "letter-spacing": "-0.025em",
    "text-decoration": "underline",
    "text-transform": "uppercase",
  };
  select("source");
  const depth = undoDepth(view.state);
  expect(run(setBlockAttrs(patch))).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  const editedSource = { ...source, attrs: { ...source.attrs, ...patch } };
  const edited: BlockTree = { ...initial, blocks: [editedSource, ...initial.blocks.slice(1)] };
  expect(canvas.getTree()).toEqual(edited);
  expect(css("source")).toEqual(customCss);
  expect(dom("source").classList.contains("has-drop-cap")).toBe(true);
  expect(undoDepth(view.state)).toBe(depth + 1);
  expect(onChange).toHaveBeenCalledTimes(1);
  expect(onChange).toHaveBeenLastCalledWith(edited);
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(initial);
  expect(css("source")).toEqual(presetCss);
  expect(dom("source").classList.contains("has-drop-cap")).toBe(false);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(edited);
  expect(css("source")).toEqual(customCss);
  expect(dom("source").classList.contains("has-drop-cap")).toBe(true);

  // 经过真实区块剪贴板复制到标题与列表；绑定的字重、锁、正文及子树保持各自身份。
  select("source");
  expect(
    canCopyBlockStyles(
      codec,
      styleTargets(view.state).map((target) => target.node),
    ),
  ).toBe(true);
  const copied = parseBlockClipboard(blockClipboardText(codec, view.state.selection.content()))!;
  expect(copied).toEqual({ v: 1, blocks: [editedSource] });
  expect(
    run(pasteBlockStyles(codec, ["heading", "list", "unsupported", "unknown"], copied.blocks)),
  ).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  const copiedStyles = {
    ...presetStyles,
    customFontSize: "22px",
    fontFamily: "editorial",
    fontWeight: "700",
    fontStyle: "italic",
    lineHeight: "1.8",
    letterSpacing: "-0.025em",
    textDecoration: "underline",
    textTransform: "uppercase",
  };
  const expected: BlockTree = {
    ...initial,
    blocks: [
      editedSource,
      {
        ...heading,
        attrs: { ...heading.attrs, ...copiedStyles, blockWidth: "wide", fontWeight: "500" },
      },
      { ...list, attrs: { ...list.attrs, ...copiedStyles } },
      invalid,
      unsupported,
      unknown,
    ],
  };
  expect(canvas.getTree()).toEqual(expected);
  expect(css("heading")).toEqual({ ...customCss, "font-weight": "500" });
  expect(css("list")).toEqual(customCss);
  expect(css("item")).toEqual(presetCss);
  expect(dom("heading").tagName).toBe("H3");
  expect(dom("heading").id).toBe("chapter");
  expect(dom("list").tagName).toBe("OL");
  expect(dom("list").getAttribute("start")).toBe("4");
  for (const id of ["heading", "list"]) {
    expect(dom(id).classList.contains("has-drop-cap")).toBe(false);
    expect(dom(id).classList.contains("has-paper-background-color")).toBe(true);
    expect(dom(id).classList.contains("has-ink-color")).toBe(true);
  }

  // 保存实际 JSON 后销毁重开，样式和非法原始值都必须跨过编解码边界。
  const serialized = JSON.stringify(canvas.getTree());
  canvas.destroy();
  canvas = createCanvas(element, {
    definitions: CORE_BLOCKS,
    tree: JSON.parse(serialized),
    onChange,
  });
  ({ view, codec } = canvas);
  expect(canvas.getTree()).toEqual(expected);
  expect(JSON.stringify(canvas.getTree())).toBe(serialized);
  expect(run(undo)).toBe(false);
  expect(css("source")).toEqual(customCss);
  expect(css("heading")).toEqual({ ...customCss, "font-weight": "500" });
  expect(css("list")).toEqual(customCss);
  expect(css("item")).toEqual(presetCss);
  expect(dom("source").classList.contains("has-drop-cap")).toBe(true);
  for (const id of ["invalid", "unsupported", "unknown"])
    expect(dom(id).getAttribute("style"), id).toBeNull();

  // 清空自定义值回到字号预设，字体空值与首字下沉默认值不写进 JSON。
  select("source");
  expect(run(setBlockAttrs({ customFontSize: null, fontFamily: null, dropCap: false }))).toBe(true);
  const remainingAttrs: Record<string, unknown> = { ...editedSource.attrs };
  delete remainingAttrs.customFontSize;
  delete remainingAttrs.fontFamily;
  delete remainingAttrs.dropCap;
  const cleared: BlockTree = {
    ...expected,
    blocks: [{ ...source, attrs: remainingAttrs }, ...expected.blocks.slice(1)],
  };
  expect(JSON.parse(JSON.stringify(canvas.getTree()))).toEqual(cleared);
  expect(css("source")).toEqual({
    "font-size": "var(--np-font-size-body)",
    "font-weight": "700",
    "font-style": "italic",
    "line-height": "1.8",
    "letter-spacing": "-0.025em",
    "text-decoration": "underline",
    "text-transform": "uppercase",
  });
  expect(dom("source").classList.contains("has-drop-cap")).toBe(false);
  expect(onChange).toHaveBeenLastCalledWith(cleared);
});
