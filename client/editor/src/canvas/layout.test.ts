import type { Block, BlockTree } from "@netpress/editor-sdk";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { LAYOUT_ATTRIBUTES, layoutPatch, layoutStyle } from "../schema/layout";
import { viewportStyleCss } from "../schema/viewport-css";
import { nodeName } from "../schema/schema";
import { supportAttributes } from "../schema/supports";
import { blockClipboardText, parseBlockClipboard } from "../serialize/clipboard";
import { moveBlocks, setBlockAttrs } from "./blocks";
import { groupLayout } from "../inspector/layout/group-layout";
import { docToTree, treeToDoc } from "../serialize/json";
import { createCanvas, type Canvas } from "./create";
import { pasteBlockStyles } from "./styles";
import { scopedBlockCss } from "../schema/block-css";
import { scopedElements } from "../schema/elements";
import * as blockCss from "../schema/block-css";
import { findById } from "../serialize/ids";

let canvas: Canvas;
afterEach(() => {
  canvas?.destroy();
  vi.restoreAllMocks();
  document.body.replaceChildren();
});

it("查询分页在设备切换时独立计算行边缘的自动外边距", () => {
  const group = CORE_BLOCKS.find((definition) => definition.name === "core/group")!;
  const pagination = { ...group, name: "core/query-pagination" };
  const edges = { type: "flex", justifyContent: "space-between" };
  const center = { type: "flex", justifyContent: "center" };
  const property = "--np-query-pagination-edge-margin";

  const spread = layoutStyle(pagination, { layout: edges })!;
  const ordinaryGroup = layoutStyle(group, { layout: edges })!;
  expect(spread.css).toContain(`${property}:auto`);
  expect(ordinaryGroup.css).not.toContain(property);
  expect(ordinaryGroup.className).not.toBe(spread.className);
  expect(layoutStyle(pagination, { layout: center })?.css).toContain(`${property}:0px`);
  expect(layoutStyle(pagination, { layout: { ...edges, orientation: "vertical" } })?.css)
    .toContain(`${property}:0px`);

  const override = (base: typeof edges, mobile: typeof edges) => viewportStyleCss(pagination, {
    layout: base,
    viewportStyles: { "@mobile": { layout: { justifyContent: mobile.justifyContent } } },
  })?.stylesheet;
  expect(override(edges, center)).toContain(`${property}:0px`);
  expect(override(center, edges)).toContain(`${property}:auto`);
});

