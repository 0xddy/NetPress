import type { Block, BlockTree } from "@netpress/editor-sdk";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { Fragment, Slice } from "prosemirror-model";
import { NodeSelection, type Command } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { loadPalette } from "../inspector/palette";
import { CORE_BLOCKS } from "../schema/definitions";
import { parseGradient } from "../schema/gradient";
import { borderDeclarations } from "../schema/border";
import { scopedBlockCss } from "../schema/block-css";
import { BINDINGS_ATTR } from "../schema/schema";
import { buttonGapValue, buttonWidthStyle } from "../schema/layout";
import { createStore } from "../ui/store";
import { applyBlockHtml, blockHtmlSource } from "./block-html";
import { blockClipboardText, parseBlockClipboard } from "../serialize/clipboard";
import { setBlockAttrs } from "./blocks";
import { createCanvas, type Canvas } from "./create";
import { pasteBlockStyles } from "./styles";

let canvas: Canvas;
afterEach(() => {
  canvas?.destroy();
  document.body.replaceChildren();
});

it("子按钮的外观落在自身，WP源码分配外层类和内层样式，修改文案链接不丢外观", () => {
  const host = document.createElement("div");
  document.body.append(host);
  const attrs = {
    buttonWidth: "var:preset|dimension|25",
    text: "按钮<strong>文案</strong>",
    url: "/detail",
    target: "_blank",
    textAlign: "center",
    style: "outline",
    className: "author",
    customTextColor: "#123456",
    customBackgroundColor: "#abcdef",
    customGradient: "linear-gradient(90deg,#123456,#abcdef)",
    customFontSize: "21px",
    lineHeight: "1.6",
    customPaddingTop: "12px",
    customPaddingBottom: "12px",
    customPaddingLeft: "20px",
    customPaddingRight: "20px",
    border: { width: "2px", style: "dashed", color: "#334455", plugin: "keep" },
    borderRadius: { all: "7px" },
    customCss: "opacity:.7;",
  };
  canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        {
          id: "group",
          type: "core/buttons",
          children: [{ id: "button", type: "core/button", attrs }],
        },
        { id: "p", type: "core/paragraph", attrs: { text: '普通<a href="/link">链接</a>' } },
      ],
    },
  });
  const node = () => canvas.view.state.doc.firstChild!.firstChild!;
  const dom = host.querySelector<HTMLElement>(".np-block-button")!;
  const box = () => canvas.view.nodeDOM(1) as HTMLElement;
  expect(box().classList.contains("np-block-button-box")).toBe(true);
  expect(box().style.getPropertyValue("--np-button-width")).toBe(
    "calc(25% - var(--np-style-block-gap,.5em) * (1 - 25 / 100))",
  );
  const store = createStore(canvas, null);
  const overridden = [{ slug: "25", name: "主题宽度", value: "40%" }];
  store.setPalette({ colors: [], fontSizes: [], spacing: [], buttonWidths: overridden });
  expect(box().style.getPropertyValue("--np-button-width")).toBe(
    "calc(40% - var(--np-style-block-gap,.5em) * (1 - 40 / 100))",
  );
  expect(box().style.getPropertyValue("--np-button-vertical")).toBe("40%");
  expect(node().attrs.buttonWidth).toBe("var:preset|dimension|25");
  expect(dom.style.color).toBe("rgb(18, 52, 86)");
  expect(dom.style.fontSize).toBe("var(--npe-font-size-21px,21px)");
  expect(dom.style.paddingLeft).toBe("20px");
  expect(dom.style.borderWidth).toBe("2px");
  expect(dom.style.borderRadius).toBe("7px");
  expect(dom.style.opacity).toBe("0.7");
  expect(host.querySelector<HTMLElement>(".np-block-buttons")!.style.color).toBe("");
  expect(host.querySelector<HTMLAnchorElement>('a[href="/link"]')!.style.color).toBe("");
  const source = () => blockHtmlSource(canvas.codec, node())!;
  const original = source();
  const template = document.createElement("template");
  template.innerHTML = original;
  const wrapper = template.content.firstElementChild!;
  const link = wrapper.firstElementChild!;
  expect(wrapper.className).toBe("wp-block-button author is-style-outline has-custom-css");
  expect(wrapper.hasAttribute("style")).toBe(false);
  expect(link.classList.contains("has-custom-font-size")).toBe(true);
  expect(link.classList.contains("has-text-align-center")).toBe(true);
  expect(link.getAttribute("style")).toContain("font-size:21px");
  expect(link.getAttribute("style")).not.toContain("opacity");
  expect(link.getAttribute("style")).not.toMatch(/(?:^|;)width:/);
  link.setAttribute("href", "/changed");
  link.innerHTML = "更新<strong>按钮</strong>";
  expect(applyBlockHtml(canvas.view, canvas.codec, "button", original, wrapper.outerHTML)).toBe(
    "ok",
  );
  const saved = canvas.getTree();
  expect(saved.blocks[0]!.children![0]!.attrs).toEqual({
    ...attrs,
    text: "更新<strong>按钮</strong>",
    url: "/changed",
  });
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(source()).toBe(original);
  expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  canvas.setTree(saved);
  expect(source()).toContain('href="/changed"');
  expect(node().attrs.customCss).toBe("opacity:.7;");
  canvas.view.dispatch(
    canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 1)),
  );
  const beforeWidth = source();
  for (const [width, vertical] of [
    ["40%", "40%"],
    ["180px", "180px"],
    ["0px", "0px"],
    ["0%", "0%"],
    ["0", "0px"],
    ["var:preset|dimension|100", "100%"],
    [null, ""],
  ] as const) {
    canvas.view.dispatch(closeHistory(canvas.view.state.tr));
    setBlockAttrs({ buttonWidth: width })(canvas.view.state, canvas.view.dispatch);
    expect(source()).toBe(beforeWidth);
    expect(box().style.getPropertyValue("--np-button-vertical")).toBe(vertical);
    expect(box().style.getPropertyValue("--np-button-basis")).toBe(
      width === null ? "" : vertical === "100%" ? "100%" : "auto",
    );
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(node().attrs.buttonWidth).toBe("var:preset|dimension|25");
  }
  expect(buttonWidthStyle("0")).toBeNull();
  expect(buttonWidthStyle("0", undefined, false, true)).toBe(
    "--np-button-width:0px;--np-button-vertical:0px;--np-button-basis:auto",
  );
  expect(buttonWidthStyle("var:preset|dimension|25", undefined, false, true)).toBe(
    "--np-button-width:calc(25% - var(--np-style-block-gap,.5em) * (1 - 25 / 100));--np-button-vertical:calc(25% - var(--np-style-block-gap,.5em) * (1 - 25 / 100));--np-button-basis:auto",
  );
  expect(buttonWidthStyle("var:preset|dimension|100", undefined, false, true)).toBe(
    "--np-button-width:100%;--np-button-vertical:100%;--np-button-basis:auto",
  );
  expect(
    buttonWidthStyle("var:preset|dimension|zero", [{ slug: "zero", name: "零", value: "0" }]),
  ).toBe("--np-button-width:0px;--np-button-vertical:0px;--np-button-basis:auto");
  for (const invalid of ["-1px", "calc(1px)", "var:preset|dimension|a\n", "1px;color:red"])
    expect(buttonWidthStyle(invalid)).toBeNull();
  for (const invalid of [
    source().replace('href="/changed"', 'href="javascript:alert(1)"'),
    source().replace('style="border-', 'onclick="alert(1)" style="border-'),
    source().replace("font-size:21px", "margin-top:20px;font-size:21px"),
  ])
    expect(applyBlockHtml(canvas.view, canvas.codec, "button", source(), invalid)).toBe("invalid");
  const copied = blockClipboardText(canvas.codec, new Slice(Fragment.from(node()), 0, 0));
  expect(parseBlockClipboard(copied)!.blocks[0]!.attrs!.buttonWidth).toBe(
    "var:preset|dimension|25",
  );
  const paste = new Event("paste", { bubbles: true, cancelable: true });
  Object.defineProperty(paste, "clipboardData", {
    value: {
      getData: (type: string) => (type === "text/plain" ? copied : ""),
      files: [],
      items: [],
    },
  });
  expect(canvas.view.pasteText(copied, paste as ClipboardEvent)).toBe(true);
  expect(canvas.getTree().blocks[0]!.children).toHaveLength(1);
  expect(canvas.getTree().blocks[0]!.children![0]!.id).not.toBe("button");
  expect(
    canvas
      .getTree()
      .blocks[0]!.children!.every(
        (button) => button.attrs!.buttonWidth === "var:preset|dimension|25",
      ),
  ).toBe(true);
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  pasteBlockStyles(
    canvas.codec,
    ["button"],
    [{ id: "width-source", type: "core/button", attrs: { buttonWidth: "180px" } }],
  )(canvas.view.state, canvas.view.dispatch);
  expect(node().attrs.buttonWidth).toBe("180px");
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  setBlockAttrs({ [BINDINGS_ATTR]: { buttonWidth: { source: "test" } } })(
    canvas.view.state,
    canvas.view.dispatch,
  );
  pasteBlockStyles(
    canvas.codec,
    ["button"],
    [{ id: "width-source", type: "core/button", attrs: { buttonWidth: "180px" } }],
  )(canvas.view.state, canvas.view.dispatch);
  expect(node().attrs.buttonWidth).toBe("var:preset|dimension|25");
});

