import { h, render } from "preact";
import { act } from "preact/test-utils";
import { __ } from "@netpress/editor-sdk";
import { TypographyPanel } from "../inspector/typography/TypographyPanel";
import { createStore } from "../ui/store";
import { BINDINGS_ATTR } from "../schema/schema";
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

it("主题流体字号在画布应用而不会写进正文或撤销历史", () => {
  const host = document.createElement("div");
  document.body.append(host);
  canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [
      { id: "fluid", type: "core/paragraph", attrs: { text: "Fluid", customFontSize: "160px",
        viewportStyles: { "@mobile": { typography: { fontSize: "34px" } } } } },
      { id: "viewport-height", type: "core/paragraph", attrs: { text: "Viewport height", customFontSize: "4vh" } },
    ] },
  });
  const store = createStore(canvas, null);
  const stored = canvas.getTree();
  const empty = { colors: [], fontSizes: [], spacing: [] };
  store.setPalette({ ...empty, fluidTypography: { minViewport: 320, maxViewport: 1340, minFontSize: 14 } });
  expect(host.querySelector("style[data-np-layout]")?.textContent)
    .toContain("--npe-font-size-160px:clamp(72.137px, 4.509rem + ((var(--npe-preview-viewport-unit,1vw) - 3.2px) * 8.614), 160px)");
  expect(host.querySelector("style[data-np-layout]")?.textContent).toContain("font-size:34px!important");
  expect(host.querySelectorAll(".npe-doc p")[1]?.getAttribute("style")).toContain("--npe-preview-viewport-height-unit");
  expect(canvas.getTree()).toEqual(stored);
  expect(undoDepth(canvas.view.state)).toBe(0);
  store.setPalette(empty);
  expect(host.querySelector("style[data-np-layout]")?.textContent).not.toContain("--npe-font-size-160px:");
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
    "font-size": "var(--npe-font-size-22px,22px)",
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


