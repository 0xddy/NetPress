import type { Block, BlockTree } from "@netpress/editor-sdk";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { blockClipboardText, parseBlockClipboard } from "../serialize/clipboard";
import { setBlockAttrs } from "./blocks";
import { createCanvas, type Canvas } from "./create";
import { pasteBlockStyles } from "./styles";
import { setImageDimensions } from "./image-dimensions";
import { findById } from "../serialize/ids";
import { FieldEdit } from "../bindings/field-edits";

let canvas: Canvas;
afterEach(() => {
  canvas?.destroy();
  document.body.replaceChildren();
});

it("图片宽高连续历史保留全部正文，其他属性、正文、来源字段和历史导航均切开边界", () => {
  const host = document.createElement("div");
  const form = document.createElement("form");
  form.innerHTML = '<input name="field.label" data-np-binding-text="true" value="来源原文">';
  document.body.append(host, form);
  canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    bindingForm: form,
    tree: { v: 1, blocks: [
      { id: "a", type: "core/image", attrs: { src: "/a.png", width: "20PX", height: "auto", caption: "保留说明", link: "/target", future: { keep: true } } },
      { id: "p", type: "core/paragraph", attrs: { text: "正文" } },
      { id: "b", type: "core/image", attrs: { src: "/b.png", width: "40%", height: "auto" } },
    ] },
  });
  const { view } = canvas;
  const field = form.elements.namedItem("field.label") as HTMLInputElement;
  const initial = canvas.getTree();
  const select = (id: string) => view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, findById(view.state.doc, id)!.pos)));
  let time = 1000;
  const edit = (id: string, width: string) => {
    const target = findById(view.state.doc, id)!.node;
    expect(setImageDimensions(target, { width, height: null, aspectRatio: null, scale: null })(
      view.state, tr => view.dispatch(tr.setTime(time += 750)), view,
    )).toBe(true);
  };
  const run = (command: Command) => expect(command(view.state, view.dispatch, view)).toBe(true);
  const snapshot = () => ({ tree: canvas.getTree(), field: field.value });
  const checkHistory = (states: ReturnType<typeof snapshot>[]) => {
    expect(undoDepth(view.state)).toBe(states.length - 1);
    for (let i = states.length - 2; i >= 0; i--) { run(undo); expect(snapshot()).toEqual(states[i]); }
    for (let i = 1; i < states.length; i++) { run(redo); expect(snapshot()).toEqual(states[i]); }
  };
  const reset = () => { canvas.setTree(initial); field.value = "来源原文"; select("a"); };

  // 只改变选区不创建内容历史；宽高跨越 750ms 仍完整合并，重做包含最后一次修改。
  reset();
  const before = snapshot();
  edit("a", "8px"); select("p"); select("a"); edit("a", "0px");
  checkHistory([before, snapshot()]);

  // 同图其他属性、另一图片、正文及来源字段各占自己的步骤，不能吞入尺寸历史。
  for (const boundary of ["alt", "other-image", "text", "field"] as const) {
    reset();
    const states = [snapshot()];
    edit("a", "8px"); states.push(snapshot());
    if (boundary === "alt") run(setBlockAttrs({ alt: "新的替代文本" }));
    if (boundary === "other-image") edit("b", "45%");
    if (boundary === "text") {
      const paragraph = findById(view.state.doc, "p")!;
      view.dispatch(view.state.tr.insertText("!", paragraph.pos + 1));
    }
    if (boundary === "field") view.dispatch(view.state.tr.step(new FieldEdit("label", "来源原文", "来源新文")));
    states.push(snapshot());
    edit("a", "9px"); states.push(snapshot());
    checkHistory(states);
  }

  // 显式 closeHistory、撤销后的新编辑、重做后的新编辑及重开均有可靠边界。
  reset();
  const first = snapshot();
  edit("a", "8px"); const second = snapshot();
  view.dispatch(closeHistory(view.state.tr)); edit("a", "9px");
  checkHistory([first, second, snapshot()]);
  run(undo); expect(snapshot()).toEqual(second);
  edit("a", "10px"); checkHistory([first, second, snapshot()]);
  edit("a", "11px"); const afterRedoEdit = snapshot();
  run(undo); expect(canvas.getTree().blocks[0]!.attrs!.width).toBe("10px");
  run(redo); expect(snapshot()).toEqual(afterRedoEdit);
  canvas.setTree(canvas.getTree());
  expect(undoDepth(view.state)).toBe(0);
  edit("a", "12px"); run(undo); expect(snapshot()).toEqual(afterRedoEdit);

  // 普通文字仍以原有的 500ms 分组，而非图片控件的连续属性规则。
  reset();
  const p = findById(view.state.doc, "p")!.pos;
  view.dispatch(view.state.tr.insertText("1", p + 1).setTime(1000));
  view.dispatch(view.state.tr.insertText("2", p + 2).setTime(1100));
  const shortText = snapshot();
  view.dispatch(view.state.tr.insertText("3", p + 3).setTime(2000));
  expect(undoDepth(view.state)).toBe(2);
  run(undo); expect(snapshot()).toEqual(shortText);
  run(undo); expect(canvas.getTree()).toEqual(initial);
});