it("按钮组双轴间距独立覆盖主题，预设安全投射，粘贴和清除可撤销且绑定保留", () => {
  const host = document.createElement("div");
  document.body.append(host);
  canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        {
          id: "buttons",
          type: "core/buttons",
          attrs: {
            buttonGap: { top: "var:preset|spacing|30", left: "0" },
          },
          children: [{ id: "button", type: "core/button", attrs: { text: "按钮" } }],
        },
      ],
    },
  });
  const dom = () => canvas.view.nodeDOM(0) as HTMLElement;
  expect(dom().classList.contains("np-block-buttons")).toBe(true);
  expect(dom().style.rowGap).toBe("var(--np-spacing-30)");
  expect(dom().style.columnGap).toBe("0px");
  for (const value of [
    "-1px",
    "calc(1px)",
    "var(--bad)",
    "1px;color:red",
    " 1px",
    "1PX",
    "var:preset|spacing|30\n",
    "1".repeat(129) + "px",
  ])
    expect(buttonGapValue(value)).toBeNull();
  for (const value of ["0", "0px", "1.5em", ".5rem", "20%", "2vw", "3vh"])
    expect(buttonGapValue(value)).toBe(value);
  canvas.view.dispatch(
    canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
  );
  const source: Block = {
    id: "source",
    type: "core/buttons",
    attrs: { buttonGap: { top: "12px", left: "var:preset|spacing|50", bottom: "99px" } },
  };
  expect(
    pasteBlockStyles(canvas.codec, ["buttons"], [source])(canvas.view.state, canvas.view.dispatch),
  ).toBe(true);
  expect(canvas.getTree().blocks[0]!.attrs!.buttonGap).toEqual({
    top: "12px",
    left: "var:preset|spacing|50",
  });
  expect(dom().style.rowGap).toBe("12px");
  expect(dom().style.columnGap).toBe("var(--np-spacing-50)");
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(dom().style.rowGap).toBe("var(--np-spacing-30)");
  expect(dom().style.columnGap).toBe("0px");
  canvas.view.dispatch(closeHistory(canvas.view.state.tr));
  setBlockAttrs({ buttonGap: null })(canvas.view.state, canvas.view.dispatch);
  expect(dom().style.rowGap).toBe("");
  expect(dom().style.columnGap).toBe("");
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(dom().style.columnGap).toBe("0px");
  expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(dom().style.columnGap).toBe("");
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  setBlockAttrs({ [BINDINGS_ATTR]: { buttonGap: { source: "test" } } })(
    canvas.view.state,
    canvas.view.dispatch,
  );
  const before = canvas.getTree();
  pasteBlockStyles(canvas.codec, ["buttons"], [source])(canvas.view.state, canvas.view.dispatch);
  expect(canvas.getTree()).toEqual(before);
});