it("段落四项排版在真实面板中显隐、编辑、互斥、撤销及重开，并保护绑定与只读", () => {
  const host = document.createElement("div");
  const panel = document.createElement("div");
  document.body.append(host, panel);
  canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        {
          id: "paragraph",
          type: "core/paragraph",
          attrs: { text: "保留正文", customFontSize: "20px" },
        },
      ],
    },
  });
  const store = createStore(canvas, null);
  const definition = CORE_BLOCKS.find((item) => item.name === "core/paragraph")!;
  const node = () => canvas.view.state.doc.firstChild!;
  const announce = vi.fn();
  const patches = vi.fn();
  const draw = () =>
    render(
      h(TypographyPanel, {
        store,
        definition,
        node: node(),
        palette: {
          colors: [],
          fontSizes: [{ slug: "body", name: "正文", value: "18px" }],
          spacing: [],
        },
        prefix: "four",
        announce,
        onChange: (patch) => {
          patches(patch);
          canvas.view.dispatch(closeHistory(canvas.view.state.tr));
          setBlockAttrs(patch)(canvas.view.state, canvas.view.dispatch);
          draw();
        },
      }),
      panel,
    );
  canvas.view.dispatch(
    canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
  );
  act(draw);
  const button = (label: string) =>
    [...document.querySelectorAll<HTMLButtonElement>("button")].find(
      (item) => item.getAttribute("aria-label") === label || item.textContent === label,
    )!;
  const menu = () => act(() => button(__("TypographyPanel.TypographyOptions")).click());
  const option = (key: string) =>
    [...document.querySelectorAll<HTMLElement>('[role="menuitemcheckbox"]')].find((item) =>
      item.textContent?.includes(__(key)),
    )!;
  const show = (key: string) => act(() => option(key).click());
  const input = (name: string) => panel.querySelector<HTMLInputElement>(`#four-${name}`)!;
  const edit = (name: string, value: string) =>
    act(() => {
      input(name).value = value;
      input(name).dispatchEvent(new Event("input", { bubbles: true }));
    });
  const key = (name: string, value: string, shiftKey = false) =>
    act(() => {
      input(name).dispatchEvent(
        new KeyboardEvent("keydown", { key: value, shiftKey, bubbles: true }),
      );
    });
  expect(input("textIndent")).toBeNull();
  menu();
  for (const name of ["LineIndent", "TextColumns", "Orientation", "FitText"])
    show(`TypographyPanel.${name}`);
  menu();
  expect(input("textIndent")).not.toBeNull();
  const unit = () => panel.querySelector<HTMLSelectElement>(".npe-typography__indent select")!;
  const changeUnit = (value: string) =>
    act(() => {
      unit().value = value;
      unit().dispatchEvent(new Event("change", { bubbles: true }));
    });
  // 旧文档的安全负缩进保持可见，提交时才应用 UI 的非负边界。
  act(() => {
    canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(0, "textIndent", "-2ch"));
    draw();
  });
  expect(input("textIndent").value).toBe("-2");
  expect(unit().value).toBe("ch");
  act(() => {
    input("textIndent").dispatchEvent(new FocusEvent("blur", { bubbles: true }));
  });
  expect(node().attrs.textIndent).toBe("0ch");
  edit("textIndent", "");
  const beforeUnit = patches.mock.calls.length;
  changeUnit("ch");
  expect(patches).toHaveBeenCalledTimes(beforeUnit);
  edit("textIndent", "1.23");
  expect(node().attrs.textIndent).toBe("1.23ch");
  key("textIndent", "ArrowUp");
  expect(node().attrs.textIndent).toBe("1.24ch");
  changeUnit("%");
  expect(node().attrs.textIndent).toBe("1.24%");
  edit("textIndent", "");
  expect(node().attrs.textIndent).toBeNull();
  changeUnit("em");
  edit("textIndent", "2.25");
  expect(node().attrs.textIndent).toBe("2.25em");
  expect(panel.querySelector<HTMLInputElement>(".npe-typography__indent [type=range]")!.step).toBe(
    "0.1",
  );
  edit("textColumns", "2");
  key("textColumns", "ArrowUp");
  expect(node().attrs.textColumns).toBe(3);
  key("textColumns", "ArrowUp", true);
  expect(node().attrs.textColumns).toBe(6);
  act(() => button(__("TypographyPanel.DecreaseColumns")).click());
  expect(node().attrs.textColumns).toBe(5);
  edit("textColumns", "");
  expect(node().attrs.textColumns).toBeNull();
  edit("textColumns", "2");
  act(() => button(__("TypographyPanel.Horizontal")).click());
  expect(node().attrs.writingMode).toBe("horizontal-tb");
  act(() => button(__("TypographyPanel.Horizontal")).click());
  expect(node().attrs.writingMode).toBeNull();
  document.documentElement.dir = "rtl";
  act(draw);
  act(() => button(__("TypographyPanel.Vertical")).click());
  expect(node().attrs.writingMode).toBe("vertical-lr");
  document.documentElement.dir = "ltr";
  act(draw);
  act(() => button(__("TypographyPanel.Vertical")).click());
  expect(node().attrs.writingMode).toBe("vertical-rl");
  const fit = () => panel.querySelector<HTMLInputElement>('[role="switch"]')!;
  act(() => fit().click());
  expect(patches).toHaveBeenLastCalledWith({ fitText: true, fontSize: null, customFontSize: null });
  expect(node().attrs.customFontSize).toBeNull();
  act(() => {
    undo(canvas.view.state, canvas.view.dispatch);
    draw();
  });
  expect(node().attrs.customFontSize).toBe("20px");
  expect(node().attrs.fitText).toBeNull();
  act(() => fit().click());
  // 测量状态只用于提示，不能混入存储或复制属性。
  const fitPlugin = canvas.view.state.plugins.find(
    (plugin) => plugin.getState(canvas.view.state) instanceof Map,
  )!;
  act(() => {
    canvas.view.dispatch(canvas.view.state.tr.setMeta(fitPlugin, new Map([["paragraph", 10]])));
    store.notify();
  });
  expect(panel.textContent).toContain(__("TypographyPanel.FitTextSmallWarning"));
  expect(
    announce.mock.calls.filter(
      ([message]) => message === __("TypographyPanel.FitTextSmallWarning"),
    ),
  ).toHaveLength(1);
  act(() => store.notify());
  expect(
    announce.mock.calls.filter(
      ([message]) => message === __("TypographyPanel.FitTextSmallWarning"),
    ),
  ).toHaveLength(1);
  act(() => {
    canvas.view.dispatch(canvas.view.state.tr.setMeta(fitPlugin, new Map([["paragraph", 14]])));
    store.notify();
  });
  expect(panel.querySelector(".npe-typography__warning")).toBeNull();
  act(() => {
    canvas.view.dispatch(canvas.view.state.tr.setMeta(fitPlugin, new Map([["paragraph", 10]])));
    store.notify();
  });
  expect(panel.textContent).toContain(__("TypographyPanel.FitTextSmallWarning"));
  expect(
    announce.mock.calls.filter(
      ([message]) => message === __("TypographyPanel.FitTextSmallWarning"),
    ),
  ).toHaveLength(2);
  const saved = canvas.getTree();
  expect(saved.blocks[0]!.attrs).toEqual({
    text: "保留正文",
    textIndent: "2.25em",
    textColumns: 2,
    writingMode: "vertical-rl",
    fitText: true,
  });
  const copied = parseBlockClipboard(
    blockClipboardText(canvas.codec, canvas.view.state.selection.content()),
  );
  expect(copied?.blocks[0]?.attrs).toEqual(saved.blocks[0]!.attrs);
  canvas.setTree(JSON.parse(JSON.stringify(saved)));
  act(draw);
  expect(canvas.getTree()).toEqual(saved);
  edit("fontSize", "24");
  expect(patches).toHaveBeenLastCalledWith({
    customFontSize: "24px",
    fontSize: null,
    fitText: null,
  });
  act(() => fit().click());
  act(() => fit().click());
  expect(patches).toHaveBeenLastCalledWith({ fitText: null });
  act(() => fit().click());
  menu();
  act(() => button(__("BindingsPanel.ResetAll")).click());
  for (const name of ["fitText", "textIndent", "textColumns", "writingMode"])
    expect(node().attrs[name]).toBeNull();
  expect(panel.querySelector('[role="switch"]')).toBeNull();
  menu();
  for (const name of ["LineIndent", "TextColumns", "FitText"]) show(`TypographyPanel.${name}`);
  menu();
  edit("textIndent", "1");
  act(() => {
    canvas.view.dispatch(
      canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
        customFontSize: { source: "theme/value", args: {} },
      }),
    );
    draw();
  });
  expect(fit().disabled).toBe(true);
  menu();
  show("TypographyPanel.LineIndent");
  expect(node().attrs.textIndent).toBeNull();
  show("TypographyPanel.LineIndent");
  menu();
  act(() => {
    canvas.view.setProps({ editable: () => false });
    draw();
  });
  expect(input("textIndent").disabled).toBe(true);
  expect(input("textIndent").labels).toHaveLength(1);
  expect(input("textIndent").labels![0]!.textContent).toBe(__("TypographyPanel.LineIndent"));
  expect(input("textColumns").disabled).toBe(true);
  expect(fit().disabled).toBe(true);
  const readOnlyBefore = canvas.getTree();
  const readOnlyChanges = patches.mock.calls.length;
  expect(button(__("TypographyPanel.TypographyOptions")).disabled).toBe(true);
  menu();
  expect(document.querySelector('[role="menuitemcheckbox"]')).toBeNull();
  expect(canvas.getTree()).toEqual(readOnlyBefore);
  expect(patches).toHaveBeenCalledTimes(readOnlyChanges);
  act(() => render(null, panel));
  document.documentElement.removeAttribute("dir");
});
