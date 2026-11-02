import type { Block, BlockTree } from "@netpress/editor-sdk";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { spacingPatch, spacingValues } from "../schema/spacing";
import { blockClipboardText, parseBlockClipboard } from "../serialize/clipboard";
import { setBlockAttrs } from "./blocks";
import { createCanvas, type Canvas } from "./create";
import { pasteBlockStyles } from "./styles";

let canvas: Canvas;
afterEach(() => {
  canvas?.destroy();
  document.body.replaceChildren();
});

it("四边间距在真实画布读取旧值、编辑拆分、跨类型复制、撤销与保存重开，并保护绑定及未知数据", () => {
  const paddingFields = [
    "padding",
    "paddingTop",
    "customPaddingTop",
    "paddingBottom",
    "customPaddingBottom",
    "paddingLeft",
    "customPaddingLeft",
    "paddingRight",
    "customPaddingRight",
  ];
  const marginPairs = [
    ["marginTop", "customMarginTop"],
    ["marginBottom", "customMarginBottom"],
    ["marginLeft", "customMarginLeft"],
    ["marginRight", "customMarginRight"],
  ];
  const allFields = [...paddingFields, ...marginPairs.flat()];
  const seeded = Object.fromEntries(
    allFields.map((name) => [name, name.startsWith("custom") ? "9px" : "old"]),
  );
  const source: Block = {
    id: "source",
    type: "core/paragraph",
    v: 2,
    name: "旧间距来源",
    attrs: {
      text: "来源<strong>正文</strong>",
      padding: "30",
      paddingBottom: "removed-bottom",
      customPaddingRight: "7px",
      marginTop: "removed-top",
      customMarginTop: "2px",
      customMarginLeft: "-3%",
      future: { spacing: "来源扩展" },
    },
    bindings: { text: { source: "core/field", args: { key: "body" } } },
  };
  const legacy: Block = {
    id: "legacy",
    type: "core/paragraph",
    attrs: { text: "不编辑旧值", padding: "removed-legacy" },
  };
  const heading: Block = {
    id: "heading",
    type: "core/heading",
    v: 3,
    name: "保留标题名称",
    visibility: { viewport: { mobile: false } },
    ignoredHookedBlocks: ["future/after"],
    attrs: {
      ...seeded,
      text: "目标<em>标题</em>",
      level: 3,
      anchor: "chapter",
      lock: { move: true, remove: true },
      future: { value: 1 },
    },
    bindings: { text: { source: "core/field", args: { key: "title" } } },
  };
  const list: Block = {
    id: "list",
    type: "core/list",
    attrs: { ...seeded, ordered: true, start: 4, templateLock: "all" },
    children: [
      {
        id: "item",
        type: "core/list-item",
        attrs: { text: "子项", customPaddingLeft: ".5em", customMarginRight: "-2vh" },
      },
    ],
  };
  const group: Block = {
    id: "group",
    type: "core/group",
    name: "仅上下外边距",
    attrs: { ...seeded, tagName: "section", anchor: "group-anchor", future: { value: 2 } },
    children: [{ id: "child", type: "core/paragraph", attrs: { text: "保留子树" } }],
  };
  const unsupported: Block = {
    id: "unsupported",
    type: "core/markdown",
    attrs: { source: "无间距能力", ...seeded },
  };
  const unknown: Block = {
    id: "unknown",
    type: "future/spacing",
    name: "未知区块",
    attrs: { ...seeded, future: 3 },
    children: [{ id: "unknown-child", type: "future/child", attrs: { value: 1 } }],
  };
  // 每一种 padding 绑定都保护整组；margin 的预设或自定义值绑定都保护对应的一对。
  const bindingCases = [
    ...paddingFields.map((field) => ({ field, protectedFields: paddingFields })),
    ...marginPairs.flatMap((pair) => pair.map((field) => ({ field, protectedFields: pair }))),
  ];
  const bound = bindingCases.map(({ field }): Block => ({
    ...heading,
    id: `bound-${field}`,
    name: `保留绑定-${field}`,
    bindings: {
      ...heading.bindings,
      [field]: { source: "theme/spacing", args: { key: field, future: { mode: "dynamic" } } },
    },
  }));
  const invalid = [
    "-1px",
    "1",
    "auto",
    "calc(1px + 2px)",
    "1px;color:red",
    "url(javascript:alert(1))",
    " 1px",
    "1px\n",
    "1rem\u2028",
    "1PX",
    "NaNpx",
    ["1px"],
    { value: "1px" },
  ].map((value, index): Block => ({
    id: `invalid-${index}`,
    type: "core/paragraph",
    attrs: {
      text: "非法值保留原样",
      padding: "slug\n",
      paddingTop: 'bad"slug',
      customPaddingTop: value,
      customMarginTop: value === "-1px" ? "--1px" : value,
    },
  }));
  const units: Block = {
    id: "units",
    type: "core/paragraph",
    attrs: {
      text: "合法单位",
      customPaddingTop: "0",
      customPaddingBottom: "1px",
      customPaddingLeft: "2%",
      customMarginTop: "-1.5rem",
      customMarginBottom: "-2vw",
      customMarginLeft: "3vh",
    },
  };
  // 分开承载单位示例，避免 jsdom cssstyle 把四边长属性错误合并为 shorthand。
  const fractional: Block = {
    id: "fractional",
    type: "core/paragraph",
    attrs: { text: "省略前导零", customPaddingRight: ".5em", customMarginRight: "-.5em" },
  };
  const blank: Block = { id: "blank", type: "core/paragraph", attrs: { text: "未设置间距" } };
  const initial: BlockTree = {
    v: 1,
    ignoredHookedBlocks: ["future/banner"],
    blocks: [
      source,
      legacy,
      heading,
      list,
      group,
      unsupported,
      unknown,
      ...bound,
      ...invalid,
      units,
      fractional,
      blank,
    ],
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
  const select = (id: string) =>
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, position(id))));
  const block = (id: string) => canvas.getTree().blocks.find((entry) => entry.id === id)!;
  const copy = (id: string) => {
    select(id);
    return parseBlockClipboard(blockClipboardText(codec, view.state.selection.content()))!.blocks;
  };
  const expectUnrendered = () => {
    for (const entry of [unsupported, unknown, ...invalid]) {
      expect(dom(entry.id!).getAttribute("style"), entry.id).toBeNull();
      expect(
        Array.from(dom(entry.id!).classList).filter((name) => /^has-(padding|margin)/.test(name)),
        entry.id,
      ).toEqual([]);
    }
  };

  expect(canvas.getTree()).toEqual(initial);
  expect(spacingValues("padding", view.state.doc.nodeAt(position("source"))!.attrs)).toEqual({
    top: { preset: "30", custom: null },
    bottom: { preset: "removed-bottom", custom: null },
    left: { preset: "30", custom: null },
    right: { preset: null, custom: "7px" },
  });
  expect(copy("legacy")).toEqual([legacy]);
  expect(canvas.getTree()).toEqual(initial);
  expect(onChange).not.toHaveBeenCalled();
  expect(dom("source").classList.contains("has-padding-30")).toBe(true);
  expect(dom("source").classList.contains("has-margin-top-removed-top")).toBe(true);
  expect(dom("source").style.marginTop).toBe("");
  expect(dom("source").style.paddingRight).toBe("7px");
  for (const [name, value] of Object.entries({
    paddingTop: "0px",
    paddingBottom: "1px",
    paddingLeft: "2%",
    marginTop: "-1.5rem",
    marginBottom: "-2vw",
    marginLeft: "3vh",
  }))
    expect(dom("units").style[name as keyof CSSStyleDeclaration], name).toBe(value);
  expect(dom("fractional").style.paddingRight).toBe("0.5em");
  expect(dom("fractional").style.marginRight).toBe("-0.5em");
  expect(dom("item").tagName).toBe("LI");
  expect(dom("item").style.paddingLeft).toBe("0.5em");
  expect(dom("item").style.marginRight).toBe("-2vh");
  expect(dom("item").querySelector("p")!.getAttribute("style")).toBeNull();
  expect(dom("group").classList.contains("has-margin-top-old")).toBe(true);
  expect(dom("group").classList.contains("has-margin-left-old")).toBe(false);
  expect(dom("group").style.marginLeft).toBe("");
  expectUnrendered();

  // 打开、读取并实际保存一次仍保留旧整体字段；首次轴向编辑才原子展开四边。
  const reopen = () => {
    const saved = JSON.stringify(canvas.getTree());
    canvas.destroy();
    canvas = createCanvas(element, { definitions: CORE_BLOCKS, tree: JSON.parse(saved), onChange });
    ({ view, codec } = canvas);
    expect(JSON.stringify(canvas.getTree())).toBe(saved);
    expect(run(undo)).toBe(false);
  };
  reopen();
  expect(canvas.getTree()).toEqual(initial);
  expect(run(pasteBlockStyles(codec, ["heading"], copy("legacy")))).toBe(true);
  expect(block("heading")).toEqual({
    ...heading,
    attrs: {
      text: heading.attrs!.text,
      level: 3,
      anchor: "chapter",
      lock: { move: true, remove: true },
      future: { value: 1 },
      padding: "removed-legacy",
    },
  });
  expect(dom("heading").classList.contains("has-padding-removed-legacy")).toBe(true);
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(initial);
  select("source");
  const changes = onChange.mock.calls.length;
  const patch = spacingPatch(
    "padding",
    view.state.doc.nodeAt(position("source"))!.attrs,
    ["top", "bottom"],
    { preset: null, custom: "1.5rem" },
  );
  expect(patch).toEqual({
    padding: null,
    paddingTop: null,
    customPaddingTop: "1.5rem",
    paddingBottom: null,
    customPaddingBottom: "1.5rem",
    paddingLeft: "30",
    customPaddingLeft: null,
    paddingRight: null,
    customPaddingRight: "7px",
  });
  expect(run(setBlockAttrs(patch))).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  expect(undoDepth(view.state)).toBe(1);
  expect(onChange).toHaveBeenCalledTimes(changes + 1);
  expect(view.state.selection).toBeInstanceOf(NodeSelection);
  expect(block("source").attrs).toEqual({
    text: source.attrs!.text,
    customPaddingTop: "1.5rem",
    customPaddingBottom: "1.5rem",
    paddingLeft: "30",
    customPaddingRight: "7px",
    marginTop: "removed-top",
    customMarginTop: "2px",
    customMarginLeft: "-3%",
    future: { spacing: "来源扩展" },
  });
  const expanded = canvas.getTree();
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(initial);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(expanded);
  expect(
    run(
      setBlockAttrs(
        spacingPatch("padding", block("source").attrs!, ["left"], {
          preset: "removed-side",
          custom: "4px",
        }),
      ),
    ),
  ).toBe(true);
  expect(
    run(
      setBlockAttrs(
        spacingPatch("margin", block("source").attrs!, ["left", "right"], {
          preset: null,
          custom: "-2vw",
        }),
      ),
    ),
  ).toBe(true);
  expect(
    run(
      setBlockAttrs(
        spacingPatch("margin", block("source").attrs!, ["bottom"], { preset: null, custom: "0" }),
      ),
    ),
  ).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  const editedSource: Block = {
    ...source,
    attrs: {
      text: source.attrs!.text,
      customPaddingTop: "1.5rem",
      customPaddingBottom: "1.5rem",
      paddingLeft: "removed-side",
      customPaddingLeft: "4px",
      customPaddingRight: "7px",
      marginTop: "removed-top",
      customMarginTop: "2px",
      customMarginBottom: "0",
      customMarginLeft: "-2vw",
      customMarginRight: "-2vw",
      future: { spacing: "来源扩展" },
    },
  };
  expect(block("source")).toEqual(editedSource);
  expect(dom("source").classList.contains("has-padding-30")).toBe(false);
  expect(dom("source").classList.contains("has-padding-left-removed-side")).toBe(true);
  expect(dom("source").style.paddingLeft).toBe("");
  expect(dom("source").style.paddingRight).toBe("7px");
  expect(dom("source").style.marginLeft).toBe("-2vw");
  expect(block("legacy")).toEqual(legacy);

  // 绑定阻止直接写预设和自定义值，且拒绝首次编辑所产生的整组 padding 迁移。
  for (const [index, binding] of bindingCases.entries()) {
    select(bound[index]!.id!);
    const before = canvas.getTree();
    const depth = undoDepth(view.state);
    const calls = onChange.mock.calls.length;
    for (const name of binding.protectedFields)
      expect(
        run(setBlockAttrs({ [name]: name.startsWith("custom") ? "5px" : "incoming" })),
        binding.field,
      ).toBe(false);
    if (paddingFields.includes(binding.field))
      expect(
        run(
          setBlockAttrs(
            spacingPatch("padding", block(bound[index]!.id!).attrs!, ["left"], {
              preset: null,
              custom: "5px",
            }),
          ),
        ),
      ).toBe(false);
    expect(canvas.getTree()).toEqual(before);
    expect(undoDepth(view.state)).toBe(depth);
    expect(onChange).toHaveBeenCalledTimes(calls);
  }

  // 剪贴板广播复制全部支持字段；不支持的方向和未知属性留在目标，整次只有一步撤销。
  const targets = [
    "heading",
    "list",
    "group",
    "unsupported",
    "unknown",
    ...bound.map((entry) => entry.id!),
  ];
  const copied = copy("source");
  expect(copied).toEqual([editedSource]);
  const beforePaste = canvas.getTree();
  const depth = undoDepth(view.state);
  const calls = onChange.mock.calls.length;
  expect(run(pasteBlockStyles(codec, targets, copied))).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  const expectedTarget = (target: Block, protectedFields: readonly string[] = []): Block => {
    const attrs = { ...target.attrs };
    for (const name of allFields) {
      if (
        protectedFields.includes(name) ||
        (target.type === "core/group" && marginPairs.slice(2).flat().includes(name))
      )
        continue;
      delete attrs[name];
      if (editedSource.attrs![name] != null) attrs[name] = editedSource.attrs![name];
    }
    return { ...target, attrs };
  };
  const expected: BlockTree = {
    ...beforePaste,
    blocks: beforePaste.blocks.map((entry) => {
      if (["heading", "list", "group"].includes(entry.id!)) return expectedTarget(entry);
      const index = bound.findIndex((target) => target.id === entry.id);
      return index < 0 ? entry : expectedTarget(entry, bindingCases[index]!.protectedFields);
    }),
  };
  expect(canvas.getTree()).toEqual(expected);
  expect(undoDepth(view.state)).toBe(depth + 1);
  expect(onChange).toHaveBeenCalledTimes(calls + 1);
  expect(onChange).toHaveBeenLastCalledWith(expected);
  expect(dom("heading").tagName).toBe("H3");
  expect(dom("heading").id).toBe("chapter");
  expect(dom("list").tagName).toBe("OL");
  expect(dom("list").getAttribute("start")).toBe("4");
  expect(dom("group").style.marginLeft).toBe("");
  expect(dom("group").style.marginBottom).toBe("0px");
  expectUnrendered();
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(beforePaste);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(expected);
  reopen();
  expect(canvas.getTree()).toEqual(expected);
  expect(block("legacy")).toEqual(legacy);
  expect(dom("legacy").classList.contains("has-padding-removed-legacy")).toBe(true);
  expect(dom("heading").style.paddingTop).toBe("1.5rem");
  expect(dom("heading").style.marginRight).toBe("-2vw");
  expectUnrendered();

  // 未设置来源恢复默认；绑定字段、未知字段及不支持方向仍原样保留。
  expect(run(pasteBlockStyles(codec, targets, copy("blank")))).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  const cleared = canvas.getTree();
  for (const id of ["heading", "list", "group", ...bound.map((entry) => entry.id!)]) {
    const before = expected.blocks.find((entry) => entry.id === id)!;
    const binding = bindingCases[bound.findIndex((entry) => entry.id === id)];
    const attrs = { ...before.attrs };
    for (const name of allFields) {
      if (
        binding?.protectedFields.includes(name) ||
        (id === "group" && marginPairs.slice(2).flat().includes(name))
      )
        continue;
      delete attrs[name];
    }
    expect(block(id)).toEqual({ ...before, attrs });
  }
  expect(block("unsupported")).toEqual(unsupported);
  expect(block("unknown")).toEqual(unknown);
  expect(undoDepth(view.state)).toBe(1);
  expect(dom("heading").getAttribute("style")).toBeNull();
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(expected);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(cleared);
});