it("代码呈现排版背景边框和语言，样式粘贴过滤全宽与横向外边距且保留正文", () => {
  const host = document.createElement("div");
  document.body.append(host);
  const literal = "  <tag>\n\n &\t文字";
  const source: Block = {
    id: "source",
    type: "core/paragraph",
    attrs: {
      text: "来源",
      blockWidth: "full",
      className: "alignfull example",
      customFontSize: "21px",
      lineHeight: "1.6",
      customGradient: "linear-gradient(#123,#fff)",
      customMarginTop: "12px",
      customMarginLeft: "25px",
      customPaddingLeft: "8px",
      border: { width: "2px", style: "dashed" },
      customCss: "opacity:.7;",
    },
  };
  canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        {
          id: "code",
          type: "core/code",
          attrs: { text: literal, language: "html", anchor: "code-anchor" },
        },
      ],
    },
  });
  expect(
    pasteBlockStyles(
      canvas.codec,
      ["code"],
      [source],
      true,
    )(canvas.view.state, canvas.view.dispatch),
  ).toBe(true);
  const node = canvas.view.state.doc.firstChild!;
  expect(node.attrs.blockWidth).toBeNull();
  expect(node.attrs.className).toBe("example");
  expect(node.attrs.customMarginLeft).toBeUndefined();
  expect(node.textContent).toBe(literal);
  const pre = canvas.view.nodeDOM(0) as HTMLElement;
  expect(pre.classList.contains("np-block-code")).toBe(true);
  expect(pre.dataset.language).toBe("html");
  expect(pre.id).toBe("code-anchor");
  expect(pre.style.fontSize).toBe("var(--npe-font-size-21px,21px)");
  expect(pre.style.lineHeight).toBe("1.6");
  expect(pre.style.marginTop).toBe("12px");
  expect(pre.style.marginLeft).toBe("");
  expect(pre.style.paddingLeft).toBe("8px");
  expect(pre.style.borderWidth).toBe("2px");
  expect(pre.style.borderStyle).toBe("dashed");
  expect(pre.style.backgroundImage).not.toBe("");
  expect(pre.style.opacity).toBe("0.7");
  expect(pre.querySelector("code")!.textContent).toBe(literal);
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(canvas.getTree().blocks[0]!.attrs).toEqual({
    text: literal,
    language: "html",
    anchor: "code-anchor",
  });
  const nested = "  opacity:.7; & strong { color:#123456; }  ";
  const generated = scopedBlockCss(nested)!.className;
  const nestedSource = {
    ...source,
    attrs: { ...source.attrs, customCss: nested, className: `example ${generated}` },
  };
  const paste = (allowCss: boolean, css = nested) =>
    pasteBlockStyles(
      canvas.codec,
      ["code"],
      [{ ...nestedSource, attrs: { ...nestedSource.attrs, customCss: css } }],
      allowCss,
    )(canvas.view.state, canvas.view.dispatch);
  paste(false);
  expect(canvas.getTree().blocks[0]!.attrs!.customCss).toBeUndefined();
  paste(true);
  expect(canvas.getTree().blocks[0]!.attrs!.customCss).toBe(nested);
  expect(canvas.getTree().blocks[0]!.attrs!.className).toBe("example");
  paste(true, "& strong { background:url(https://example.test/image); }");
  expect(canvas.getTree().blocks[0]!.attrs!.customCss).toBe(nested);
  canvas.view.dispatch(
    canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, { customCss: { source: "test" } }),
  );
  paste(true, "opacity:.2;");
  expect(canvas.getTree().blocks[0]!.attrs!.customCss).toBe(nested);
  expect(canvas.view.state.doc.firstChild!.textContent).toBe(literal);
});