it("旧手动网格在编辑载入、嵌套、插入移动、重置撤销和保存重开中同步位置，稀疏超大网格不逐格扫描", () => {
  const host = document.createElement("div");
  document.body.append(host);
  const paragraph = (id: string, attrs: Record<string, unknown> = {}): Block => ({
    id,
    type: "core/paragraph",
    attrs: { text: id, ...attrs },
  });
  const initial: BlockTree = {
    v: 1,
    blocks: [
      {
        id: "grid",
        type: "core/group",
        attrs: {
          layout: {
            type: "grid",
            isManualPlacement: true,
            columnCount: 3,
            rowCount: 1,
            extension: "keep",
          },
        },
        children: [
          paragraph("explicit", {
            gridPosition: { columnStart: 1, rowStart: 1 },
            gridSpan: { columnSpan: 2, rowSpan: 2 },
            lock: { move: true, remove: true },
          }),
          paragraph("missing"),
          paragraph("partial", {
            gridPosition: { columnStart: 3, extension: "position" },
            gridSpan: { columnSpan: 1, extension: "span" },
          }),
          {
            id: "inner",
            type: "core/group",
            attrs: { layout: { type: "grid", isManualPlacement: true, columnCount: 2 } },
            children: [paragraph("nested")],
          },
        ],
      },
      {
        id: "normal",
        type: "core/group",
        attrs: { layout: { type: "constrained" } },
        children: [paragraph("plain")],
      },
    ],
  };
  const onChange = vi.fn();
  canvas = createCanvas(host, { definitions: CORE_BLOCKS, tree: initial, onChange });
  const target = (id: string) => findById(canvas.view.state.doc, id)!;
  const attrs = (id: string) => target(id).node.attrs;
  const position = (id: string) => attrs(id).gridPosition;
  const select = (id: string) =>
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(
        NodeSelection.create(canvas.view.state.doc, target(id).pos),
      ),
    );
  const execute = (command: Command) => command(canvas.view.state, canvas.view.dispatch);
  const separate = () => canvas.view.dispatch(closeHistory(canvas.view.state.tr));
  const moveTo = (id: string, parentId?: string) => {
    const old = target(id);
    const tr = closeHistory(canvas.view.state.tr).delete(old.pos, old.pos + old.node.nodeSize);
    const parent = parentId ? findById(tr.doc, parentId)! : null;
    tr.insert(parent ? parent.pos + parent.node.nodeSize - 1 : tr.doc.content.size, old.node);
    canvas.view.dispatch(tr);
  };
  expect(position("explicit")).toEqual({ columnStart: 1, rowStart: 1 });
  expect(position("missing")).toEqual({ columnStart: 3, rowStart: 1 });
  expect(position("partial")).toEqual({ columnStart: 3, rowStart: 2, extension: "position" });
  expect(position("inner")).toEqual({ columnStart: 1, rowStart: 3 });
  expect(position("nested")).toEqual({ columnStart: 1, rowStart: 1 });
  expect(attrs("grid").layout.rowCount).toBe(3);
  expect(attrs("inner").layout.rowCount).toBe(1);
  expect(undoDepth(canvas.view.state)).toBe(0);
  expect(onChange).not.toHaveBeenCalled();
  // 锁不阻止补齐属性，仍阻止结构移动。
  select("explicit");
  expect(execute(moveBlocks(1))).toBe(false);
  const normalized = canvas.getTree();
  moveTo("explicit", "normal");
  expect(canvas.getTree()).toEqual(normalized);
  select("missing");
  separate();
  expect(execute(moveBlocks(1))).toBe(true);
  expect(position("missing")).toEqual({ columnStart: 3, rowStart: 1 });
  expect(execute(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(normalized);
  separate();
  select("grid");
  const added = treeToDoc(canvas.codec, { v: 1, blocks: [paragraph("added")] }).firstChild!;
  canvas.view.dispatch(
    closeHistory(canvas.view.state.tr).insert(
      target("grid").pos + target("grid").node.nodeSize - 1,
      added,
    ),
  );
  expect(position("added")).toEqual({ columnStart: 2, rowStart: 3 });
  expect(execute(undo)).toBe(true);
  expect(findById(canvas.view.state.doc, "added")).toBeNull();
  expect(execute(redo)).toBe(true);
  expect(position("added")).toEqual({ columnStart: 2, rowStart: 3 });
  separate();
  select("grid");
  const beforeReset = canvas.getTree();
  expect(execute(setBlockAttrs({ layout: { type: "grid", extension: "keep", rowCount: 7 } }))).toBe(
    true,
  );
  expect(attrs("grid").layout).toEqual({ type: "grid", extension: "keep" });
  expect(position("explicit")).toBeNull();
  expect(attrs("explicit").gridSpan).toEqual({ columnSpan: 2, rowSpan: 2 });
  expect(position("partial")).toEqual({ extension: "position" });
  expect(attrs("partial").gridSpan).toEqual({ columnSpan: 1, extension: "span" });
  expect(position("nested")).toEqual({ columnStart: 1, rowStart: 1 });
  expect(execute(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(beforeReset);
  expect(execute(redo)).toBe(true);
  expect(attrs("grid").layout).toEqual({ type: "grid", extension: "keep" });
  expect(execute(undo)).toBe(true);
  separate();
  select("grid");
  expect(execute(setBlockAttrs({ layout: groupLayout(attrs("grid").layout, "row") }))).toBe(true);
  expect(position("partial")).toMatchObject({ columnStart: 3, rowStart: 2 });
  separate();
  expect(execute(setBlockAttrs({ layout: groupLayout(attrs("grid").layout, "grid") }))).toBe(true);
  expect(position("partial")).toMatchObject({ columnStart: 3, rowStart: 2 });
  expect(attrs("grid").layout).toEqual({ type: "grid", extension: "keep" });
  expect(execute(undo)).toBe(true);
  expect(execute(undo)).toBe(true);
  separate();
  select("grid");
  moveTo("partial", "normal");
  expect(position("partial")).toEqual({ extension: "position" });
  expect(attrs("partial").gridSpan).toEqual({ extension: "span" });
  expect(execute(undo)).toBe(true);
  expect(position("partial")).toMatchObject({ columnStart: 3, rowStart: 2 });
  separate();
  select("normal");
  expect(execute(setBlockAttrs({ layout: { type: "grid" } }))).toBe(true);
  separate();
  moveTo("partial", "normal");
  expect(position("partial")).toMatchObject({ columnStart: 3, rowStart: 2 });
  expect(execute(undo)).toBe(true);
  expect(execute(undo)).toBe(true);
  separate();
  moveTo("missing");
  expect(position("missing")).toBeNull();
  expect(execute(undo)).toBe(true);
  const saved = JSON.stringify(canvas.getTree());
  canvas.destroy();
  canvas = createCanvas(host, { definitions: CORE_BLOCKS, tree: JSON.parse(saved) });
  expect(JSON.stringify(canvas.getTree())).toBe(saved);
  expect(undoDepth(canvas.view.state)).toBe(0);
  const raw: BlockTree = {
    v: 1,
    blocks: [
      {
        id: "large",
        type: "core/group",
        attrs: { layout: { type: "grid", isManualPlacement: true, columnCount: 2147483647 } },
        children: [
          paragraph("occupied", {
            gridPosition: { columnStart: 1, rowStart: 1 },
            gridSpan: { columnSpan: 2147483647, rowSpan: 2147483646 },
          }),
          paragraph("last"),
        ],
      },
    ],
  };
  // 纯 codec 不分配位置；编辑载入通过矩形边界直接跳到第 2147483647 行。
  expect(
    docToTree(canvas.codec, treeToDoc(canvas.codec, raw)).blocks[0]!.children![1]!.attrs
      ?.gridPosition,
  ).toBeUndefined();
  canvas.setTree(raw);
  expect(position("last")).toEqual({ columnStart: 1, rowStart: 2147483647 });
  expect(attrs("large").layout.rowCount).toBe(2147483647);
  canvas.setTree({
    v: 1,
    blocks: [
      {
        id: "anchor-grid",
        type: "core/group",
        attrs: { layout: { type: "grid", isManualPlacement: true, columnCount: 4 } },
        children: [paragraph("anchor", { gridPosition: { columnStart: 3, rowStart: 2 } })],
      },
    ],
  });
  select("anchor");
  const afterAnchor = treeToDoc(canvas.codec, {
    v: 1,
    blocks: [paragraph("after-anchor")],
  }).firstChild!;
  canvas.view.dispatch(
    canvas.view.state.tr.insert(target("anchor").pos + target("anchor").node.nodeSize, afterAnchor),
  );
  expect(position("after-anchor")).toEqual({ columnStart: 4, rowStart: 2 });
  canvas.setTree({
    v: 1,
    blocks: [
      {
        ...initial.blocks[0]!,
        children: [paragraph("existing", { gridPosition: { columnStart: 1, rowStart: 1 } })],
      },
    ],
  });
  canvas.view.setProps({ editable: () => false });
  const readOnlyChild = treeToDoc(canvas.codec, {
    v: 1,
    blocks: [paragraph("read-only")],
  }).firstChild!;
  canvas.view.dispatch(
    canvas.view.state.tr.insert(target("grid").node.nodeSize - 1, readOnlyChild),
  );
  expect(position("read-only")).toBeNull();
  canvas.setTree({
    v: 1,
    blocks: [{ ...initial.blocks[0]!, children: [paragraph("readonly-reopen")] }],
  });
  expect(position("readonly-reopen")).toBeNull();
});

it("元素样式带宿主nonce并去重，编辑撤销删除均同步动态表与生成类", () => {
  const elements = {
    link: { color: { text: "#123456" }, ":hover": { color: { text: "#654321" } } },
    heading: { color: { text: "#abcdef" } },
  };
  const nonce = document.createElement("script");
  nonce.nonce = "elements-nonce";
  const host = document.createElement("div");
  const theme = document.createElement("style");
  theme.textContent =
    ".npe-canvas .np-block-quote a:where(:not(.np-button,.wp-element-button)){color:#000000}.npe-canvas .np-block-quote h2{color:#000000}";
  document.body.append(nonce, theme, host);
  canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        {
          id: "a",
          type: "core/quote",
          attrs: { text: '<a href="/a">A</a>', elements },
          children: [{ id: "title", type: "core/heading", attrs: { text: "标题", level: 2 } }],
        },
        { id: "b", type: "core/quote", attrs: { text: "B", elements } },
      ],
    },
  });
  const sheet = () => host.querySelector<HTMLStyleElement>("style[data-np-block-css]")!;
  const scoped = scopedElements(elements, ".npe-canvas")!;
  expect(sheet().nonce).toBe("elements-nonce");
  expect(sheet().textContent).toBe(scoped.stylesheet);
  expect(host.querySelector("blockquote")!.classList.contains(scoped.className)).toBe(true);
  expect(getComputedStyle(host.querySelector("blockquote a")!).color).toBe("rgb(18, 52, 86)");
  expect(getComputedStyle(host.querySelector("blockquote h2")!).color).toBe("rgb(171, 205, 239)");
  expect(setBlockAttrs({ elements: null })(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(sheet().textContent).toBe(scoped.stylesheet);
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  canvas.view.dispatch(canvas.view.state.tr.delete(0, canvas.view.state.doc.content.size));
  expect(sheet().textContent).toBe("");
});

it("局部 CSS 复用画布样式生命周期与宿主 nonce，去重且随编辑、撤销和删除同步", () => {
  const css =
    "letter-spacing:2px; &:hover { letter-spacing:4px; } @media (min-width: 600px) { & strong { word-spacing:6px; } }";
  const initial = scopedBlockCss(css, ".npe-canvas")!;
  const compile = vi.spyOn(blockCss, "scopedBlockCss");
  const nonce = document.createElement("script");
  nonce.nonce = "host-nonce";
  const host = document.createElement("div");
  document.body.append(nonce, host);
  canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        {
          id: "a",
          type: "core/paragraph",
          attrs: {
            text: "A<strong>后代</strong>",
            customCss: css,
            className: "author np-custom-css-0123456789abcdef",
          },
        },
        { id: "b", type: "core/paragraph", attrs: { text: "B", customCss: css } },
        {
          id: "plain",
          type: "core/paragraph",
          attrs: { text: "纯声明", customCss: "word-spacing:2px" },
        },
        {
          id: "bad",
          type: "core/paragraph",
          attrs: { text: "非法", customCss: "&{background:url(/x)}" },
        },
        { id: "unsupported", type: "core/image", attrs: { src: "/x.png", customCss: css } },
      ],
    },
  });
  const { view } = canvas;
  const target = (id: string) => findById(view.state.doc, id)!;
  const dom = (id: string) => view.nodeDOM(target(id).pos) as HTMLElement;
  const sheet = () => host.querySelector<HTMLStyleElement>("style[data-np-block-css]")!;
  expect(sheet().nonce).toBe("host-nonce");
  expect(sheet().textContent).toBe(initial.stylesheet);
  expect(dom("a").classList.contains(initial.className)).toBe(true);
  expect(dom("b").classList.contains(initial.className)).toBe(true);
  expect(dom("a").classList.contains("np-custom-css-0123456789abcdef")).toBe(false);
  expect(dom("a").style.letterSpacing).toBe(""); // mixed 声明不作 inline，hover 才能覆盖。
  expect(dom("plain").style.wordSpacing).toBe("2px");
  expect(dom("bad").classList.contains("has-custom-css")).toBe(false);
  expect(dom("unsupported").classList.contains(initial.className)).toBe(false);
  const compilations = (source: string) =>
    compile.mock.calls.filter(([raw, prefix]) => raw === source && prefix === ".npe-canvas").length;
  expect(compilations(css)).toBe(1);
  view.dispatch(view.state.tr.insertText("继续输入", target("a").pos + 1));
  expect(compilations(css)).toBe(1);
  expect(compilations("&{background:url(/x)}")).toBe(1);
  const editedCss = "& strong{color:red;}";
  const edited = scopedBlockCss(editedCss, ".npe-canvas")!;
  view.dispatch(
    closeHistory(view.state.tr).setNodeMarkup(target("a").pos, undefined, {
      ...target("a").node.attrs,
      customCss: editedCss,
    }),
  );
  view.dispatch(closeHistory(view.state.tr));
  expect(sheet().textContent).toContain(edited.stylesheet);
  expect(sheet().textContent).toContain(initial.stylesheet);
  expect(dom("a").classList.contains(initial.className)).toBe(false);
  expect(undo(view.state, view.dispatch)).toBe(true);
  expect(sheet().textContent).toBe(initial.stylesheet);
  expect(redo(view.state, view.dispatch)).toBe(true);
  const twin = target("b");
  view.dispatch(closeHistory(view.state.tr).delete(twin.pos, twin.pos + twin.node.nodeSize));
  expect(sheet().textContent).toBe(edited.stylesheet);
  expect(undo(view.state, view.dispatch)).toBe(true);
  expect(sheet().textContent).toContain(initial.stylesheet);
  const oldStyle = sheet();
  expect(compilations(css)).toBe(2); // 最后一个引用删除后丢弃缓存，撤销时重新编译。
  canvas.setTree({
    v: 1,
    blocks: [{ id: "plain", type: "core/paragraph", attrs: { text: "换文档" } }],
  });
  expect(oldStyle.isConnected).toBe(false);
  expect(sheet().textContent).toBe("");
  const finalStyle = sheet();
  canvas.destroy();
  expect(finalStyle.isConnected).toBe(false);
});