it("最小尺寸在同一画布编辑、复制、撤销与保存重开，保护绑定及未知原始数据", () => {
  // 模拟站点插件对标题、段落和列表分别声明双边、仅高度、仅宽度能力。
  const definitions = CORE_BLOCKS.map((definition) => {
    if (definition.name === "core/heading")
      return {
        ...definition,
        supports: { ...definition.supports, minHeight: true, minWidth: true },
      };
    if (definition.name === "core/paragraph")
      return {
        ...definition,
        supports: { ...definition.supports, minHeight: true, minWidth: false },
      };
    if (definition.name === "core/list")
      return {
        ...definition,
        supports: { ...definition.supports, minHeight: false, minWidth: true },
      };
    return definition;
  });
  const source: Block = {
    id: "source",
    type: "core/group",
    name: "尺寸来源",
    v: 2,
    attrs: { minHeight: "12px", minWidth: "30%", future: { layout: "来源扩展" } },
    children: [{ id: "source-child", type: "core/paragraph", attrs: { text: "来源子树" } }],
  };
  const heading: Block = {
    id: "heading",
    type: "core/heading",
    name: "保留标题名称",
    v: 3,
    visibility: { viewport: { mobile: false } },
    ignoredHookedBlocks: ["future/after"],
    attrs: {
      text: "目标<em>正文</em>",
      level: 3,
      anchor: "chapter",
      minHeight: "9em",
      minWidth: "8rem",
      lock: { move: true, remove: true },
      future: { layout: "目标扩展" },
    },
    bindings: { text: { source: "core/field", args: { key: "title" } } },
  };
  const heightOnly: Block = {
    id: "height-only",
    type: "core/paragraph",
    attrs: { text: "仅高度", minHeight: "4px", minWidth: "777px", future: { keep: true } },
  };
  const widthOnly: Block = {
    id: "width-only",
    type: "core/list",
    name: "仅宽度列表",
    attrs: { ordered: true, start: 4, minHeight: "888px", minWidth: "5px", templateLock: "all" },
    children: [
      {
        id: "item",
        type: "core/list-item",
        attrs: { text: "保留<strong>子树</strong>", minHeight: "6px" },
      },
    ],
  };
  const unsupported: Block = {
    id: "unsupported",
    type: "core/code",
    attrs: { text: "无尺寸能力", minHeight: "20px", minWidth: "40%", future: { value: 1 } },
  };
  const unknown: Block = {
    id: "unknown",
    type: "future/dimensions",
    name: "未知区块",
    attrs: { minHeight: "calc(100% - 2px)", minWidth: ["2px"], future: { value: 2 } },
    children: [{ id: "unknown-child", type: "future/child", attrs: { value: 3 } }],
  };
  const fields = ["minHeight", "minWidth"] as const;
  const bound = fields.map((field): Block => ({
    ...heading,
    id: `bound-${field}`,
    name: `保留绑定-${field}`,
    bindings: {
      ...heading.bindings,
      [field]: { source: "theme/dimensions", args: { key: field, future: { mode: "dynamic" } } },
    },
  }));
  // 拒绝渲染并保留存储；同时覆盖首尾空白、内部换行、负数、函数及非字符串。
  const invalid = [
    "",
    " ",
    " 1px",
    "1px ",
    "1px\n",
    "1px\r\n",
    "1\npx",
    "1rem\u2028",
    "\t1px",
    "-1px",
    "-.5em",
    "-0",
    "1",
    "auto",
    "1PX",
    "1pt",
    "NaNpx",
    "Infinitypx",
    "calc(1px + 2px)",
    "var(--size)",
    "url(javascript:alert(1))",
    "1px;color:red",
    0,
    12,
    false,
    ["1px"],
    { value: "1px" },
  ].map((value, index): Block => ({
    id: `invalid-${index}`,
    type: "core/group",
    attrs: { minHeight: value, minWidth: value },
    children: [
      { id: `invalid-child-${index}`, type: "core/paragraph", attrs: { text: "非法原值" } },
    ],
  }));
  const blank: Block = {
    id: "blank",
    type: "core/group",
    name: "未设置尺寸",
    children: [{ id: "blank-child", type: "core/paragraph", attrs: { text: "无尺寸来源子树" } }],
  };
  const initial: BlockTree = {
    v: 1,
    ignoredHookedBlocks: ["future/banner"],
    blocks: [
      source,
      heading,
      heightOnly,
      widthOnly,
      ...bound,
      unsupported,
      unknown,
      ...invalid,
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
  const select = (id: string) =>
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, position(id))));
  const block = (id: string) => canvas.getTree().blocks.find((entry) => entry.id === id)!;
  const copy = (id: string) => {
    select(id);
    return parseBlockClipboard(blockClipboardText(codec, view.state.selection.content()))!.blocks;
  };
  const expectDimensions = (id: string, height: string, width: string) => {
    expect(dom(id).style.minHeight, `${id} 高度`).toBe(height);
    expect(dom(id).style.minWidth, `${id} 宽度`).toBe(width);
  };
  const expectUnrendered = () => {
    for (const entry of [unsupported, unknown, ...invalid]) {
      expect(dom(entry.id!).getAttribute("style"), entry.id).toBeNull();
      expect(block(entry.id!)).toEqual(entry);
    }
    expect(dom("item").getAttribute("style")).toBeNull();
  };
  const reopen = () => {
    const expected = canvas.getTree();
    const saved = JSON.stringify(expected);
    canvas.destroy();
    canvas = createCanvas(element, { definitions, tree: JSON.parse(saved), onChange });
    ({ view, codec } = canvas);
    expect(canvas.getTree()).toEqual(expected);
    expect(JSON.stringify(canvas.getTree())).toBe(saved);
    expect(run(undo)).toBe(false);
    expectUnrendered();
  };

  expect(canvas.getTree()).toEqual(initial);
  expectDimensions("source", "12px", "30%");
  expectDimensions("height-only", "4px", "");
  expectDimensions("width-only", "", "5px");
  expectUnrendered();
  expect(onChange).not.toHaveBeenCalled();
  reopen();

  // 六种单位、小数和无单位零通过真实命令修改；每步独立撤销再重做。
  select("source");
  // CSSOM 会规范化无单位零和省略前导零的小数，存储仍断言原始输入。
  for (const [value, rendered] of [
    ["0", "0px"],
    ["0px", "0px"],
    ["1.5px", "1.5px"],
    ["20%", "20%"],
    [".5em", "0.5em"],
    ["2rem", "2rem"],
    ["3vw", "3vw"],
    ["4vh", "4vh"],
  ] as const) {
    const before = canvas.getTree();
    const previousStyle = dom("source").getAttribute("style");
    const depth = undoDepth(view.state);
    const changes = onChange.mock.calls.length;
    expect(run(setBlockAttrs({ minHeight: value, minWidth: value }))).toBe(true);
    view.dispatch(closeHistory(view.state.tr));
    const edited = {
      ...before,
      blocks: before.blocks.map((entry) =>
        entry.id === "source"
          ? { ...entry, attrs: { ...entry.attrs, minHeight: value, minWidth: value } }
          : entry,
      ),
    };
    expect(canvas.getTree()).toEqual(edited);
    expectDimensions("source", rendered, rendered);
    expect(undoDepth(view.state)).toBe(depth + 1);
    expect(onChange).toHaveBeenCalledTimes(changes + 1);
    expect(onChange).toHaveBeenLastCalledWith(edited);
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(run(undo)).toBe(true);
    expect(canvas.getTree()).toEqual(before);
    expect(dom("source").getAttribute("style")).toBe(previousStyle);
    expect(run(redo)).toBe(true);
    expect(canvas.getTree()).toEqual(edited);
  }

  // 主动清空使用 null，保存时省略尺寸；导入空串仍由同一场景独立验证原样保留。
  const beforeClear = canvas.getTree();
  const clearDepth = undoDepth(view.state);
  expect(run(setBlockAttrs({ minHeight: null, minWidth: null }))).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  expect(view.state.doc.nodeAt(position("source"))!.attrs).toMatchObject({
    minHeight: null,
    minWidth: null,
  });
  expect(block("source")).toEqual({ ...source, attrs: { future: source.attrs!.future } });
  expectDimensions("source", "", "");
  expect(undoDepth(view.state)).toBe(clearDepth + 1);
  const clearedSource = canvas.getTree();
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(beforeClear);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(clearedSource);
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(beforeClear);

  // 每个绑定独立保护自身，混合编辑仍能修改另一边，且不改绑定与正文元数据。
  for (const field of fields) {
    const id = `bound-${field}`;
    select(id);
    const before = canvas.getTree();
    const depth = undoDepth(view.state);
    const changes = onChange.mock.calls.length;
    expect(run(setBlockAttrs({ [field]: "99px" }))).toBe(false);
    expect(canvas.getTree()).toEqual(before);
    expect(undoDepth(view.state)).toBe(depth);
    expect(onChange).toHaveBeenCalledTimes(changes);
    const other = field === "minHeight" ? "minWidth" : "minHeight";
    expect(run(setBlockAttrs({ minHeight: "99px", minWidth: "99px" }))).toBe(true);
    view.dispatch(closeHistory(view.state.tr));
    expect(block(id)).toEqual({
      ...bound.find((entry) => entry.id === id)!,
      attrs: { ...heading.attrs, [other]: "99px" },
    });
    expect(run(undo)).toBe(true);
    expect(canvas.getTree()).toEqual(before);
  }

  // 单边来源携带的另一边属于未知属性，不得借复制样式覆盖目标的合法宽度。
  const beforeLimited = canvas.getTree();
  expect(run(pasteBlockStyles(codec, ["heading"], copy("height-only")))).toBe(true);
  expect(block("heading")).toEqual({ ...heading, attrs: { ...heading.attrs, minHeight: "4px" } });
  expectDimensions("heading", "4px", "8rem");
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(beforeLimited);

  const targets = [
    "heading",
    "height-only",
    "width-only",
    ...bound.map((entry) => entry.id!),
    "unsupported",
    "unknown",
  ];
  const beforePaste = canvas.getTree();
  const copied = copy("source");
  expect(copied).toEqual([block("source")]);
  const depth = undoDepth(view.state);
  const changes = onChange.mock.calls.length;
  expect(run(pasteBlockStyles(codec, targets, copied))).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  const expected: BlockTree = {
    ...beforePaste,
    blocks: beforePaste.blocks.map((entry) => {
      if (!targets.includes(entry.id!) || ["unsupported", "unknown"].includes(entry.id!))
        return entry;
      const attrs = { ...entry.attrs };
      if (entry.id !== "width-only" && entry.id !== "bound-minHeight") attrs.minHeight = "4vh";
      if (entry.id !== "height-only" && entry.id !== "bound-minWidth") attrs.minWidth = "4vh";
      return { ...entry, attrs };
    }),
  };
  expect(canvas.getTree()).toEqual(expected);
  expect(undoDepth(view.state)).toBe(depth + 1);
  expect(onChange).toHaveBeenCalledTimes(changes + 1);
  expect(onChange).toHaveBeenLastCalledWith(expected);
  expectDimensions("heading", "4vh", "4vh");
  expectDimensions("height-only", "4vh", "");
  expectDimensions("width-only", "", "4vh");
  expectDimensions("bound-minHeight", "9em", "4vh");
  expectDimensions("bound-minWidth", "4vh", "8rem");
  expect(dom("heading").tagName).toBe("H3");
  expect(dom("heading").id).toBe("chapter");
  expect(dom("width-only").tagName).toBe("OL");
  expect(dom("width-only").getAttribute("start")).toBe("4");
  expectUnrendered();
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(beforePaste);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(expected);
  reopen();
  expectDimensions("heading", "4vh", "4vh");

  // 来源未设置时清空双方支持且未绑定的维度，未知属性和容器子树始终保留。
  expect(copy("blank")).toEqual([blank]);
  expect(run(pasteBlockStyles(codec, targets, copy("blank")))).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  const cleared: BlockTree = {
    ...expected,
    blocks: expected.blocks.map((entry) => {
      if (!targets.includes(entry.id!) || ["unsupported", "unknown"].includes(entry.id!))
        return entry;
      const attrs = { ...entry.attrs };
      if (entry.id !== "width-only" && entry.id !== "bound-minHeight") delete attrs.minHeight;
      if (entry.id !== "height-only" && entry.id !== "bound-minWidth") delete attrs.minWidth;
      return { ...entry, attrs };
    }),
  };
  expect(canvas.getTree()).toEqual(cleared);
  expect(undoDepth(view.state)).toBe(1);
  expectDimensions("heading", "", "");
  expectDimensions("bound-minHeight", "9em", "");
  expectDimensions("bound-minWidth", "", "8rem");
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(expected);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(cleared);
  expect(onChange).toHaveBeenLastCalledWith(cleared);
  reopen();
  expect(canvas.getTree()).toEqual(cleared);
});