it("颜色在真实画布中修改、撤销、跨类型复制与保存重开，成对保护绑定并保留未知数据", async () => {
  const fetcher = vi
    .fn<typeof fetch>()
    .mockResolvedValueOnce(
      new Response(
        JSON.stringify({
          colors: [
            { slug: "paper", name: "纸色", value: "#fafafa" },
            { slug: "ink", name: "墨色", value: "#222222" },
          ],
          buttonWidths: [
            { slug: "25", name: "主题宽度", value: "40%" },
            { slug: "unsafe", name: "不安全", value: "calc(1px)" },
          ],
          fontSizes: [],
          spacing: [],
        }),
      ),
    )
    .mockResolvedValueOnce(
      new Response(JSON.stringify({ colors: [], fontSizes: [], spacing: [] })),
    );
  const palette = await loadPalette("/api/v1", fetcher);
  expect(palette.buttonWidths).toEqual([{ slug: "25", name: "主题宽度", value: "40%" }]);
  const definitions = CORE_BLOCKS.map((definition) => {
    if (["core/paragraph", "core/heading", "core/list"].includes(definition.name))
      return { ...definition, styles: [{ name: "boxed", label: "带框" }] };
    if (definition.name === "core/group")
      return { ...definition, supports: { ...definition.supports, textColor: false } };
    return definition;
  });
  const typography = { fontWeight: "600", lineHeight: "1.6", style: "boxed" };
  const typographyCss = { "font-weight": "600", "line-height": "1.6" };
  const source: Block = {
    id: "source",
    type: "core/paragraph",
    name: "颜色来源",
    v: 2,
    attrs: {
      text: "来源<strong>正文</strong>",
      customBackgroundColor: "#aBc",
      customTextColor: "#1234",
      ...typography,
      future: { colorSpace: "来源扩展" },
    },
    bindings: { text: { source: "core/field", args: { key: "body" } } },
  };
  const presetColors = {
    backgroundColor: palette.colors[0]!.slug,
    customBackgroundColor: "#456",
    textColor: palette.colors[1]!.slug,
    customTextColor: "#789a",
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
      ...presetColors,
      fontWeight: "500",
      lock: { move: true, remove: true },
      future: { colorSpace: "目标扩展" },
    },
    bindings: { text: { source: "core/field", args: { key: "title" } } },
  };
  const list: Block = {
    id: "list",
    type: "core/list",
    name: "保留列表名称",
    attrs: { ordered: true, start: 4, templateLock: "all", ...presetColors },
    children: [
      {
        id: "item",
        type: "core/list-item",
        name: "透明列表项",
        attrs: {
          text: "保留<strong>子树正文</strong>",
          customBackgroundColor: "#0000",
          customTextColor: "#00000000",
          future: { alpha: 0 },
        },
        bindings: { text: { source: "core/field", args: { key: "item" } } },
      },
    ],
  };
  const bindingCases = [
    { field: "textColor", protectedAttrs: { textColor: "ink", customTextColor: "#789a" } },
    { field: "customTextColor", protectedAttrs: { textColor: "ink", customTextColor: "#789a" } },
    {
      field: "backgroundColor",
      protectedAttrs: { backgroundColor: "paper", customBackgroundColor: "#456" },
    },
    {
      field: "customBackgroundColor",
      protectedAttrs: { backgroundColor: "paper", customBackgroundColor: "#456" },
    },
  ];
  const boundBlocks: Block[] = bindingCases.map(({ field }) => ({
    ...heading,
    id: `bound-${field}`,
    name: `保留绑定-${field}`,
    attrs: { ...heading.attrs, anchor: `bound-${field}` },
    bindings: {
      ...heading.bindings,
      [field]: { source: "theme/color", args: { key: field, future: { mode: "dynamic" } } },
    },
  }));
  const removedPreset: Block = {
    id: "removed-preset",
    type: "core/paragraph",
    attrs: {
      text: "已移除的预设仍优先",
      ...presetColors,
      backgroundColor: "removed-paper",
      textColor: "removed-ink",
      ...typography,
    },
  };
  const limited: Block = {
    id: "limited",
    type: "core/group",
    name: "仅支持背景",
    attrs: {
      tagName: "section",
      anchor: "limited-anchor",
      customBackgroundColor: "#654321",
      textColor: "unsupported-ink",
      customTextColor: "#abcdef",
      future: { value: 7 },
    },
    children: [{ id: "limited-child", type: "core/paragraph", attrs: { text: "保留子段" } }],
  };
  const unsupported: Block = {
    id: "unsupported",
    type: "core/markdown",
    attrs: { text: "没有颜色能力", ...presetColors, fontWeight: "700", future: { value: 8 } },
  };
  const unknown: Block = {
    id: "unknown",
    type: "future/colors",
    name: "未知颜色区块",
    attrs: { ...presetColors, future: { value: 9 } },
    bindings: { textColor: { source: "future/color", args: { key: "unknown" } } },
    children: [{ id: "unknown-child", type: "future/child", attrs: { value: 1 } }],
  };
  const malicious: Block[] = [
    {
      customBackgroundColor: "#fff;background-image:url(https://invalid.example/pixel)",
      customTextColor: "#abc;color:red",
    },
    { customBackgroundColor: "url(javascript:alert(1))", customTextColor: "expression(alert(1))" },
    { customBackgroundColor: "#abc\r", customTextColor: "#12345678\n" },
    { customBackgroundColor: "#abc\u2028", customTextColor: "#abc\u2029" },
    { customBackgroundColor: "#12345", customTextColor: "#1234567" },
    { customBackgroundColor: "#123456789", customTextColor: "red" },
    { customBackgroundColor: ["#fff"], customTextColor: { value: "#fff" } },
  ].map((attrs, index) => ({
    id: `malicious-${index}`,
    type: "core/paragraph",
    attrs: {
      text: "保留非法原始颜色",
      backgroundColor: "slug\n",
      textColor: 'ink" onclick="alert(1)',
      ...attrs,
    },
  }));
  const blank: Block = { id: "blank", type: "core/paragraph", attrs: { text: "未设置颜色" } };
  const initial: BlockTree = {
    v: 1,
    ignoredHookedBlocks: ["future/banner"],
    blocks: [
      source,
      heading,
      list,
      ...boundBlocks,
      removedPreset,
      limited,
      unsupported,
      unknown,
      ...malicious,
      blank,
    ],
  };
  const element = document.createElement("div");
  document.body.append(element);
  const onChange = vi.fn<(tree: BlockTree) => void>();
  canvas = createCanvas(element, { definitions, tree: initial, onChange });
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
  const copy = (id: string) => {
    select(id);
    return parseBlockClipboard(blockClipboardText(codec, view.state.selection.content()))!.blocks;
  };
  const expectUnrendered = () => {
    for (const block of [unsupported, unknown, ...malicious]) {
      expect(dom(block.id!).getAttribute("style"), block.id).toBeNull();
      expect(
        Array.from(dom(block.id!).classList).filter((name) => name.startsWith("has-")),
        block.id,
      ).toEqual([]);
    }
  };
  const expectCustom = (id: string, background: string, color: string) => {
    expect(css(id)).toEqual({ ...typographyCss, "background-color": background, color });
    expect(dom(id).classList.contains("is-style-boxed")).toBe(true);
    expect(Array.from(dom(id).classList).filter((name) => name.startsWith("has-"))).toEqual([
      "has-background",
      "has-text-color",
    ]);
  };

  expect(canvas.getTree()).toEqual(initial);
  expectCustom("source", "rgb(170, 187, 204)", "rgba(17, 34, 51, 0.267)");
  expect(css("heading")).toEqual({ "font-weight": "500" });
  expect(dom("heading").classList.contains("has-paper-background-color")).toBe(true);
  expect(dom("heading").classList.contains("has-ink-color")).toBe(true);
  expect(css("removed-preset")).toEqual(typographyCss);
  expect(dom("removed-preset").classList.contains("has-removed-paper-background-color")).toBe(true);
  expect(dom("removed-preset").classList.contains("has-removed-ink-color")).toBe(true);
  expect(css("item")).toEqual({
    "background-color": "rgba(0, 0, 0, 0)",
    color: "rgba(0, 0, 0, 0)",
  });
  expect(dom("item").tagName).toBe("LI");
  expect(dom("item").classList.contains("has-background")).toBe(true);
  expect(dom("item").classList.contains("has-text-color")).toBe(true);
  expect(dom("item").querySelector("p")!.getAttribute("style")).toBeNull();
  expect(css("limited")).toEqual({ "background-color": "rgb(101, 67, 33)" });
  expect(dom("limited").classList.contains("has-text-color")).toBe(false);
  expectUnrendered();

  // 同一画布串联两种颜色的 hex3/4/6/8；每次通过真实命令修改并撤销、重做。
  let editedSource = source;
  let edited = initial;
  select("source");
  for (const step of [
    {
      customBackgroundColor: "#0000",
      customTextColor: "#00000000",
      background: "rgba(0, 0, 0, 0)",
      color: "rgba(0, 0, 0, 0)",
    },
    {
      customBackgroundColor: "#1234",
      customTextColor: "#AABBCC",
      background: "rgba(17, 34, 51, 0.267)",
      color: "rgb(170, 187, 204)",
    },
    {
      customBackgroundColor: "#112233",
      customTextColor: "#12345678",
      background: "rgb(17, 34, 51)",
      color: "rgba(18, 52, 86, 0.47)",
    },
    {
      customBackgroundColor: "#12345678",
      customTextColor: "#ABC",
      background: "rgba(18, 52, 86, 0.47)",
      color: "rgb(170, 187, 204)",
    },
  ]) {
    const before = edited;
    const beforeCss = css("source");
    const depth = undoDepth(view.state);
    const changes = onChange.mock.calls.length;
    const patch = {
      customBackgroundColor: step.customBackgroundColor,
      customTextColor: step.customTextColor,
    };
    expect(run(setBlockAttrs(patch))).toBe(true);
    view.dispatch(closeHistory(view.state.tr));
    editedSource = { ...source, attrs: { ...source.attrs, ...patch } };
    edited = { ...initial, blocks: [editedSource, ...initial.blocks.slice(1)] };
    expect(canvas.getTree()).toEqual(edited);
    expectCustom("source", step.background, step.color);
    expect(undoDepth(view.state)).toBe(depth + 1);
    expect(onChange).toHaveBeenCalledTimes(changes + 1);
    expect(onChange).toHaveBeenLastCalledWith(edited);
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(run(undo)).toBe(true);
    expect(canvas.getTree()).toEqual(before);
    expect(css("source")).toEqual(beforeCss);
    expect(run(redo)).toBe(true);
    expect(canvas.getTree()).toEqual(edited);
    expectCustom("source", step.background, step.color);
  }

  // 预设覆盖自定义值，即使主题调色板里已没有该 slug；撤销后恢复内联颜色。
  expect(run(setBlockAttrs({ backgroundColor: "paper", textColor: "removed-ink" }))).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  expect(css("source")).toEqual(typographyCss);
  expect(dom("source").classList.contains("has-paper-background-color")).toBe(true);
  expect(dom("source").classList.contains("has-removed-ink-color")).toBe(true);
  expect(canvas.getTree().blocks[0]!.attrs).toEqual({
    ...editedSource.attrs,
    backgroundColor: "paper",
    textColor: "removed-ink",
  });
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(edited);
  expectCustom("source", "rgba(18, 52, 86, 0.47)", "rgb(170, 187, 204)");

  // 四种绑定分别保护整对字段，混合补丁仍能修改另一对未绑定的颜色。
  const incoming = {
    backgroundColor: "incoming-paper",
    customBackgroundColor: "#fed",
    textColor: "incoming-ink",
    customTextColor: "#1357",
  };
  for (const [index, binding] of bindingCases.entries()) {
    const block = boundBlocks[index]!;
    select(block.id!);
    const before = canvas.getTree();
    const depth = undoDepth(view.state);
    const changes = onChange.mock.calls.length;
    for (const field of Object.keys(binding.protectedAttrs))
      expect(run(setBlockAttrs({ [field]: incoming[field as keyof typeof incoming] }))).toBe(false);
    expect(canvas.getTree()).toEqual(before);
    expect(undoDepth(view.state)).toBe(depth);
    expect(onChange).toHaveBeenCalledTimes(changes);
    expect(run(setBlockAttrs(incoming))).toBe(true);
    view.dispatch(closeHistory(view.state.tr));
    const updated = { ...block, attrs: { ...block.attrs, ...incoming, ...binding.protectedAttrs } };
    expect(canvas.getTree()).toEqual({
      ...before,
      blocks: before.blocks.map((entry) => (entry.id === block.id ? updated : entry)),
    });
  }

  // 一个剪贴板来源跨类型广播，源未设置的预设会清除目标，全部目标只占一步撤销。
  const copied = copy("source");
  expect(copied).toEqual([editedSource]);
  const targets = [
    "heading",
    "list",
    ...boundBlocks.map((block) => block.id!),
    "limited",
    "unsupported",
    "unknown",
  ];
  const beforePaste = canvas.getTree();
  const depth = undoDepth(view.state);
  const changes = onChange.mock.calls.length;
  expect(run(pasteBlockStyles(codec, targets, copied))).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  const copiedAttrs = {
    customBackgroundColor: "#12345678",
    customTextColor: "#ABC",
    ...typography,
  };
  const copiedHeading: Block = {
    ...heading,
    attrs: {
      text: "目标<em>标题</em>",
      level: 3,
      anchor: "chapter",
      lock: { move: true, remove: true },
      future: { colorSpace: "目标扩展" },
      ...copiedAttrs,
    },
  };
  const copiedList: Block = {
    ...list,
    attrs: { ordered: true, start: 4, templateLock: "all", ...copiedAttrs },
  };
  const copiedBindings = boundBlocks.map((block, index) => ({
    ...block,
    attrs: {
      ...copiedHeading.attrs,
      anchor: `bound-${bindingCases[index]!.field}`,
      ...bindingCases[index]!.protectedAttrs,
    },
  }));
  const copiedLimited = {
    ...limited,
    attrs: { ...limited.attrs, customBackgroundColor: "#12345678", fontWeight: "600", lineHeight: "1.6" },
  };
  const expected: BlockTree = {
    ...initial,
    blocks: [
      editedSource,
      copiedHeading,
      copiedList,
      ...copiedBindings,
      removedPreset,
      copiedLimited,
      unsupported,
      unknown,
      ...malicious,
      blank,
    ],
  };
  expect(canvas.getTree()).toEqual(expected);
  expect(undoDepth(view.state)).toBe(depth + 1);
  expect(onChange).toHaveBeenCalledTimes(changes + 1);
  expect(onChange).toHaveBeenLastCalledWith(expected);
  expectCustom("heading", "rgba(18, 52, 86, 0.47)", "rgb(170, 187, 204)");
  expectCustom("list", "rgba(18, 52, 86, 0.47)", "rgb(170, 187, 204)");
  expect(dom("heading").tagName).toBe("H3");
  expect(dom("heading").id).toBe("chapter");
  expect(dom("list").tagName).toBe("OL");
  expect(dom("list").getAttribute("start")).toBe("4");
  expect(css("limited")).toEqual({ ...typographyCss, "background-color": "rgba(18, 52, 86, 0.47)" });
  expect(dom("limited").classList.contains("has-text-color")).toBe(false);
  expectUnrendered();
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(beforePaste);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(expected);

  // 老主题没有调色板与字体预设，实际 JSON 保存、销毁再打开仍保留自定义颜色与原始未知值。
  expect(await loadPalette("/api/v1", fetcher)).toEqual({
    colors: [],
    fontSizes: [],
    fontFamilies: [],
    spacing: [],
  });
  const serialized = JSON.stringify(canvas.getTree());
  canvas.destroy();
  canvas = createCanvas(element, { definitions, tree: JSON.parse(serialized), onChange });
  ({ view, codec } = canvas);
  expect(canvas.getTree()).toEqual(expected);
  expect(JSON.stringify(canvas.getTree())).toBe(serialized);
  expect(run(undo)).toBe(false);
  for (const id of ["source", "heading", "list"])
    expectCustom(id, "rgba(18, 52, 86, 0.47)", "rgb(170, 187, 204)");
  expect(css("item")).toEqual({
    "background-color": "rgba(0, 0, 0, 0)",
    color: "rgba(0, 0, 0, 0)",
  });
  expect(css("removed-preset")).toEqual(typographyCss);
  expect(dom("removed-preset").classList.contains("has-removed-ink-color")).toBe(true);
  expectUnrendered();

  // 无样式来源清空两对颜色及排版，绑定的一对与容器子树保持原样。
  const emptyStyles = copy("blank");
  expect(emptyStyles).toEqual([blank]);
  expect(run(pasteBlockStyles(codec, targets, emptyStyles))).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  const clearedHeading: Block = {
    ...heading,
    attrs: {
      text: "目标<em>标题</em>",
      level: 3,
      anchor: "chapter",
      lock: { move: true, remove: true },
      future: { colorSpace: "目标扩展" },
    },
  };
  const clearedBindings = boundBlocks.map((block, index) => ({
    ...block,
    attrs: {
      ...clearedHeading.attrs,
      anchor: `bound-${bindingCases[index]!.field}`,
      ...bindingCases[index]!.protectedAttrs,
    },
  }));
  const cleared: BlockTree = {
    ...initial,
    blocks: [
      editedSource,
      clearedHeading,
      { ...list, attrs: { ordered: true, start: 4, templateLock: "all" } },
      ...clearedBindings,
      removedPreset,
      {
        ...limited,
        attrs: {
          tagName: "section",
          anchor: "limited-anchor",
          textColor: "unsupported-ink",
          customTextColor: "#abcdef",
          future: { value: 7 },
        },
      },
      unsupported,
      unknown,
      ...malicious,
      blank,
    ],
  };
  expect(canvas.getTree()).toEqual(cleared);
  expect(undoDepth(view.state)).toBe(1);
  for (const id of ["heading", "list", "limited"]) {
    expect(css(id)).toEqual({});
    expect(dom(id).classList.contains("has-background")).toBe(false);
    expect(dom(id).classList.contains("has-text-color")).toBe(false);
    expect(dom(id).classList.contains("is-style-boxed")).toBe(false);
  }
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(expected);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(cleared);
  expect(onChange).toHaveBeenLastCalledWith(cleared);
});