it("原生组布局在嵌套画布去重、编辑撤销、复制绑定与保存重开中保留扩展，并随画布销毁清理", () => {
  const group = CORE_BLOCKS.find((definition) => definition.name === "core/group")!;
  const paragraph = CORE_BLOCKS.find((definition) => definition.name === "core/paragraph")!;
  expect(group.supports).toMatchObject({ layout: true, blockGap: true });
  expect(LAYOUT_ATTRIBUTES).toEqual(["layout", "blockGap", "customBlockGap"]);
  expect(supportAttributes(group)).toEqual(expect.arrayContaining([...LAYOUT_ATTRIBUTES]));
  expect(supportAttributes({ ...group, supports: { layout: true } })).toContain("layout");
  expect(supportAttributes({ ...group, supports: { layout: true } })).not.toContain("blockGap");
  expect(layoutStyle(paragraph, { layout: { type: "constrained" } })).toBeNull();
  expect(layoutStyle(group, { layout: { type: "flex", flexWrap: "nowrap" } })?.css).toContain(
    "flex-direction:row;flex-wrap:nowrap;align-items:center;justify-content:normal",
  );
  expect(
    layoutStyle(group, {
      layout: {
        type: "flex",
        orientation: "vertical",
        justifyContent: "stretch",
        verticalAlignment: "bottom",
      },
      customBlockGap: "9px",
    })?.css,
  ).toContain(
    "flex-direction:column;flex-wrap:wrap;align-items:stretch;justify-content:flex-end;gap:9px",
  );

  const leaf = (id: string): Block => ({
    id,
    type: "core/paragraph",
    attrs: { text: `${id}<strong>正文</strong>` },
  });
  const outerLayout = {
    type: "constrained",
    contentSize: "40rem",
    wideSize: "70rem",
    justifyContent: "left",
    extension: { label: "来源扩展布局", future: [1, 2] },
  };
  const inner: Block = {
    id: "inner",
    type: "core/group",
    attrs: {
      layout: { type: "default", extension: "内层扩展" },
      customBlockGap: "3px",
    },
    children: [leaf("inner-leaf")],
  };
  const source: Block = {
    id: "source",
    type: "core/group",
    name: "布局来源",
    attrs: {
      layout: outerLayout,
      blockGap: "30",
      customBlockGap: "99px",
      padding: "20",
      customPaddingRight: "2rem",
      future: { label: "来源区块扩展" },
    },
    children: [leaf("outer-leaf"), inner],
  };
  const target: Block = {
    id: "target",
    type: "core/group",
    v: 3,
    name: "保留目标名称",
    visibility: { viewport: { mobile: false } },
    ignoredHookedBlocks: ["future/after"],
    attrs: {
      layout: {
        type: "default",
        contentSize: "10rem",
        extension: { label: "目标扩展" },
        targetOnly: true,
      },
      blockGap: "old",
      customBlockGap: "9px",
      anchor: "target-anchor",
      future: { label: "目标区块扩展" },
    },
    children: [leaf("target-leaf")],
  };
  const bound = LAYOUT_ATTRIBUTES.map((field): Block => ({
    ...target,
    id: `bound-${field}`,
    children: [leaf(`bound-${field}-leaf`)],
    bindings: {
      [field]: { source: "theme/layout", args: { key: field, future: "保留绑定扩展" } },
    },
  }));
  // 相同有效样式、不同扩展字段必须共用规则，未知布局模式只存储不渲染。
  const twin: Block = {
    ...source,
    id: "twin",
    attrs: { ...source.attrs, layout: { ...outerLayout, extension: "另一份扩展" } },
    children: [leaf("twin-leaf")],
  };
  const invalid = [
    { type: "future-layout", future: { orientation: "vertical" } },
    "constrained",
    ["default"],
    { type: 42 },
  ].map((layout, index): Block => ({
    id: `invalid-${index}`,
    type: "core/group",
    attrs: { layout, customBlockGap: "1px;color:red" },
    children: [leaf(`invalid-${index}-leaf`)],
  }));
  const unsupported: Block = {
    ...leaf("unsupported"),
    attrs: { text: "无布局能力", layout: outerLayout, blockGap: "30", future: ["未知"] },
  };
  const blank: Block = {
    id: "blank",
    type: "core/group",
    children: [leaf("blank-leaf")],
  };
  const initial: BlockTree = {
    v: 1,
    ignoredHookedBlocks: ["future/banner"],
    blocks: [source, twin, target, ...bound, ...invalid, unsupported, blank],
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
  const block = (id: string) => canvas.getTree().blocks.find((entry) => entry.id === id)!;
  const select = (id: string) =>
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, position(id))));
  const copy = (id: string) => {
    select(id);
    return parseBlockClipboard(blockClipboardText(codec, view.state.selection.content()))!.blocks;
  };
  const style = () => {
    const styles = element.querySelectorAll<HTMLStyleElement>("style[data-np-layout]");
    expect(styles).toHaveLength(1);
    expect(styles[0]!.parentElement).toBe(view.dom.parentElement);
    expect(view.dom.contains(styles[0]!)).toBe(false);
    return styles[0]!;
  };
  const rules = () => Array.from(style().sheet!.cssRules) as CSSStyleRule[];
  const layoutClass = (id: string) => {
    const name = Array.from(dom(id).classList).find((value) => value.startsWith("np-layout-"))!;
    expect(name).toMatch(/^np-layout-[A-Za-z0-9_-]+$/);
    const signature = atob(
      name.slice("np-layout-".length).replaceAll("-", "+").replaceAll("_", "/"),
    );
    expect(signature).toMatch(/^[\x20-\x7e]+$/);
    return name;
  };
  const rule = (id: string) => {
    const matching = rules().filter(
      (entry) => entry.selectorText === `.npe-canvas .${layoutClass(id)}>*`,
    );
    expect(matching, id).toHaveLength(1);
    return matching[0]!;
  };
  const expectScoped = () => {
    const outerRule = rule("source");
    const innerRule = rule("inner");
    expect(dom("outer-leaf").matches(outerRule.selectorText)).toBe(true);
    expect(dom("inner").matches(outerRule.selectorText)).toBe(true);
    expect(dom("inner-leaf").matches(outerRule.selectorText)).toBe(false);
    expect(dom("inner-leaf").matches(innerRule.selectorText)).toBe(true);
    expect(dom("outer-leaf").matches(innerRule.selectorText)).toBe(false);
    expect(innerRule.style.getPropertyValue("--np-parent-block-gap")).toBe("3px");
    expect(innerRule.style.getPropertyValue("--np-parent-content")).toBe("");
    expect(dom("inner").classList.contains("is-layout-flow")).toBe(true);
  };

  expect(canvas.getTree()).toEqual(initial);
  expect(canvas.schema.nodes[nodeName("core/group")]!.spec.attrs).toMatchObject({
    layout: { default: null },
    blockGap: { default: null },
    customBlockGap: { default: null },
  });
  expect(canvas.schema.nodes[nodeName("core/paragraph")]!.spec.attrs).not.toHaveProperty("layout");
  expect(layoutClass("source")).toBe(layoutClass("twin"));
  expect(rules()).toHaveLength(4);
  expect(dom("source").classList.contains("is-layout-constrained")).toBe(true);
  for (const [property, value] of Object.entries({
    "--np-parent-content": "40rem",
    "--np-parent-wide": "70rem",
    "--np-parent-block-gap": "var(--np-spacing-30)",
    "--np-parent-margin-left": "0",
    "--np-parent-margin-right": "auto",
    "--np-parent-padding-left": "var(--np-spacing-20,0px)",
    "--np-parent-padding-right": "2rem",
  }))
    expect(rule("source").style.getPropertyValue(property), property).toBe(value);
  expect(rule("blank").style.getPropertyValue("--np-parent-block-gap")).toBe(
    "var(--np-style-block-gap,1.2rem)",
  );
  for (const entry of [...invalid, unsupported]) {
    expect(layoutStyle(entry === unsupported ? paragraph : group, entry.attrs!)).toBeNull();
    expect(Array.from(dom(entry.id!).classList).some((name) => name.startsWith("np-layout-"))).toBe(
      false,
    );
  }
  expectScoped();
  expect(copy("source")).toEqual([source]);
  expect(onChange).not.toHaveBeenCalled();

  // 真实命令原子更新布局与间距；更新后旧规则仅由仍使用它的孪生组保留。
  select("source");
  const oldClass = layoutClass("source");
  const editedLayout = layoutPatch(outerLayout, {
    contentSize: "44rem",
    wideSize: null,
    justifyContent: "right",
  });
  expect(run(setBlockAttrs({ layout: editedLayout, blockGap: null, customBlockGap: "2rem" }))).toBe(
    true,
  );
  view.dispatch(closeHistory(view.state.tr));
  expect(undoDepth(view.state)).toBe(1);
  expect(onChange).toHaveBeenCalledTimes(1);
  expect(onChange).toHaveBeenLastCalledWith(canvas.getTree());
  expect(block("source").attrs!.layout).toEqual({
    type: "constrained",
    contentSize: "44rem",
    justifyContent: "right",
    extension: outerLayout.extension,
  });
  expect(layoutClass("source")).not.toBe(oldClass);
  expect(layoutClass("twin")).toBe(oldClass);
  expect(rules()).toHaveLength(5);
  expect(rule("source").style.getPropertyValue("--np-parent-wide")).toBe("44rem");
  expect(rule("source").style.getPropertyValue("--np-parent-block-gap")).toBe("2rem");
  expect(rule("source").style.getPropertyValue("--np-parent-margin-right")).toBe("0");
  expectScoped();
  const edited = canvas.getTree();
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(initial);
  expect(layoutClass("source")).toBe(oldClass);
  expect(rules()).toHaveLength(4);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(edited);

  // 底层属性命令同样保护绑定与间距配对，不能只依靠侧栏禁用按钮。
  for (const field of LAYOUT_ATTRIBUTES) {
    select(`bound-${field}`);
    const patch =
      field === "layout"
        ? { layout: { type: "constrained" } }
        : { blockGap: null, customBlockGap: "40px" };
    expect(run(setBlockAttrs(patch))).toBe(false);
    expect(canvas.getTree()).toEqual(edited);
  }

  // 剪贴板只复制四个已知布局字段；目标扩展、身份、正文和配对绑定保持原样。
  const copied = copy("source");
  const beforePaste = canvas.getTree();
  const depth = undoDepth(view.state);
  const calls = onChange.mock.calls.length;
  expect(
    run(
      pasteBlockStyles(
        codec,
        ["target", ...bound.map((entry) => entry.id!), "unsupported"],
        copied,
      ),
    ),
  ).toBe(true);
  view.dispatch(closeHistory(view.state.tr));
  const expectedTarget = (entry: Block, boundField?: string): Block => ({
    ...entry,
    attrs: {
      ...entry.attrs,
      padding: "20",
      customPaddingRight: "2rem",
      ...(boundField === "layout"
        ? {}
        : {
            layout: {
              type: "constrained",
              contentSize: "44rem",
              justifyContent: "right",
              extension: { label: "目标扩展" },
              targetOnly: true,
            },
          }),
      ...(boundField === "blockGap" || boundField === "customBlockGap"
        ? {}
        : { blockGap: undefined, customBlockGap: "2rem" }),
    },
  });
  // 序列化会省略被清空的字段，期望树也按存储形状构造。
  const expected = JSON.parse(
    JSON.stringify({
      ...beforePaste,
      blocks: beforePaste.blocks.map((entry) => {
        if (entry.id === "target") return expectedTarget(entry);
        if (entry.id === "unsupported")
          return { ...entry, attrs: { ...entry.attrs, padding: "20", customPaddingRight: "2rem" } };
        const index = bound.findIndex((target) => target.id === entry.id);
        return index < 0 ? entry : expectedTarget(entry, LAYOUT_ATTRIBUTES[index]);
      }),
    }),
  ) as BlockTree;
  expect(canvas.getTree()).toEqual(expected);
  expect(undoDepth(view.state)).toBe(depth + 1);
  expect(onChange).toHaveBeenCalledTimes(calls + 1);
  expect(layoutClass("target")).toBe(layoutClass("source"));
  expect(rule("target").style.getPropertyValue("--np-parent-content")).toBe("44rem");
  expect(block("unsupported")).toEqual({
    ...unsupported,
    attrs: { ...unsupported.attrs, padding: "20", customPaddingRight: "2rem" },
  });
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(beforePaste);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(expected);

  // 保存重开重新安装唯一的样式表，旧插件的样式必须随销毁移除。
  const saved = JSON.stringify(canvas.getTree());
  const oldStyle = style();
  canvas.destroy();
  expect(oldStyle.isConnected).toBe(false);
  expect(element.querySelector("style[data-np-layout]")).toBeNull();
  canvas = createCanvas(element, { definitions: CORE_BLOCKS, tree: JSON.parse(saved), onChange });
  ({ view, codec } = canvas);
  expect(JSON.stringify(canvas.getTree())).toBe(saved);
  expect(run(undo)).toBe(false);
  expectScoped();
  expect(layoutClass("target")).toBe(layoutClass("source"));

  // 空布局来源清除已知字段，目标插件扩展仍在；换文档后不留下旧规则。
  expect(run(pasteBlockStyles(codec, ["target"], copy("blank")))).toBe(true);
  expect(block("target").attrs!.layout).toEqual({
    extension: { label: "目标扩展" },
    targetOnly: true,
  });
  expect(block("target").attrs).not.toHaveProperty("customBlockGap");
  expect(dom("target").classList.contains("is-layout-flow")).toBe(true);
  const beforeReplace = style();
  canvas.setTree({ v: 1, blocks: [blank] });
  expect(beforeReplace.isConnected).toBe(false);
  expect(rules()).toHaveLength(1);
  expect(style().textContent).not.toContain(oldClass);
  const finalStyle = style();
  canvas.destroy();
  expect(finalStyle.isConnected).toBe(false);
  expect(element.querySelector("style[data-np-layout]")).toBeNull();
});