it("文字渐变按 CSS 补齐隐式色标，画布保持预设组合、安全校验与成对绑定复制", () => {
  const fetcher = vi.spyOn(globalThis, "fetch");
  expect(parseGradient("linear-gradient(#123,#456,#789,#fff)")).toEqual({
    type: "linear",
    angle: 180,
    stops: [
      { color: "#123", position: 0 },
      { color: "#456", position: 100 / 3 },
      { color: "#789", position: 200 / 3 },
      { color: "#fff", position: 100 },
    ],
  });
  expect(
    parseGradient("radial-gradient(#123 20%,#456,#789,#fff 80%)")?.stops.map((s) => s.position),
  ).toEqual([20, 40, 60, 80]);
  expect(parseGradient("radial-gradient(#123,#fff)")?.angle).toBe(135);
  const host = document.createElement("div");
  document.body.append(host);
  const value = "linear-gradient(#123,#fff)";
  const source = {
    id: "p",
    type: "core/paragraph",
    attrs: { text: "来源", customGradient: value, backgroundColor: "paper" },
  };
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        source,
        {
          id: "h",
          type: "core/heading",
          attrs: {
            text: "标题",
            gradient: "sunset",
            customGradient: value,
            backgroundColor: "paper",
          },
        },
        {
          id: "custom",
          type: "core/paragraph",
          attrs: { text: "纯色", gradient: "sunset", customBackgroundColor: "#abcdef" },
        },
        ...["gradient", "customGradient"].map((field) => ({
          id: field,
          type: "core/heading",
          attrs: { text: "绑定", gradient: "old" },
          bindings: { [field]: { source: "test" } },
        })),
        ...[
          "linear-gradient(url(https://example.test/a),#fff)",
          "linear-gradient(#123 70%,#fff 20%)",
          "linear-gradient(#000,#fff);background:url(x)",
          "radial-gradient(#000,var(--evil))",
        ].map((customGradient, i) => ({
          id: `unsafe-${i}`,
          type: "core/paragraph",
          attrs: { text: "拒绝", customGradient },
        })),
      ],
    },
  });
  try {
    const dom = (id: string) => {
      let found = 0;
      canvas.view.state.doc.forEach((node, pos) => {
        if (node.attrs.id === id) found = pos;
      });
      return canvas.view.nodeDOM(found) as HTMLElement;
    };
    expect(dom("p").style.backgroundImage).toBe(
      "linear-gradient(rgb(17, 34, 51), rgb(255, 255, 255))",
    );
    expect(dom("p").classList.contains("has-paper-background-color")).toBe(false);
    expect(dom("h").classList.contains("has-sunset-gradient-background")).toBe(true);
    expect(dom("h").classList.contains("has-paper-background-color")).toBe(true);
    expect(dom("h").style.backgroundImage).toBe("");
    expect(dom("custom").style.backgroundColor).toBe("rgb(171, 205, 239)");
    expect(dom("custom").classList.contains("has-sunset-gradient-background")).toBe(true);
    for (let i = 0; i < 4; i++) expect(dom(`unsafe-${i}`).style.backgroundImage).toBe("");
    const run = pasteBlockStyles(canvas.codec, ["h", "gradient", "customGradient"], [source]);
    expect(run(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(canvas.view.state.doc.child(1).attrs.customGradient).toBe(value);
    expect(canvas.view.state.doc.child(1).attrs.gradient).toBeNull();
    expect(canvas.view.state.doc.child(3).attrs.gradient).toBe("old");
    expect(canvas.view.state.doc.child(4).attrs.gradient).toBe("old");
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(canvas.view.state.doc.child(1).attrs.gradient).toBe("sunset");
    expect(fetcher).not.toHaveBeenCalled();
  } finally {
    canvas.destroy();
    host.remove();
    fetcher.mockRestore();
  }
});

it("文字边框按 SDK 安全投影，复制完整记录但保护绑定并保留身份与扩展元数据", () => {
  const attrs = {
    text: "参考文字",
    border: { color: "var:preset|color|accent-1", style: "dashed", width: "2px", future: "source" },
    borderRadius: {
      all: "4px",
      topLeft: "5px",
      topRight: "7px",
      bottomLeft: "0",
      bottomRight: "3px",
    },
    borderTop: { color: "#778899", style: "solid", width: "1px" },
    borderLeft: { color: "var:preset|color|accent-1" },
  };
  expect(borderDeclarations(attrs)).toEqual({
    "border-color": "var(--np-color-accent-1)",
    "border-style": "dashed",
    "border-width": "2px",
    "border-radius": "4px",
    "border-top-left-radius": "5px",
    "border-top-right-radius": "7px",
    "border-bottom-left-radius": "0",
    "border-bottom-right-radius": "3px",
    "border-top-color": "#778899",
    "border-top-style": "solid",
    "border-top-width": "1px",
    "border-left-color": "var(--np-color-accent-1)",
  });
  const source = { id: "p", type: "core/paragraph", attrs };
  const heading = {
    id: "h",
    type: "core/heading",
    name: "保留名称",
    visibility: { viewport: { mobile: false } },
    attrs: {
      text: "保留正文",
      level: 3,
      anchor: "chapter",
      pluginData: { keep: true },
      border: { width: "9px" },
    },
  };
  const tree: BlockTree = {
    v: 1,
    blocks: [
      source,
      heading,
      { ...heading, id: "bound", bindings: { borderTop: { source: "test" } } },
      {
        id: "unsafe",
        type: "core/paragraph",
        attrs: {
          text: "不安全",
          border: { width: "-1px", color: "url(https://example.test/image)", style: "double" },
          borderTop: [{ width: "2px" }],
          borderRadius: { all: "1px; color:red", topLeft: "calc(1px + 1rem)" },
        },
      },
    ],
  };
  const host = document.createElement("div");
  document.body.append(host);
  canvas = createCanvas(host, { definitions: CORE_BLOCKS, tree });
  const dom = (index: number) => {
    let pos = 0;
    for (let i = 0; i < index; i++) pos += canvas.view.state.doc.child(i).nodeSize;
    return canvas.view.nodeDOM(pos) as HTMLElement;
  };
  expect(dom(0).classList.contains("has-border-color")).toBe(true);
  expect(dom(0).classList.contains("has-accent-1-border-color")).toBe(true);
  expect(dom(0).style.borderTopWidth).toBe("1px");
  expect(dom(0).style.borderBottomRightRadius).toBe("3px");
  expect(dom(3).style.cssText).toBe("");
  expect(dom(3).classList.contains("has-border-color")).toBe(false);
  expect(
    pasteBlockStyles(
      canvas.codec,
      ["h", "bound"],
      [source],
    )(canvas.view.state, canvas.view.dispatch),
  ).toBe(true);
  const copied = canvas.getTree().blocks[1]!;
  expect(copied).toMatchObject({
    ...heading,
    attrs: {
      ...heading.attrs,
      border: { color: "var:preset|color|accent-1", style: "dashed", width: "2px" },
      borderTop: attrs.borderTop,
      borderRadius: attrs.borderRadius,
    },
  });
  expect(copied.attrs!.border).not.toHaveProperty("future");
  expect(canvas.getTree().blocks[2]!.attrs!.border).toEqual({ width: "9px" });
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(canvas.getTree()).toEqual(tree);
  expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  const saved = canvas.getTree();
  canvas.setTree(saved);
  expect(canvas.getTree()).toEqual(saved);
});
