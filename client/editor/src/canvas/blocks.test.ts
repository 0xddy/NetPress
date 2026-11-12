import { DOMParser, DOMSerializer, Fragment, Slice, type Node } from "prosemirror-model";
import type { Block } from "@netpress/editor-sdk";
import { closeHistory, history, redo, undo } from "prosemirror-history";
import {
  EditorState,
  NodeSelection,
  TextSelection,
  type Command,
  type Selection,
  type Transaction,
} from "prosemirror-state";
import { describe, expect, it, vi } from "vitest";
import { EditorView } from "prosemirror-view";
import { splitBlock } from "prosemirror-commands";
import { insertPattern } from "../patterns/commands";
import { patternInfo } from "../patterns/testing";
import { buildCatalog } from "../inserter/catalog";
import { insertFromSlash, slashItems } from "../inserter/slash";
import { canDrop, dragSource } from "../list-view/drag";
import { buildTree } from "../list-view/tree";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { scopedBlockCss } from "../schema/block-css";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { convertClassic } from "./classic-convert";
import { findById } from "../serialize/ids";
import { createCanvas, idsPlugin } from "./create";
import { setImageDecorative } from "./image-decorative";
import { cleanPastedHtml } from "../paste/html";
import { quoteCitationOpen, toggleQuoteCitation } from "./quote-citation";
import { QUOTE_FORMAT_EVENT, type QuoteFormatDetail } from "./quote-format";
import { applyBlockHtml, blockHtmlSource } from "./block-html";
import { parseSeparatorHtml, separatorHtmlSource } from "./separator-html";
import { groupLayout } from "../inspector/layout/group-layout";
import { blockLocksPlugin } from "./locks";
import { SiblingSelection } from "./block-selection";
import {
  blockRange,
  blockTarget,
  containerTransformOptions,
  duplicateBlocks,
  extendBlockSelection,
  insertBlock,
  insertBlockWith,
  insertGlobalBlockWith,
  insertParagraph,
  insertionPoint,
  canInsertAt,
  moveBlocks,
  removeBlocks,
  setBlockAttr,
  transformBlock,
  transformColumnsToGrid,
  transformOptions,
  wrapBlocks,
  ungroupBlocks,
} from "./blocks";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));
const definitions = indexDefinitions(CORE_BLOCKS);

/** 一 | 二（标题）| 三：位置 0..3、3..6、6..9。 */
const THREE = `{"v":1,"blocks":[
  {"id":"a","type":"core/paragraph","attrs":{"text":"一"}},
  {"id":"b","type":"core/heading","attrs":{"text":"二","level":2}},
  {"id":"c","type":"core/paragraph","attrs":{"text":"三"}}]}`;

function stateOf(json: string, select?: (doc: Node) => Selection): EditorState {
  const doc = treeToDoc(codec, JSON.parse(json));
  const plugins = [idsPlugin()];
  return select
    ? EditorState.create({ doc, selection: select(doc), plugins })
    : EditorState.create({ doc, plugins });
}

function run(command: Command, state: EditorState): EditorState | null {
  let next: EditorState | null = null;
  const handled = command(state, (tr: Transaction) => {
    next = state.apply(tr);
  });
  return handled ? next : null;
}

function types(state: EditorState): string[] {
  return docToTree(codec, state.doc).blocks.map((b) => b.type);
}

function texts(state: EditorState): unknown[] {
  return docToTree(codec, state.doc).blocks.map((b) => b.attrs?.text);
}

const inHeading = (doc: Node) => TextSelection.create(doc, 4);
/** 从「一」里到「三」里：三块全选。 */
const acrossAll = (doc: Node) => TextSelection.create(doc, 1, 8);

it("为打开和插入的原版查询补号，复制及撤销保留分页组和各自的区块 ID", () => {
  const host = document.createElement("div");
  document.body.append(host);
  const native = { query: { inherit: false } };
  const incoming = { type: "core/query", id: "inserted", attrs: native };
  const tree = {
    v: 1 as const,
    blocks: [
      { type: "core/query", id: "first", attrs: native },
      { type: "core/query", id: "numbered", attrs: { ...native, queryId: 0 } },
      { type: "core/query", id: "local", attrs: { ...native, metadata: { netpressQuery: { version: 1 } } } },
      { type: "core/query", id: "public", attrs: { ...native, metadata: { netpressQuery: { version: 1, wordpressPagination: true } } } },
    ],
  };
  const onChange = vi.fn();
  const canvas = createCanvas(host, { definitions: CORE_BLOCKS, tree, onChange });
  const { view } = canvas;
  const ids = () => canvas.getTree().blocks.map(block => block.attrs?.queryId);
  try {
    expect(ids()).toEqual([1, 0, undefined, 2]);
    expect(onChange).not.toHaveBeenCalled();
    expect(tree.blocks[0]?.attrs).toEqual(native);
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    expect(duplicateBlocks(view.state, view.dispatch, view)).toBe(true);
    expect(ids()).toEqual([1, 1, 0, undefined, 2]);
    expect(canvas.getTree().blocks[0]?.id).not.toBe(canvas.getTree().blocks[1]?.id);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(ids()).toEqual([1, 0, undefined, 2]);
    expect(redo(view.state, view.dispatch)).toBe(true);
    expect(ids()).toEqual([1, 1, 0, undefined, 2]);
    const inserted = treeToDoc(canvas.codec, { v: 1, blocks: [incoming] }).firstChild!;
    view.dispatch(view.state.tr.insert(view.state.doc.content.size, inserted));
    expect(ids()).toEqual([1, 1, 0, undefined, 2, 4]);
  } finally {
    canvas.destroy();
    host.remove();
  }
});

describe("区块 HTML 编辑", () => {
  it("图片装饰标记投影role=none并清空链接图注，源码与保存重开安全且可一次撤销", () => {
    const original = {
      src: "/image.png",
      alt: "说明",
      link: "/detail",
      caption: "图<strong>注</strong>",
    };
    const host = document.createElement("div");
    document.body.append(host);
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: { v: 1, blocks: [{ id: "image", type: "core/image", attrs: original }] },
    });
    const { view } = canvas,
      source = () => blockHtmlSource(canvas.codec, view.state.doc.firstChild!)!;
    try {
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
      const before = source();
      expect(setImageDecorative(true)(view.state, view.dispatch, view)).toBe(true);
      const decorated = source();
      expect(decorated).toBe('<figure><img src="/image.png" alt="" role="none"></figure>');
      for (const invalid of [
        '<figure><img src="/image.png" alt="内容" role="none"></figure>',
        '<figure><a href="/x"><img src="/image.png" role="none"></a></figure>',
        '<figure><img src="/image.png" role="none"><figcaption>图注</figcaption></figure>',
        '<figure><img src="/image.png" role="button"></figure>',
      ]) {
        const unchanged = view.state.doc;
        expect(applyBlockHtml(view, canvas.codec, "image", decorated, invalid)).toBe("invalid");
        expect(view.state.doc).toBe(unchanged);
      }
      const saved = canvas.getTree();
      expect(saved.blocks[0]!.attrs).toEqual({ src: "/image.png", isDecorative: true });
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(source()).toBe(before);
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(source()).toBe(decorated);
      canvas.setTree(saved);
      expect(source()).toBe(decorated);
      expect(setImageDecorative(false)(view.state, view.dispatch, view)).toBe(true);
      expect(canvas.getTree().blocks[0]!.attrs).toEqual({ src: "/image.png", alt: "" });
      expect(applyBlockHtml(view, canvas.codec, "image", source(), decorated)).toBe("ok");
      expect(canvas.getTree().blocks[0]!.attrs!.isDecorative).toBe(true);
      canvas.setTree({
        v: 1,
        blocks: [{ id: "image", type: "core/image", attrs: { ...original, isDecorative: false } }],
      });
      expect(canvas.getTree().blocks[0]!.attrs).toEqual(original);
    } finally {
      canvas.destroy();
      host.remove();
    }
  });
  it("允许子块只限制直接新增，保留旧块重排、未知原类型和历史，局部拒绝而全局退到父外", () => {
    const host = document.createElement("div");
    document.body.append(host);
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1,
        blocks: [
          {
            id: "limited",
            type: "core/quote",
            attrs: { text: "旧正文", allowedBlocks: [] },
            children: [
              { id: "kept", type: "core/heading", attrs: { text: "已有标题" } },
              { id: "edit", type: "core/paragraph", attrs: { text: "可继续编辑" } },
              { id: "unknown", type: "future/widget", attrs: { payload: "原始内容" } },
            ],
          },
          { id: "outside", type: "core/heading", attrs: { text: "外部标题" } },
          { id: "outside-unknown", type: "future/widget", attrs: { payload: "可新增的未知类型" } },
          { id: "tail", type: "core/paragraph", attrs: { text: "文末" } },
        ],
      },
    });
    try {
      const { view, codec } = canvas;
      const target = (id: string) => findById(view.state.doc, id)!;
      const run = (command: Command) => command(view.state, view.dispatch, view);
      const select = (id: string) =>
        view.dispatch(
          view.state.tr.setSelection(NodeSelection.create(view.state.doc, target(id).pos)),
        );
      const original = canvas.getTree();
      select("limited");
      expect(run(transformBlock(codec, "core/paragraph"))).toBe(false);
      expect(canvas.getTree()).toEqual(original);
      select("kept");
      expect(run(duplicateBlocks)).toBe(false);
      expect(run(insertParagraph("after"))).toBe(false);
      const unchanged = view.state.doc;
      view.dispatch(
        view.state.tr.insert(
          target("limited").pos + 1,
          codec.schema.nodes.core_paragraph!.createAndFill()!,
        ),
      );
      expect(view.state.doc).toBe(unchanged);
      const rows = buildTree(codec, view.state.doc, new Set(["limited"]));
      const source = dragSource(
        rows,
        rows.findIndex((row) => row.id === "outside"),
        [],
      );
      expect(canDrop(view.state.doc, source, target("limited").pos, 1)).toBe(false);
      view.dispatch(closeHistory(view.state.tr));
      expect(run(moveBlocks(1))).toBe(true);
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(original);
      const pattern = patternInfo({
        name: "mixed",
        title: "混合样板",
        content: {
          v: 1,
          blocks: [
            { id: "pattern-p", type: "core/paragraph", attrs: { text: "样板段落" } },
            { id: "pattern-h", type: "core/heading", attrs: { text: "样板标题" } },
          ],
        },
      });
      expect(
        run(
          insertPattern(
            codec,
            pattern,
            target("limited").pos + target("limited").node.nodeSize - 1,
          ),
        ),
      ).toBe(false);
      const paragraph = target("edit");
      view.dispatch(
        view.state.tr.setSelection(TextSelection.create(view.state.doc, paragraph.pos + 2)),
      );
      expect(
        run(
          insertGlobalBlockWith(
            codec,
            CORE_BLOCKS.find((block) => block.name === "core/heading")!,
          ),
        ),
      ).toBe(true);
      expect(canvas.getTree().blocks[0]).toEqual(original.blocks[0]);
      expect(canvas.getTree().blocks[1]!.type).toBe("core/heading");
      expect(canvas.getTree().blocks.at(-1)!.id).toBe("tail");
      view.dispatch(
        view.state.tr.setNodeAttribute(target("limited").pos, "allowedBlocks", ["future/widget"]),
      );
      const foreign = target("outside-unknown").node;
      view.dispatch(
        view.state.tr.insert(target("limited").pos + target("limited").node.nodeSize - 1, foreign),
      );
      expect(canvas.getTree().blocks[0]!.children!.at(-1)).toMatchObject({
        type: "future/widget",
        attrs: { payload: "可新增的未知类型" },
      });
      // 新 schema 的真实段落可直接变为标题；禁用 slash 不消费用户原字串。
      canvas.setTree({
        v: 1,
        blocks: [
          {
            id: "slash-quote",
            type: "core/quote",
            attrs: { allowedBlocks: ["core/paragraph"] },
            children: [{ id: "query", type: "core/paragraph", attrs: { text: "/标题" } }],
          },
        ],
      });
      view.dispatch(
        view.state.tr.setSelection(
          TextSelection.create(view.state.doc, target("query").pos + 1 + "/标题".length),
        ),
      );
      const heading = buildCatalog(CORE_BLOCKS).find(
        (item) => item.definition.name === "core/heading",
      )!;
      const beforeSlash = canvas.getTree();
      expect(slashItems(canvas.slash, view.state).items).toEqual([]);
      expect(insertFromSlash(view, canvas.slash, heading)).toBe(false);
      expect(canvas.getTree()).toEqual(beforeSlash);
      view.dispatch(view.state.tr.setNodeAttribute(0, "allowedBlocks", null));
      expect(insertFromSlash(view, canvas.slash, heading)).toBe(true);
      expect(canvas.getTree().blocks[0]!.children![0]!.type).toBe("core/heading");
      canvas.setTree({
        v: 1,
        blocks: [{ id: "lead", type: "core/quote", attrs: { text: "旧文字" } }],
      });
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3)));
      expect(blockTarget(view.state)?.node.attrs.id).toBe("lead");
      expect(run(splitBlock)).toBe(true);
      expect(view.state.doc.firstChild!.child(1).attrs.quoteLead).toBe(false);
      expect(canvas.getTree().blocks[0]).toMatchObject({
        attrs: { text: "旧" },
        children: [{ type: "core/paragraph", attrs: { text: "文字" } }],
      });
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree().blocks[0]!.attrs!.text).toBe("旧文字");
    } finally {
      canvas.destroy();
      host.remove();
    }
  });

  it("全禁用父引用保留既有标题代码列表，真实 Enter 仍可在列表文字内增加孙级", () => {
    const host = document.createElement("div");
    document.body.append(host);
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1,
        blocks: [
          {
            id: "limited",
            type: "core/quote",
            attrs: { text: "原文", allowedBlocks: [] },
            children: [
              { id: "kept-heading", type: "core/heading", attrs: { text: "已有标题" } },
              { id: "kept-code", type: "core/code", attrs: { text: "code" } },
              {
                id: "kept-list",
                type: "core/list",
                children: [
                  { id: "kept-item", type: "core/list-item", attrs: { text: "列表文字" } },
                ],
              },
            ],
          },
        ],
      },
    });
    try {
      const { view } = canvas;
      const item = findById(view.state.doc, "kept-item")!;
      view.dispatch(
        view.state.tr.setSelection(
          TextSelection.create(view.state.doc, item.pos + 2 + "列表文字".length),
        ),
      );
      const event = new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true });
      view.dom.dispatchEvent(event);
      expect(event.defaultPrevented).toBe(true);
      expect(findById(view.state.doc, "kept-list")!.node.childCount).toBe(2);
      expect(canvas.getTree().blocks[0]!.children!.map((block) => block.type)).toEqual([
        "core/heading",
        "core/code",
        "core/list",
      ]);
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(findById(view.state.doc, "kept-list")!.node.childCount).toBe(1);
    } finally {
      canvas.destroy();
      host.remove();
    }
  });

  it("行内图片通过正文及代码HTML入口、引文独立PM保存，删除撤销与重开不丢对象", () => {
    const host = document.createElement("div");
    document.body.append(host);
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1,
        blocks: [
          { id: "p", type: "core/paragraph", attrs: { text: "前后" } },
          { id: "code", type: "core/code", attrs: { text: "前后" } },
          { id: "q", type: "core/quote", attrs: { text: "正文", citation: "作者" } },
        ],
      },
    });
    const { view, codec } = canvas;
    const image =
      '<a href="/image"><img class="wp-image-42" style="width: 120px;" src="/u/inline.png" alt="图片"></a>';
    const source = (id: string) => blockHtmlSource(codec, findById(view.state.doc, id)!.node)!;
    try {
      for (const id of ["p", "code"]) {
        const old = source(id);
        expect(applyBlockHtml(view, codec, id, old, old.replace("前后", `前${image}后`))).toBe(
          "ok",
        );
        expect(source(id)).toContain(image);
      }
      expect(findById(view.state.doc, "code")!.node.textContent).toBe("前后");
      for (const id of ["p", "code"]) {
        const target = findById(view.state.doc, id)!;
        view.dispatch(
          view.state.tr.setSelection(NodeSelection.create(view.state.doc, target.pos + 2)),
        );
        expect(blockTarget(view.state)!.node.attrs.id).toBe(id);
      }
      let detail: QuoteFormatDetail | undefined;
      view.dom.addEventListener(QUOTE_FORMAT_EVENT, (event) => {
        detail = (event as CustomEvent<QuoteFormatDetail>).detail;
      });
      host.querySelector("cite")!.focus();
      const inner = detail!.view;
      const picture = inner.state.schema.nodes.inlineImage!.create(
        { src: "/u/inline.png", alt: "图片", className: "wp-image-42", style: "width: 120px;" },
        null,
        [inner.state.schema.marks.link!.create({ href: "/image" })],
      );
      inner.dispatch(inner.state.tr.replaceWith(0, inner.state.doc.content.size, picture));
      expect(findById(view.state.doc, "q")!.node.attrs.citation).toBe(image);
      const saved = canvas.getTree();
      const clipboard = document.createElement("div");
      clipboard.appendChild(
        DOMSerializer.fromSchema(view.state.schema).serializeNode(
          findById(view.state.doc, "q")!.node,
        ),
      );
      expect(clipboard.querySelector("cite")!.innerHTML).toBe(image);
      canvas.setTree(saved);
      expect(host.querySelector("cite")!.hidden).toBe(false);
      expect(
        host
          .querySelector("cite")!
          .querySelector('img[src="/u/inline.png"]')!
          .getAttribute("style"),
      ).toBe("width: 120px;");
      host.querySelector("cite")!.focus();
      const reopened = detail!.view;
      reopened.dispatch(reopened.state.tr.delete(0, reopened.state.doc.content.size));
      expect(findById(view.state.doc, "q")!.node.attrs.citation).toBe("");
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(saved);
    } finally {
      canvas.destroy();
      host.remove();
    }
  });
  it("脚注按正文和出处统一编号，复制去重带正文、删除清理/撤销恢复，整篇剪贴板不丢注释", () => {
    const ids = [
      "11111111-1111-4111-8111-111111111111",
      "22222222-2222-4222-8222-222222222222",
      "33333333-3333-4333-8333-333333333333",
    ];
    const ref = (id: string, number = 9) =>
      `<sup data-fn="${id}" class="fn"><a href="#${id}" id="${id}-link">${number}</a></sup>`;
    const host = document.createElement("div"),
      otherHost = document.createElement("div");
    document.body.append(host, otherHost);
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1,
        blocks: [
          { id: "p", type: "core/paragraph", attrs: { text: `正文${ref(ids[0]!)}` } },
          {
            id: "q",
            type: "core/quote",
            attrs: { text: `引用${ref(ids[1]!)}`, citation: ref(ids[0]!), citationFormat: "html" },
          },
          { id: "c", type: "core/code", attrs: { text: "9", formattedText: ref(ids[2]!) } },
          {
            id: "notes",
            type: "core/footnotes",
            attrs: {
              notes: ids.map((id, index) => ({ id, content: `注释${index}<strong>粗体</strong>` })),
            },
          },
        ],
      },
    });
    const other = createCanvas(otherHost, { definitions: CORE_BLOCKS });
    const { view } = canvas;
    const notes = () =>
      findById(view.state.doc, "notes")!.node.attrs.notes as { id: string; content: string }[];
    try {
      expect([...host.querySelectorAll("sup[data-fn]")].map((node) => node.textContent)).toEqual([
        "1",
        "2",
        "3",
        "4",
      ]);
      expect(notes()).toHaveLength(4);
      expect(notes()[2]!.id).not.toBe(ids[0]);
      expect(notes()[2]!.content).toBe(notes()[0]!.content);
      expect(findById(view.state.doc, "c")!.node.textContent).toBe("4");
      const initial = canvas.getTree();
      const paragraph = view.state.doc.firstChild!;
      view.dispatch(view.state.tr.insert(paragraph.nodeSize - 1, paragraph.content));
      expect(notes()).toHaveLength(5);
      expect(notes()[1]!.id).not.toBe(ids[0]);
      expect(notes()[1]!.content).toBe(notes()[0]!.content);
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(initial);
      const clipboard = document.createElement("div");
      clipboard.append(
        DOMSerializer.fromSchema(view.state.schema).serializeFragment(view.state.doc.content),
      );
      expect(
        other.view.pasteHTML(
          cleanPastedHtml(clipboard.innerHTML),
          new Event("paste") as ClipboardEvent,
        ),
      ).toBe(true);
      const pasted = other.getTree().blocks.find((block) => block.type === "core/footnotes")!;
      expect(pasted.attrs!.notes).toEqual(notes());
      const payload = document.createElement("div");
      payload.append(
        view
          .someProp("clipboardSerializer")!
          .serializeFragment(Fragment.from(view.state.doc.firstChild!.lastChild!)),
      );
      expect(payload.innerHTML).toContain("data-np-note");
      other.setTree({
        v: 1,
        blocks: [{ id: "target", type: "core/paragraph", attrs: { text: "" } }],
      });
      const event = new Event("paste");
      Object.defineProperty(event, "clipboardData", {
        value: {
          files: [],
          items: [],
          getData: (type: string) => (type === "text/html" ? payload.innerHTML : ""),
        },
      });
      expect(other.view.pasteHTML(payload.innerHTML, event as ClipboardEvent)).toBe(true);
      expect(
        other.getTree().blocks.find((block) => block.type === "core/footnotes")!.attrs!.notes,
      ).toEqual([notes()[0]]);
      expect(JSON.stringify(other.getTree())).not.toContain("data-np-note");
      const tail = findById(view.state.doc, "notes")!;
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, tail.pos)));
      expect(duplicateBlocks(view.state)).toBe(false);
      expect(canInsertAt(view.state.doc, view.state.doc.content.size, tail.node.type)).toBe(false);
      const beforeMultiple = view.state.doc;
      view.dispatch(view.state.tr.insert(view.state.doc.content.size, tail.node));
      expect(view.state.doc).toBe(beforeMultiple);
      const tr = view.state.tr;
      const positions: number[] = [];
      view.state.doc.descendants((node, pos) => {
        if (node.type.name === "footnote") positions.push(pos);
      });
      for (const pos of positions.reverse()) tr.delete(pos, pos + 1);
      const quote = findById(tr.doc, "q")!;
      tr.setNodeAttribute(quote.pos, "citation", "").setNodeAttribute(
        quote.pos,
        "citationFormat",
        null,
      );
      view.dispatch(closeHistory(tr));
      expect(notes()).toEqual([]);
      expect(canvas.getTree().blocks.at(-1)!.type).toBe("core/footnotes");
      expect(host.querySelectorAll(".is-empty-footnotes .npe-ph")).toHaveLength(1);
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(initial);
      expect(host.querySelector(".is-empty-footnotes")).toBeNull();
      expect(host.querySelectorAll("[data-footnote-editable]")).toHaveLength(4);
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(notes()).toEqual([]);
      expect(host.querySelectorAll(".is-empty-footnotes .npe-ph")).toHaveLength(1);
    } finally {
      canvas.destroy();
      other.destroy();
      host.remove();
      otherHost.remove();
    }
  });

  it("公式经HTML和出处独立PM保留源码，选中原子定位所属引用或列表项，删除可撤销重开", () => {
    const host = document.createElement("div");
    document.body.append(host);
    const math =
      '<math data-latex="x^2"><semantics><msup><mi>x</mi><mn>2</mn></msup></semantics></math>';
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1,
        blocks: [
          { id: "code", type: "core/code", attrs: { text: "前后" } },
          {
            id: "q",
            type: "core/quote",
            attrs: { text: math, citation: math, citationFormat: "html" },
          },
          {
            id: "l",
            type: "core/list",
            children: [{ id: "li", type: "core/list-item", attrs: { text: math } }],
          },
        ],
      },
    });
    const { view, codec } = canvas;
    try {
      const code = findById(view.state.doc, "code")!;
      const source = blockHtmlSource(codec, code.node)!;
      expect(
        applyBlockHtml(view, codec, "code", source, source.replace("前后", `前${math}后`)),
      ).toBe("ok");
      expect(findById(view.state.doc, "code")!.node.textContent).toBe("前x^2后");
      let atom = 0;
      view.state.doc.descendants((node, pos) => {
        if (node.type.name === "inlineMath") {
          atom++;
          view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
          expect(["code", "q", "li"]).toContain(blockTarget(view.state)!.node.attrs.id);
        }
      });
      expect(atom).toBe(3);
      let detail: QuoteFormatDetail | undefined;
      view.dom.addEventListener(QUOTE_FORMAT_EVENT, (event) => {
        detail = (event as CustomEvent<QuoteFormatDetail>).detail;
      });
      const cite = host.querySelector("cite")!;
      cite.focus();
      expect(detail!.view.state.doc.textContent).toBe("x^2");
      const saved = canvas.getTree();
      detail!.view.dispatch(detail!.view.state.tr.delete(0, detail!.view.state.doc.content.size));
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(saved);
      canvas.setTree(saved);
      expect(host.querySelector("cite math")!.getAttribute("data-latex")).toBe("x^2");
    } finally {
      canvas.destroy();
      host.remove();
    }
  });

  it("引文独立 PM 只在真实编辑时迁移表示，字面文字、行内标记与父历史共同保存", async () => {
    const host = document.createElement("div");
    document.body.append(host);
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1,
        blocks: [
          {
            id: "quote",
            type: "core/quote",
            attrs: { text: "正文", citation: " <b>旧</b> & " },
          },
        ],
      },
    });
    const { view } = canvas;
    let detail: QuoteFormatDetail | undefined;
    view.dom.addEventListener(QUOTE_FORMAT_EVENT, (event) => {
      detail = (event as CustomEvent<QuoteFormatDetail>).detail;
    });
    const citationNode = () => view.state.doc.firstChild!;
    const cite = () => host.querySelector("cite")!;
    const keyboard = (inner: EditorView, key: string, shiftKey = false) =>
      inner.dom.dispatchEvent(
        new KeyboardEvent("keydown", {
          key,
          ctrlKey: true,
          shiftKey,
          bubbles: true,
          cancelable: true,
        }),
      );
    try {
      cite().focus();
      const inner = detail!.view;
      expect(inner.state.doc.textContent).toBe(" <b>旧</b> & ");
      expect(inner.state.doc.firstChild!.marks).toEqual([]);
      const before = canvas.getTree();
      inner.dispatch(
        inner.state.tr.setSelection(
          TextSelection.create(inner.state.doc, inner.state.doc.content.size),
        ),
      );
      keyboard(inner, "b");
      expect(inner.state.storedMarks?.map((mark) => mark.type.name)).toEqual(["strong"]);
      expect(canvas.getTree()).toEqual(before);
      inner.dispatch(inner.state.tr.insertText("字"));
      expect(citationNode().attrs).toMatchObject({
        citation: " &lt;b&gt;旧&lt;/b&gt; &amp; <strong>字</strong>",
        citationFormat: "html",
      });
      keyboard(inner, "z");
      expect(canvas.getTree()).toEqual(before);
      expect(inner.state.doc.textContent).toBe(" <b>旧</b> & ");
      inner.dispatch(
        inner.state.tr.setSelection(
          TextSelection.create(inner.state.doc, 0, inner.state.doc.content.size),
        ),
      );
      keyboard(inner, "b");
      keyboard(inner, "i");
      inner.dispatch(
        inner.state.tr.addMark(
          0,
          inner.state.doc.content.size,
          inner.state.schema.marks.link!.create({
            href: "/author",
            target: "_blank",
            rel: "noreferrer",
          }),
        ),
      );
      expect(citationNode().attrs.citation).toBe(
        '<a href="/author" target="_blank" rel="noreferrer noopener"> <strong><em>&lt;b&gt;旧&lt;/b&gt; &amp;</em></strong> </a>',
      );
      const caret = inner.state.selection;
      const same = inner.dom.firstChild;
      view.dispatch(
        view.state.tr.setNodeMarkup(0, undefined, { ...citationNode().attrs, textAlign: "center" }),
      );
      expect(inner.state.selection.eq(caret)).toBe(true);
      expect(inner.dom.firstChild).toBe(same);
      canvas.setTree({
        v: 1,
        blocks: [
          {
            id: "quote",
            type: "core/quote",
            attrs: {
              text: "正文",
              citation: ' <bdo lang="fr" dir="rtl"><b><kbd>新</kbd></b></bdo> <br><sub>城市</sub>',
              citationFormat: "html",
            },
          },
        ],
      });
      cite().focus();
      expect(detail!.view.state.doc.child(1).marks.map((mark) => mark.type.name)).toEqual([
        "language",
        "strong",
        "kbd",
      ]);
      const importedCitation = ' <bdo lang="fr" dir="rtl"><b><kbd>新</kbd></b></bdo> <br><sub>城市</sub>';
      expect(citationNode().attrs.citation).toBe(importedCitation);
      expect(cite().querySelector("br + sub")?.textContent).toBe("城市");
      expect(detail!.view.state.doc.child(1).marks[0]!.attrs).toEqual({ lang: "fr", dir: "rtl" });
      // 引文粘贴也经同一白名单与schema，空语言和默认方向保留，尖括号仍为字面。
      const citationEditor = detail!.view;
      citationEditor.dispatch(
        citationEditor.state.tr.setSelection(
          TextSelection.create(citationEditor.state.doc, 0, citationEditor.state.doc.content.size),
        ),
      );
      const paste = new Event("paste", { cancelable: true });
      Object.defineProperty(paste, "clipboardData", {
        value: {
          getData: (type: string) =>
            type === "text/html"
              ? '<bdo lang="" dir="ltr"><kbd><em>paste &lt;x&gt;</em></kbd></bdo>'
              : "paste <x>",
        },
      });
      expect(
        citationEditor.props.handlePaste!(citationEditor, paste as ClipboardEvent, Slice.empty),
      ).toBe(true);
      expect(citationEditor.state.doc.textContent).toBe("paste <x>");
      expect(citationNode().attrs.citation).toBe(
        '<bdo lang="" dir="ltr"><em><kbd>paste &lt;x&gt;</kbd></em></bdo>',
      );
      const savedCitation = canvas.getTree();
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(citationNode().attrs.citation).toBe(importedCitation);
      canvas.setTree(savedCitation);
      cite().focus();
      expect(detail!.view.state.doc.firstChild!.marks.map((mark) => mark.type.name)).toEqual([
        "language",
        "em",
        "kbd",
      ]);
      canvas.setTree({
        v: 1,
        blocks: [{ id: "quote", type: "core/quote", attrs: { text: "正文" } }],
      });
      const empty = canvas.getTree();
      toggleQuoteCitation("quote")(view.state, view.dispatch, view);
      view.focus();
      await Promise.resolve();
      const blank = detail!.view;
      expect(document.activeElement).toBe(cite());
      expect(cite().contains(document.getSelection()!.anchorNode)).toBe(true);
      expect(cite().parentElement!.getAttribute("contenteditable")).toBe("false");
      expect(quoteCitationOpen(view.state, citationNode())).toBe(true);
      keyboard(blank, "b");
      expect(canvas.getTree()).toEqual(empty);
      let bubbled = false;
      const globalKey = () => {
        bubbled = true;
      };
      document.addEventListener("keydown", globalKey);
      keyboard(blank, "k");
      document.removeEventListener("keydown", globalKey);
      expect(detail!.action).toBe("link");
      expect(bubbled).toBe(false);
      const popup = document.createElement("button");
      popup.className = "npe-quote-format-toolbar";
      document.body.append(popup);
      popup.focus();
      await Promise.resolve();
      expect(detail!.action).toBe("link");
      popup.className = "";
      popup.blur();
      popup.focus();
      await Promise.resolve();
      expect(detail!.action).toBe("close");
      popup.remove();
      blank.focus();
      blank.dispatch(blank.state.tr.insertText(" <em>字面</em> & "));
      expect(citationNode().attrs.citation).toBe(
        "<strong> &lt;em&gt;字面&lt;/em&gt; &amp; </strong>",
      );
      keyboard(blank, "z");
      expect(citationNode().attrs.citationFormat).toBeNull();
      keyboard(blank, "z", true);
      expect(blank.state.doc.textContent).toBe(" <em>字面</em> & ");
      blank.dispatch(blank.state.tr.delete(0, blank.state.doc.content.size));
      expect(citationNode().attrs).toMatchObject({ citation: "", citationFormat: null });
      const bound = canvas.getTree();
      canvas.setTree({
        ...bound,
        blocks: bound.blocks.map((block) => ({
          ...block,
          attrs: { ...block.attrs, citation: "只读" },
          bindings: { citation: { source: "core/content", args: { key: "author" } } },
        })),
      });
      expect(cite().getAttribute("contenteditable")).toBe("false");
      expect(toggleQuoteCitation("quote")(view.state, view.dispatch, view)).toBe(false);
    } finally {
      canvas.destroy();
      host.remove();
    }
  });
  it("代码源码显式添加安全行内格式，字面源码和空白逐字保存，危险草稿不改正文与历史", () => {
    const literal = "  <tag>\n\n &\t文字\n";
    const view = new EditorView(document.createElement("div"), {
      state: EditorState.create({
        doc: treeToDoc(codec, {
          v: 1,
          blocks: [
            {
              id: "code",
              type: "core/code",
              attrs: {
                text: literal,
                language: "html",
                anchor: "literal",
                customCss: "opacity:.7;",
                future: { keep: true },
              },
            },
          ],
        }),
        plugins: [idsPlugin(), history()],
      }),
    });
    try {
      const node = () => view.state.doc.firstChild!;
      const source = () => blockHtmlSource(codec, node())!;
      const original = source();
      expect(node().firstChild!.marks).toEqual([]);
      const format = document.createElement("template");
      format.innerHTML = original;
      format.content.querySelector("code")!.innerHTML =
        '<strong>  &lt;t</strong>ag&gt;\n\n &amp;\t<a href="/safe" title="说明"><bdo lang="fr" dir="rtl"><em><u><s><code><mark><kbd><sub><sup>文字</sup></sub></kbd></mark></code></s></u></em></bdo></a>\n';
      const before = view.state.doc;
      expect(applyBlockHtml(view, codec, "code", original, format.innerHTML)).toBe("ok");
      expect(node().textContent).toBe(literal);
      expect(node().firstChild!.marks.map((mark) => mark.type.name)).toEqual(["strong"]);
      expect(node().child(1).marks).toEqual([]);
      const marked: string[] = [];
      node().forEach((child) => {
        if (child.text === "文字") marked.push(...child.marks.map((mark) => mark.type.name));
      });
      expect(marked).toEqual([
        "link",
        "language",
        "em",
        "underline",
        "strike",
        "code",
        "mark",
        "kbd",
        "sub",
        "sup",
      ]);
      const edited = source();
      expect(edited).toContain('<code class="language-html"><strong>  &lt;t</strong>');
      const saved = docToTree(codec, view.state.doc);
      expect(saved.blocks[0]!.attrs).toMatchObject({ text: literal, future: { keep: true } });
      expect(saved.blocks[0]!.attrs!.formattedText).toContain("<strong>");
      const reopened = treeToDoc(codec, saved);
      expect(blockHtmlSource(codec, reopened.firstChild!)).toBe(edited);
      for (const dangerous of [
        "<script>alert(1)</script>",
        '<a href="javascript:alert(1)">坏</a>',
        '<a href="java&#10;script:alert(1)">坏</a>',
        '<a href="data:text/html,bad">坏</a>',
        '<strong onclick="alert(1)">坏</strong>',
        '<kbd onclick="alert(1)">坏</kbd>',
        '<bdo lang="fr" dir="auto">坏</bdo>',
        '<bdo lang="fr" dir="rtl" style="color:red">坏</bdo>',
        '<bdo lang="fr" dir="rtl" onclick="bad()">坏</bdo>',
        '<mark style="color:red">坏</mark>',
        "<strong>坏<br>换行</strong>",
        "<!--注释-->",
        "<span>未建模</span>",
        "<img src='//x.test/x.png'>",
      ]) {
        const unchanged = view.state.doc;
        const draft = edited.replace("ag&gt;", `ag&gt;${dangerous}`);
        expect(applyBlockHtml(view, codec, "code", edited, draft), dangerous).toBe("invalid");
        expect(view.state.doc).toBe(unchanged);
      }
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(view.state.doc.eq(before)).toBe(true);
      expect(source()).toBe(original);
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(source()).toBe(edited);
      expect(
        applyBlockHtml(view, codec, "code", original, original.replace("文字", "旧草稿")),
      ).toBe("conflict");
      expect(applyBlockHtml(view, codec, "code", edited, original)).toBe("ok");
      expect(node().textContent).toBe(literal);
      node().forEach((child) => expect(child.marks).toEqual([]));
      expect(docToTree(codec, view.state.doc).blocks[0]!.attrs).not.toHaveProperty("formattedText");
      // 历史纯文本中的标签只作为字面文本显示；没有 formattedText 就不恢复任何标记。
      const legacy = treeToDoc(codec, {
        v: 1,
        blocks: [
          {
            id: "legacy",
            type: "core/code",
            attrs: {
              text: "<strong>历史</strong>\n\t",
            },
          },
        ],
      });
      expect(blockHtmlSource(codec, legacy.firstChild!)).toContain(
        "&lt;strong&gt;历史&lt;/strong&gt;\n\t",
      );
      expect(legacy.firstChild!.firstChild!.marks).toEqual([]);
    } finally {
      view.destroy();
    }
  });

  it("代码站点往返 WP 外观和语言、保留字面空白，兼容旧 pre 并拒绝不支持的源码", () => {
    const view = new EditorView(document.createElement("div"), {
      state: EditorState.create({
        doc: treeToDoc(codec, {
          v: 1,
          blocks: [
            {
              id: "code",
              type: "core/code",
              attrs: {
                text: "  <tag>\n\n &\t文字\n",
                language: "html",
                anchor: "code-anchor",
                className: "sample",
                blockWidth: "wide",
                customCss: "opacity:.7;",
                customFontSize: "21px",
                lineHeight: "1.6",
                customMarginTop: "12px",
                customPaddingLeft: "8px",
                border: { width: "2px", style: "dashed", future: true },
                borderRadius: { all: "4px" },
                gradient: "sunset",
                textColor: "primary",
                fontFamily: "mono",
                fontWeight: "700",
                future: { keep: true },
                lock: { remove: true },
              },
            },
          ],
        }),
        plugins: [idsPlugin(), history()],
      }),
    });
    try {
      const node = () => view.state.doc.firstChild!;
      const source = () => blockHtmlSource(codec, node())!;
      const root = () => {
        const template = document.createElement("template");
        template.innerHTML = source();
        return template.content.firstElementChild!;
      };
      const original = source();
      expect(original).toContain('class="wp-block-code alignwide sample has-custom-css');
      expect(original).toContain('id="code-anchor"');
      expect(original).toContain("border-style:dashed;border-width:2px;border-radius:4px");
      expect(original).toContain("margin-top:12px;padding-left:8px;font-size:21px");
      expect(original).toContain(
        '<code class="language-html">  &lt;tag&gt;\n\n &amp;\t文字\n</code>',
      );
      const attrs = node().attrs;
      expect(applyBlockHtml(view, codec, "code", original, original.replace("文字", "正文"))).toBe(
        "ok",
      );
      expect(node().attrs).toEqual(attrs);
      expect(node().textContent).toBe("  <tag>\n\n &\t正文\n");
      expect(node().firstChild!.marks).toEqual([]);
      const edit = root();
      edit.setAttribute("id", "updated-code");
      edit.classList.remove("alignwide", "has-sunset-gradient-background");
      edit.setAttribute(
        "style",
        "border-style:solid;border-width:3px;padding-top:2em;font-size:18px;line-height:1.8;background:linear-gradient(90deg, #fff 0%, #000 100%)",
      );
      edit.firstElementChild!.setAttribute("class", "language-css");
      expect(applyBlockHtml(view, codec, "code", source(), edit.outerHTML)).toBe("ok");
      expect(node().attrs).toMatchObject({
        language: "css",
        anchor: "updated-code",
        blockWidth: null,
        border: { width: "3px", style: "solid", future: true },
        customFontSize: "18px",
        customPaddingTop: "2em",
        lineHeight: "1.8",
        lock: { remove: true },
      });
      expect(docToTree(codec, view.state.doc).blocks[0]!.attrs!.future).toEqual({ keep: true });
      const edited = source();
      for (const invalid of [
        edited.replace("wp-block-code", "wp-block-code alignfull"),
        edited.replace("wp-block-code", "wp-block-code has-text-align-center"),
        edited.replace("wp-block-code", "wp-block-code has-drop-cap"),
        edited.replace('style="', 'style="margin-left:1px;'),
        edited.replace('style="', 'style="padding-top:-1px;'),
        edited.replace('style="', 'style="position:absolute;'),
        edited.replace('class="language-css"', 'class="language-css other"'),
        edited.replace('class="language-css"', 'class="language-css&#10;"'),
        edited.replace('class="language-css"', 'onclick="alert(1)"'),
        edited.replace("正文", '<strong style="color:red">正文</strong>'),
        edited.replace("正文", "正文<!--注释-->"),
      ]) {
        const before = view.state.doc;
        expect(applyBlockHtml(view, codec, "code", source(), invalid), invalid).toBe("invalid");
        expect(view.state.doc).toBe(before);
      }
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(node().attrs).toEqual(attrs);
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(source()).toBe(edited);
      expect(applyBlockHtml(view, codec, "code", original, edited)).toBe("conflict");
      for (const language of ["c#", "vb.net"]) {
        const languageSource = source().replace(
          'class="language-css"',
          `class="language-${language}"`,
        );
        expect(applyBlockHtml(view, codec, "code", source(), languageSource)).toBe("ok");
        expect(node().attrs.language).toBe(language);
        expect(undo(view.state, view.dispatch)).toBe(true);
        expect(node().attrs.language).toBe("css");
      }
      // 旧源码无语言类时保留既有语言，带 WP 属性的源码移除类时明确清空。
      expect(
        applyBlockHtml(
          view,
          codec,
          "code",
          source(),
          "<pre><code>\t旧 &lt;literal&gt;\n\n</code></pre>",
        ),
      ).toBe("ok");
      expect(node().attrs.language).toBe("css");
      const cleared = root();
      cleared.firstElementChild!.removeAttribute("class");
      expect(applyBlockHtml(view, codec, "code", source(), cleared.outerHTML)).toBe("ok");
      expect(node().attrs.language).toBe("");
      const saved = docToTree(codec, view.state.doc);
      expect(docToTree(codec, treeToDoc(codec, saved))).toEqual(saved);
      const opened = source();
      const bound = {
        ...saved,
        blocks: saved.blocks.map((block) => ({
          ...block,
          bindings: { text: { source: "core/content", args: { key: "title" } } },
        })),
      };
      view.updateState(
        EditorState.create({ doc: treeToDoc(codec, bound), plugins: [idsPlugin(), history()] }),
      );
      expect(blockHtmlSource(codec, node())).toBeNull();
      expect(applyBlockHtml(view, codec, "code", opened, opened.replace("旧", "绑定"))).toBe(
        "conflict",
      );
    } finally {
      view.destroy();
    }
  });

  it("文字边框站点往返 WP 预设、分边及圆角，局部编辑保留其他字段并拒绝危险和冲突输入", () => {
    const samples = [
      {
        attrs: {
          border: {
            color: "var:preset|color|accent-1",
            style: "dashed",
            width: "2px",
            future: { keep: true },
          },
          borderRadius: { all: "4px", extension: true },
        },
        marker: "has-border-color has-accent-1-border-color ",
        css: "border-style:dashed;border-width:2px;border-radius:4px",
      },
      {
        attrs: {
          border: { color: "#778899", style: "dotted", width: "2px" },
          borderRadius: {
            topLeft: "5px",
            topRight: "7px",
            bottomLeft: "0",
            bottomRight: "3px",
            extension: true,
          },
        },
        marker: "has-border-color ",
        css: "border-color:#778899;border-style:dotted;border-width:2px;border-top-left-radius:5px;border-top-right-radius:7px;border-bottom-left-radius:0;border-bottom-right-radius:3px",
      },
      {
        attrs: {
          border: { width: "2px", style: "historic-style", unknown: 9 },
          borderBottom: { width: "historic-width", future: true },
        },
        marker: "",
        css: "border-width:2px",
      },
      {
        attrs: {
          borderTop: {
            color: "var:preset|color|accent-1",
            style: "dashed",
            width: "1px",
            future: true,
          },
          borderRight: { width: "3px", extension: "keep" },
          borderRadius: { topLeft: "4px", bottomRight: "8px", extension: true },
        },
        marker: "",
        css: "border-top-left-radius:4px;border-bottom-right-radius:8px;border-top-color:var(--wp--preset--color--accent-1);border-top-style:dashed;border-top-width:1px;border-right-width:3px",
      },
    ];
    const view = new EditorView(document.createElement("div"), {
      state: EditorState.create({
        doc: treeToDoc(codec, {
          v: 1,
          blocks: ["core/paragraph", "core/heading"].flatMap((type, kind) =>
            samples.map((sample, index) => ({
              id: `border-${kind}-${index}`,
              type,
              attrs: {
                text: "参考文字",
                ...sample.attrs,
                className: "plugin",
                customCss: "opacity:.7;",
                anchor: "chapter",
                future: { keep: true },
              },
            })),
          ),
        }),
        plugins: [idsPlugin(), history()],
      }),
    });
    try {
      for (const kind of [0, 1])
        for (const [index, sample] of samples.entries()) {
          const id = `border-${kind}-${index}`;
          const target = () => findById(view.state.doc, id)!;
          const source = () => blockHtmlSource(codec, target().node)!;
          const tag = kind ? "h2" : "p";
          const classes = `${kind ? "wp-block-heading " : ""}plugin ${sample.marker}has-custom-css`;
          expect(source()).toBe(
            `<${tag}${kind ? ' id="chapter"' : ""} class="${classes}"${kind ? "" : ' id="chapter"'} style="${sample.css}">参考文字</${tag}>`,
          );
          const originalAttrs = target().node.attrs;
          expect(
            applyBlockHtml(view, codec, id, source(), source().replace("参考文字", "边框正文")),
          ).toBe("ok");
          expect(target().node.attrs).toEqual(originalAttrs);
          const template = document.createElement("template");
          template.innerHTML = source();
          const root = template.content.firstElementChild!;
          const entries = (root.getAttribute("style") ?? "")
            .split(";")
            .filter(
              (entry) =>
                !entry.startsWith("border-right-width:") &&
                !entry.startsWith("border-top-right-radius:") &&
                !entry.startsWith("border-radius:"),
            );
          if (index === 0)
            entries.push(
              "border-top-left-radius:4px",
              "border-bottom-left-radius:4px",
              "border-bottom-right-radius:4px",
            );
          entries.push("border-right-width:9px", "border-top-right-radius:11px");
          root.setAttribute("style", entries.join(";"));
          const before = view.state.doc;
          expect(applyBlockHtml(view, codec, id, source(), root.outerHTML)).toBe("ok");
          expect(target().node.attrs.border).toEqual(originalAttrs.border);
          expect(target().node.attrs.borderTop).toEqual(originalAttrs.borderTop);
          expect(target().node.attrs.borderBottom).toEqual(originalAttrs.borderBottom);
          expect(target().node.attrs.borderRight).toEqual({
            ...(originalAttrs.borderRight ?? {}),
            width: "9px",
          });
          const previousRadius = originalAttrs.borderRadius ?? {};
          const otherCorners: Record<string, unknown> = { ...previousRadius };
          delete otherCorners.all;
          expect(target().node.attrs.borderRadius).toEqual({
            ...otherCorners,
            ...(index === 0 ? { topLeft: "4px", bottomLeft: "4px", bottomRight: "4px" } : {}),
            topRight: "11px",
          });
          const after = view.state.doc;
          expect(undo(view.state, view.dispatch)).toBe(true);
          expect(view.state.doc.eq(before)).toBe(true);
          expect(redo(view.state, view.dispatch)).toBe(true);
          expect(view.state.doc.eq(after)).toBe(true);
          for (const invalid of [
            source().replace("border-right-width:9px", "border-right-width:-1px"),
            source().replace("border-right-width:9px", "border-right-width:calc(1px)"),
            source().replace(
              "border-right-width:9px",
              "border-right-width:9px;border-right-width:1px",
            ),
            source().replace("border-right-width:9px", "border-right-style:double"),
            source().replace(
              "border-right-width:9px",
              "border-right-color:url(https://example.com/border)",
            ),
            source().replace("border-right-width:9px", "border-radius:2px"),
            source().replace("plugin", "plugin has-border-color"),
            source().replace(
              "plugin",
              "plugin has-border-color has-forged-border-color has-other-border-color",
            ),
          ]) {
            const current = view.state.doc;
            expect(applyBlockHtml(view, codec, id, source(), invalid), invalid).toBe("invalid");
            expect(view.state.doc).toBe(current);
          }
          expect(
            applyBlockHtml(
              view,
              codec,
              id,
              source(),
              source().replace("border-top-right-radius:11px", "border-top-right-radius:0"),
            ),
          ).toBe("ok");
          expect(target().node.attrs.borderRadius.topRight).toBe("0");
          // 只移除一边已表现的字段，不会清掉同一记录中的扩展数据。
          expect(
            applyBlockHtml(
              view,
              codec,
              id,
              source(),
              source().replace(/;?border-right-width:9px/, ""),
            ),
          ).toBe("ok");
          expect(target().node.attrs.borderRight).toEqual(
            index === 3 ? { extension: "keep" } : null,
          );
          if (index === 0) {
            expect(
              applyBlockHtml(
                view,
                codec,
                id,
                source(),
                source().replace("has-accent-1-border-color", "has-base-border-color"),
              ),
            ).toBe("ok");
            expect(target().node.attrs.border).toEqual({
              ...originalAttrs.border,
              color: "var:preset|color|base",
            });
            view.dispatch(
              view.state.tr.setNodeMarkup(target().pos, undefined, {
                ...target().node.attrs,
                className: "plugin has-border-color has-accent-1-border-color",
              }),
            );
            expect(source()).not.toContain("has-accent-1-border-color");
            expect(
              applyBlockHtml(
                view,
                codec,
                id,
                source(),
                source().replace(" has-border-color has-base-border-color", ""),
              ),
            ).toBe("ok");
            const borderWithoutColor: Record<string, unknown> = { ...originalAttrs.border };
            delete borderWithoutColor.color;
            expect(target().node.attrs.border).toEqual(borderWithoutColor);
            expect(target().node.attrs.className).toBe("plugin");
          }
          view.dispatch(
            view.state.tr.setNodeMarkup(target().pos, undefined, {
              ...target().node.attrs,
              customTextColor: "#234567",
              customFontSize: "21px",
              customGradient: "linear-gradient(120deg,#778899,#ffffff)",
              customMarginTop: "12px",
              customPaddingLeft: "5px",
              blockWidth: "full",
              align: "right",
            }),
          );
          expect(source()).toMatch(/style="border-/);
          const combinedAttrs = target().node.attrs;
          expect(
            applyBlockHtml(view, codec, id, source(), source().replace("边框正文", "组合正文")),
          ).toBe("ok");
          expect(target().node.attrs).toEqual(combinedAttrs);
        }
      const saved = docToTree(codec, view.state.doc);
      expect(docToTree(codec, treeToDoc(codec, saved))).toEqual(saved);
      const first = saved.blocks[0]!;
      const opened = blockHtmlSource(codec, view.state.doc.firstChild!)!;
      const bindings = { borderTop: { source: "future/border", args: {} } };
      const bound = { ...saved, blocks: [{ ...first, bindings }, ...saved.blocks.slice(1)] };
      view.updateState(
        EditorState.create({ doc: treeToDoc(codec, bound), plugins: [idsPlugin(), history()] }),
      );
      expect(blockHtmlSource(codec, view.state.doc.firstChild!)).toBeNull();
      expect(
        applyBlockHtml(view, codec, first.id, opened, opened.replace("组合正文", "绑定草稿")),
      ).toBe("conflict");
      expect(docToTree(codec, view.state.doc)).toEqual(bound);
    } finally {
      view.destroy();
    }
  });

  it("文本渐变站点按 WP 四种组合往返源码，替换与移除保留底色、宽度及绑定", () => {
    const linear = "linear-gradient(120deg,#778899,#ffffff)";
    const radial = "radial-gradient(#778899,#ffffff)";
    const cases = [
      {
        attrs: {
          customTextColor: "#234567",
          backgroundColor: "base",
          gradient: "sunset",
          customGradient: radial,
        },
        classes:
          "has-sunset-gradient-background has-base-background-color has-text-color has-background",
        style: "color:#234567",
      },
      {
        attrs: { backgroundColor: "base", customGradient: linear },
        classes: "has-background",
        style: `background:${linear}`,
      },
      {
        attrs: { customBackgroundColor: "#ffcc00", gradient: "sunset" },
        classes: "has-sunset-gradient-background has-background",
        style: "background-color:#ffcc00",
      },
      {
        attrs: { customBackgroundColor: "#ffcc00", customGradient: radial },
        classes: "has-background",
        style: `background:${radial};background-color:#ffcc00`,
      },
    ];
    const view = new EditorView(document.createElement("div"), {
      state: EditorState.create({
        doc: treeToDoc(codec, {
          v: 1,
          blocks: ["core/paragraph", "core/heading"].flatMap((type, kind) =>
            cases.flatMap((sample, index) =>
              [false, true].map((extra) => ({
                id: `gradient-${kind}-${index}-${extra}`,
                type,
                attrs: {
                  text: "参考文字",
                  ...sample.attrs,
                  ...(extra
                    ? { className: "plugin", customCss: "opacity:.7;", anchor: "chapter" }
                    : {}),
                  future: { keep: true },
                },
              })),
            ),
          ),
        }),
        plugins: [idsPlugin(), history()],
      }),
    });
    try {
      for (const kind of [0, 1]) {
        for (const [index, sample] of cases.entries()) {
          for (const extra of [false, true]) {
            const id = `gradient-${kind}-${index}-${extra}`;
            const target = () => findById(view.state.doc, id)!;
            const source = () => blockHtmlSource(codec, target().node)!;
            const tag = kind ? "h2" : "p";
            const classes = `${kind ? "wp-block-heading " : ""}${extra ? "plugin has-custom-css " : ""}${sample.classes}`;
            expect(source()).toBe(
              `<${tag}${kind && extra ? ' id="chapter"' : ""} class="${classes}"${!kind && extra ? ' id="chapter"' : ""} style="${sample.style}">参考文字</${tag}>`,
            );
            const originalAttrs = target().node.attrs;
            expect(
              applyBlockHtml(view, codec, id, source(), source().replace("参考文字", "渐变正文")),
            ).toBe("ok");
            expect(target().node.attrs).toEqual(originalAttrs);
            const before = view.state.doc;
            const template = document.createElement("template");
            template.innerHTML = source();
            const root = template.content.firstElementChild!;
            root.classList.remove("has-sunset-gradient-background", "has-base-background-color");
            root.setAttribute(
              "style",
              `background:${radial}` +
                (sample.style.includes("background-color:")
                  ? ";background-color:#ffcc00"
                  : sample.style.startsWith("color:")
                    ? ";color:#234567"
                    : ""),
            );
            expect(applyBlockHtml(view, codec, id, source(), root.outerHTML)).toBe("ok");
            expect(target().node.attrs).toMatchObject({ gradient: null, customGradient: radial });
            // 渐变隐藏的预设底色保留在原节点，不能当作用户删除。
            if ("backgroundColor" in sample.attrs)
              expect(target().node.attrs.backgroundColor).toBe("base");
            const after = view.state.doc;
            if (!after.eq(before)) {
              expect(undo(view.state, view.dispatch)).toBe(true);
              expect(view.state.doc.eq(before)).toBe(true);
              expect(redo(view.state, view.dispatch)).toBe(true);
              expect(view.state.doc.eq(after)).toBe(true);
            }
            for (const invalid of [
              source().replace(radial, "url(https://example.com/background.png)"),
              source().replace(radial, "linear-gradient(120deg,#fff,url(javascript:alert(1)))"),
              source().replace("has-background", "has-background has-sunset-gradient-background"),
              source().replace(radial, "radial-gradient(#fff 90%,#000 10%)"),
            ]) {
              const current = view.state.doc;
              expect(applyBlockHtml(view, codec, id, source(), invalid), invalid).toBe("invalid");
              expect(view.state.doc).toBe(current);
            }
            if ("customBackgroundColor" in sample.attrs) {
              expect(
                applyBlockHtml(
                  view,
                  codec,
                  id,
                  source(),
                  source().replace(";background-color:#ffcc00", ""),
                ),
              ).toBe("ok");
              expect(target().node.attrs).toMatchObject({
                customGradient: radial,
                customBackgroundColor: null,
              });
              expect(
                applyBlockHtml(
                  view,
                  codec,
                  id,
                  source(),
                  source().replace(
                    `background:${radial}`,
                    `background:${radial};background-color:#ffcc00`,
                  ),
                ),
              ).toBe("ok");
              expect(target().node.attrs.customBackgroundColor).toBe("#ffcc00");
            }
            template.innerHTML = source();
            const without = template.content.firstElementChild!;
            without.setAttribute(
              "style",
              sample.style.includes("background-color:")
                ? "background-color:#ffcc00"
                : sample.style.startsWith("color:")
                  ? "color:#234567"
                  : "",
            );
            if (!("customBackgroundColor" in sample.attrs))
              without.classList.remove("has-background");
            expect(applyBlockHtml(view, codec, id, source(), without.outerHTML)).toBe("ok");
            expect(target().node.attrs).toMatchObject({ gradient: null, customGradient: null });
            if ("backgroundColor" in sample.attrs)
              expect(source()).toContain("has-base-background-color");
            // 移除渐变后，再经源码选择预设，独立宽度不受影响。
            view.dispatch(
              view.state.tr.setNodeMarkup(target().pos, undefined, {
                ...target().node.attrs,
                blockWidth: "full",
                align: "right",
              }),
            );
            template.innerHTML = source();
            const preset = template.content.firstElementChild!;
            preset.classList.add("has-sunset-gradient-background", "has-background");
            expect(applyBlockHtml(view, codec, id, source(), preset.outerHTML)).toBe("ok");
            expect(target().node.attrs).toMatchObject({
              gradient: "sunset",
              customGradient: null,
              blockWidth: "full",
              align: "right",
            });
          }
        }
      }
      const saved = docToTree(codec, view.state.doc);
      expect(docToTree(codec, treeToDoc(codec, saved))).toEqual(saved);
      const first = saved.blocks[0]!;
      const opened = blockHtmlSource(codec, view.state.doc.firstChild!)!;
      const bindings = { gradient: { source: "future/gradient", args: { key: "theme" } } };
      const bound = { ...saved, blocks: [{ ...first, bindings }, ...saved.blocks.slice(1)] };
      view.updateState(
        EditorState.create({ doc: treeToDoc(codec, bound), plugins: [idsPlugin(), history()] }),
      );
      expect(blockHtmlSource(codec, view.state.doc.firstChild!)).toBeNull();
      expect(applyBlockHtml(view, codec, first.id, opened, opened.replace("sunset", "ocean"))).toBe(
        "conflict",
      );
      expect(docToTree(codec, view.state.doc)).toEqual(bound);
    } finally {
      view.destroy();
    }
  });

  it("文本宽度源码按 WP 顺序独立往返，撤销恢复旧宽度并保留文字方向及绑定", () => {
    const view = new EditorView(document.createElement("div"), {
      state: EditorState.create({
        doc: treeToDoc(codec, {
          v: 1,
          blocks: ["core/paragraph", "core/heading"].map((type, index) => ({
            id: `width-${index}`,
            type,
            attrs: {
              text: "示例",
              align: "right",
              blockWidth: "wide",
              dropCap: index === 0,
              className: "plugin is-style-display",
              anchor: "chapter",
              customCss: "opacity:.7;",
              customTextColor: "#234567",
              backgroundColor: "base",
              fontFamily: "body",
              fontSize: "large",
              customMarginTop: "12px",
              lineHeight: "1.6",
              future: { keep: true },
            },
          })),
        }),
        plugins: [idsPlugin(), history()],
      }),
    });
    try {
      for (const index of [0, 1]) {
        const id = `width-${index}`;
        const target = () => findById(view.state.doc, id)!;
        const source = () => blockHtmlSource(codec, target().node)!;
        const tag = index === 0 ? "p" : "h2";
        const classes = `${index ? "wp-block-heading " : ""}has-text-align-right ${index ? "" : "has-drop-cap "}alignwide plugin is-style-display has-custom-css has-base-background-color has-text-color has-background has-body-font-family has-large-font-size`;
        expect(source()).toBe(
          `<${tag} ${index ? `id="chapter" class="${classes}"` : `class="${classes}" id="chapter"`} style="color:#234567;margin-top:12px;line-height:1.6">示例</${tag}>`,
        );
        const original = source();
        const attrs = target().node.attrs;
        const before = view.state.doc;
        expect(
          applyBlockHtml(
            view,
            codec,
            id,
            original,
            original.replace("alignwide", "alignfull").replace("示例", "全幅正文"),
          ),
        ).toBe("ok");
        expect(target().node.attrs).toEqual({ ...attrs, blockWidth: "full" });
        const after = view.state.doc;
        expect(undo(view.state, view.dispatch)).toBe(true);
        expect(view.state.doc.eq(before)).toBe(true);
        expect(source()).toBe(original);
        expect(redo(view.state, view.dispatch)).toBe(true);
        expect(view.state.doc.eq(after)).toBe(true);
        for (const invalid of [
          source().replace("alignfull", "alignwide alignfull"),
          source().replace("alignfull", "alignleft"),
        ]) {
          const current = view.state.doc;
          expect(applyBlockHtml(view, codec, id, source(), invalid)).toBe("invalid");
          expect(view.state.doc).toBe(current);
        }
        expect(applyBlockHtml(view, codec, id, source(), source().replace(" alignfull", ""))).toBe(
          "ok",
        );
        expect(target().node.attrs).toEqual({ ...attrs, blockWidth: null });
        expect(source()).toContain("has-text-align-right");
        // bare 旧语法不把缺失的宽度类当作清空外观。
        expect(
          applyBlockHtml(
            view,
            codec,
            id,
            source(),
            source().replace("has-text-align-right", "has-text-align-right alignfull"),
          ),
        ).toBe("ok");
        expect(applyBlockHtml(view, codec, id, source(), `<${tag}>旧正文</${tag}>`)).toBe("ok");
        expect(target().node.attrs).toEqual({ ...attrs, blockWidth: "full" });
        // 字段中的新宽度压过旧类；删掉投影时同时清理旧类，不能复活宽幅。
        view.dispatch(
          view.state.tr.setNodeMarkup(target().pos, undefined, {
            ...target().node.attrs,
            className: "plugin alignwide",
          }),
        );
        expect(source()).toContain("alignfull plugin");
        expect(source()).not.toContain("alignwide");
        expect(applyBlockHtml(view, codec, id, source(), source().replace(" alignfull", ""))).toBe(
          "ok",
        );
        expect(target().node.attrs).toMatchObject({
          blockWidth: null,
          align: "right",
          className: "plugin",
        });
        // 只有历史类的文档仍可编辑；改宽度后迁移到独立字段。
        view.dispatch(
          view.state.tr.setNodeMarkup(target().pos, undefined, {
            ...target().node.attrs,
            className: "plugin alignwide",
          }),
        );
        expect(source()).toContain("alignwide plugin");
        expect(
          applyBlockHtml(view, codec, id, source(), source().replace("alignwide", "alignfull")),
        ).toBe("ok");
        expect(target().node.attrs).toMatchObject({
          blockWidth: "full",
          align: "right",
          className: "plugin",
        });
        const opened = source();
        const bound = docToTree(codec, view.state.doc);
        const block = bound.blocks.find((block) => block.id === id)!;
        const bindings = { blockWidth: { source: "future/width", args: {} } };
        view.updateState(
          EditorState.create({
            doc: treeToDoc(codec, {
              ...bound,
              blocks: bound.blocks.map((item) => (item === block ? { ...item, bindings } : item)),
            }),
            plugins: [idsPlugin(), history()],
          }),
        );
        expect(blockHtmlSource(codec, target().node)).toBeNull();
        const boundDoc = view.state.doc;
        expect(
          applyBlockHtml(view, codec, id, opened, opened.replace("alignfull", "alignwide")),
        ).toBe("conflict");
        expect(view.state.doc).toBe(boundDoc);
        expect(
          docToTree(codec, view.state.doc).blocks.find((block) => block.id === id)!.bindings,
        ).toEqual(bindings);
      }
      const saved = docToTree(codec, view.state.doc);
      expect(docToTree(codec, treeToDoc(codec, saved))).toEqual(saved);
    } finally {
      view.destroy();
    }
  });

  it("文本站点往返 WP 五项样式和额外 CSS 标记，保留历史值并拒绝不可表达与危险源码", () => {
    const nestedCss =
      "  text-decoration:underline; & strong { color:#123456; } @media (min-width:600px) { & { word-spacing:6px; } }  ";
    const view = new EditorView(document.createElement("div"), {
      state: EditorState.create({
        doc: treeToDoc(codec, {
          v: 1,
          blocks: ["core/paragraph", "core/heading"].map((type, index) => ({
            id: `text-${index}`,
            type,
            attrs: {
              text: "参考<strong>文本</strong>",
              customTextColor: "#234567",
              customBackgroundColor: "#ffcc00",
              customFontSize: "21px",
              lineHeight: "1.6",
              customMarginTop: "12px",
              customCss: nestedCss,
              fontWeight: "历史值",
              future: { keep: true },
            },
          })),
        }),
        plugins: [idsPlugin(), history()],
      }),
    });
    try {
      for (const index of [0, 1]) {
        const id = `text-${index}`;
        const source = () => blockHtmlSource(codec, findById(view.state.doc, id)!.node)!;
        const tag = index === 0 ? "p" : "h2";
        const original = source();
        expect(original).toBe(
          `<${tag} class="${index ? "wp-block-heading " : ""}has-custom-css has-text-color has-background" style="color:#234567;background-color:#ffcc00;margin-top:12px;font-size:21px;line-height:1.6">参考<strong>文本</strong></${tag}>`,
        );
        const previous = findById(view.state.doc, id)!.node.attrs;
        const generated = scopedBlockCss(nestedCss)!.className;
        expect(original).not.toContain(generated);
        expect(
          applyBlockHtml(
            view,
            codec,
            id,
            original,
            original.replace('class="', `class="${generated} `),
          ),
        ).toBe("ok");
        expect(findById(view.state.doc, id)!.node.attrs).toEqual(previous);
        expect(applyBlockHtml(view, codec, id, original, original.replace("参考", "正文"))).toBe(
          "ok",
        );
        expect(findById(view.state.doc, id)!.node.attrs).toEqual(previous);
        const edited = source().replace("#234567", "#123456").replace("12px", "-4px");
        expect(applyBlockHtml(view, codec, id, source(), edited)).toBe("ok");
        expect(findById(view.state.doc, id)!.node.attrs).toMatchObject({
          customTextColor: "#123456",
          customMarginTop: "-4px",
          fontWeight: "历史值",
          customCss: nestedCss,
        });
        for (const invalid of [
          source().replace("color:#123456", "color:expression(alert(1))"),
          source().replace("color:#123456", "color:red"),
          source().replace("color:#123456", "color:#123456;color:#ffffff"),
          source().replace("line-height:1.6", "position:fixed"),
          source().replace(
            "has-background",
            "has-background has-sunset-gradient-background has-ocean-gradient-background",
          ),
          source().replace("has-background", "has-background has-large-font-size"),
          source().replace("<strong>", '<strong onclick="alert(1)">'),
        ]) {
          const before = view.state.doc;
          expect(applyBlockHtml(view, codec, id, source(), invalid), invalid).toBe("invalid");
          expect(view.state.doc).toBe(before);
        }
        const template = document.createElement("template");
        template.innerHTML = source();
        const root = template.content.firstElementChild!;
        root.classList.add("has-text-align-center", "editor-note");
        root.setAttribute("id", `anchor-${index}`);
        if (index === 0) root.classList.add("has-drop-cap");
        expect(applyBlockHtml(view, codec, id, source(), root.outerHTML)).toBe("ok");
        expect(findById(view.state.doc, id)!.node.attrs).toMatchObject({
          align: "center",
          anchor: `anchor-${index}`,
          className: "editor-note",
          ...(index === 0 ? { dropCap: true } : {}),
        });
        // 旧 bare 标签只改正文，不会隐式清理已有外观。
        const styled = findById(view.state.doc, id)!.node.attrs;
        expect(applyBlockHtml(view, codec, id, source(), `<${tag}>旧模式</${tag}>`)).toBe("ok");
        expect(findById(view.state.doc, id)!.node.attrs).toEqual(styled);
        expect(
          applyBlockHtml(view, codec, id, source(), source().replace("has-custom-css ", "")),
        ).toBe("ok");
        expect(findById(view.state.doc, id)!.node.attrs.customCss).toBeNull();
        const before = view.state.doc;
        expect(
          applyBlockHtml(
            view,
            codec,
            id,
            source(),
            source().replace('class="', 'class="has-custom-css '),
          ),
        ).toBe("invalid");
        expect(view.state.doc).toBe(before);
        // WP 的两类预设都先输出颜色预设类，字体族以类表示，且标题锚点位于 class 之前。
        const current = findById(view.state.doc, id)!;
        view.dispatch(
          view.state.tr.setNodeMarkup(current.pos, undefined, {
            ...current.node.attrs,
            align: null,
            dropCap: false,
            anchor: "chapter",
            className: "plugin is-style-display",
            customCss: "opacity: 0.75;",
            textColor: "accent-1",
            backgroundColor: "base",
            fontSize: "large",
            customFontSize: null,
            fontFamily: "body",
            marginTop: "20",
            customMarginTop: null,
            paddingBottom: "30",
          }),
        );
        const presetClasses = `${index ? "wp-block-heading " : ""}plugin is-style-display has-custom-css has-accent-1-color has-base-background-color has-text-color has-background has-body-font-family has-large-font-size`;
        expect(source()).toBe(
          `<${tag} ${index ? `id="chapter" class="${presetClasses}"` : `class="${presetClasses}" id="chapter"`} style="margin-top:var(--wp--preset--spacing--20);padding-bottom:var(--wp--preset--spacing--30);line-height:1.6">旧模式</${tag}>`,
        );
        const presetAttrs = findById(view.state.doc, id)!.node.attrs;
        expect(
          applyBlockHtml(view, codec, id, source(), source().replace("旧模式", "预设正文")),
        ).toBe("ok");
        expect(findById(view.state.doc, id)!.node.attrs).toEqual(presetAttrs);
        expect(
          applyBlockHtml(
            view,
            codec,
            id,
            source(),
            source().replace(" has-body-font-family", " has-heading-font-family"),
          ),
        ).toBe("ok");
        expect(findById(view.state.doc, id)!.node.attrs.fontFamily).toBe("heading");
        expect(
          applyBlockHtml(
            view,
            codec,
            id,
            source(),
            source().replace(" has-accent-1-color", "").replace(" has-text-color", ""),
          ),
        ).toBe("ok");
        expect(findById(view.state.doc, id)!.node.attrs).toMatchObject({
          textColor: null,
          customTextColor: null,
        });
      }
      const saved = docToTree(codec, view.state.doc);
      const reopened = treeToDoc(codec, JSON.parse(JSON.stringify(saved)));
      expect(docToTree(codec, reopened)).toEqual(saved);
      for (const id of ["text-0", "text-1"])
        expect(blockHtmlSource(codec, findById(reopened, id)!.node)).toBe(
          blockHtmlSource(codec, findById(view.state.doc, id)!.node),
        );
    } finally {
      view.destroy();
    }
  });

  it("经典转换保留同级顺序、嵌套列表、备注、旧属性与撤销，对受保护区块不执行", () => {
    const source = {
      id: "classic",
      type: "core/freeform",
      attrs: {
        html: "<p>甲</p><ol start='3'><li>一<ul><li>二</li></ul></li></ol><!--note--><custom-tag>值</custom-tag>",
        pluginField: "保留",
      },
    };
    const state = stateOf(JSON.stringify({ v: 1, blocks: [source] }));
    const converted = run(convertClassic(codec, "classic"), state)!;
    const blocks = docToTree(codec, converted.doc).blocks;
    expect(blocks.map((block) => block.type)).toEqual([
      "core/paragraph",
      "core/list",
      "core/html",
      "core/html",
    ]);
    expect(blocks[0]).toMatchObject({ id: "classic", attrs: { pluginField: "保留" } });
    expect(blocks[1]).toMatchObject({
      attrs: { start: 3, ordered: true },
      children: [{ children: [{ type: "core/list" }] }],
    });
    expect(blocks[2]?.attrs?.html).toBe("<!--note-->");
    expect(blocks[3]?.attrs?.html).toBe("<custom-tag>值</custom-tag>");
    const locked = stateOf(
      JSON.stringify({
        v: 1,
        blocks: [{ ...source, attrs: { ...source.attrs, lock: { remove: true } } }],
      }),
    );
    expect(convertClassic(codec, "classic")(locked)).toBe(false);
  });

  it("分隔符站点按 WP 源码切换元素、套色和间距，保留扩展与历史数据并拒绝不可表达输入", () => {
    const view = new EditorView(document.createElement("div"), {
      state: EditorState.create({
        doc: treeToDoc(codec, {
          v: 1,
          blocks: [
            {
              id: "separator",
              type: "core/separator",
              name: "章节线",
              attrs: {
                align: "none",
                style: "plugin-style",
                className: "extension is-style-plugin",
                anchor: "chapter",
                backgroundColor: "base",
                customBackgroundColor: "#abc",
                marginTop: "50",
                customMarginTop: "9px",
                customMarginBottom: "-2px",
                pluginHint: { keep: true },
                lock: { move: true },
              },
            },
          ],
        }),
        plugins: [history()],
      }),
    });
    const currentNode = () => view.state.doc.firstChild!;
    const source = () => blockHtmlSource(codec, currentNode())!;
    const parse = (html: string) => {
      const template = document.createElement("template");
      template.innerHTML = html;
      return parseSeparatorHtml(currentNode(), template.content.firstElementChild!);
    };
    try {
      expect(
        separatorHtmlSource(
          treeToDoc(codec, {
            v: 1,
            blocks: [{ id: "plain", type: "core/separator" }],
          }).firstChild!,
        ),
      ).toBe('<hr class="wp-block-separator has-alpha-channel-opacity"/>');
      const initialTree = docToTree(codec, view.state.doc);
      const initial = source();
      expect(initial).toBe(
        '<hr class="wp-block-separator has-text-color has-base-color has-alpha-channel-opacity has-base-background-color has-background extension is-style-plugin" id="chapter" style="margin-top:var(--wp--preset--spacing--50);margin-bottom:-2px"/>',
      );
      expect(parse(initial)!.eq(currentNode())).toBe(true);
      expect(applyBlockHtml(view, codec, "separator", initial, initial)).toBe("ok");
      const switched = initial.replace(/^<hr/, "<div").replace(/\/>$/, "></div>");
      expect(applyBlockHtml(view, codec, "separator", initial, switched)).toBe("ok");
      expect(docToTree(codec, view.state.doc).blocks[0]!.attrs).toMatchObject({
        tagName: "div",
        align: "none",
        style: "plugin-style",
        customBackgroundColor: "#abc",
        customMarginTop: "9px",
        pluginHint: { keep: true },
      });
      expect(source()).toBe(switched);
      const custom =
        '<hr class="wp-block-separator alignfull has-text-color has-css-opacity has-background extension is-style-plugin is-style-dots" id="next" style="background-color:#123456;color:#123456;margin-top:12px;margin-bottom:var(--wp--preset--spacing--60)"/>';
      expect(applyBlockHtml(view, codec, "separator", source(), custom)).toBe("ok");
      const customTree = docToTree(codec, view.state.doc);
      expect(customTree.blocks[0]).toMatchObject({
        id: "separator",
        name: "章节线",
        attrs: {
          opacity: "css",
          align: "full",
          anchor: "next",
          style: "dots",
          className: "extension is-style-plugin",
          customBackgroundColor: "#123456",
          customMarginTop: "12px",
          marginBottom: "60",
          pluginHint: { keep: true },
          lock: { move: true },
        },
      });
      expect(customTree.blocks[0]!.attrs).not.toHaveProperty("backgroundColor");
      expect(customTree.blocks[0]!.attrs).not.toHaveProperty("marginTop");
      expect(source()).toBe(custom);
      expect(separatorHtmlSource(treeToDoc(codec, customTree).firstChild!)).toBe(custom);
      for (const invalid of [
        custom.replace(' id="next"', ' onclick="alert(1)"'),
        custom.replace('id="next"', 'id="bad anchor"'),
        custom.replace("/>", ">正文</hr>"),
        custom.replace("<hr", "<div").replace("/>", "><!-- 注释 --></div>"),
        custom.replace("margin-top:12px", "margin-left:12px"),
        custom.replace("margin-top:12px", "margin-top:calc(1px + 2px)"),
        custom.replace("margin-top:12px", "margin-top:12px;unknown:1"),
        custom.replace("margin-top:12px", "margin-top:12px;margin-top:13px"),
        custom.replace("margin-top:12px", "margin-top:12px!important"),
        custom.replace("color:#123456;", "color:red;"),
        custom.replace("background-color:#123456", "background:linear-gradient(red,blue)"),
        custom.replace(
          "has-background",
          "has-background has-sunset-gradient-background has-other-gradient-background",
        ),
        custom.replace("has-background", "has-background has-red-color"),
        custom.replace("is-style-dots", "is-style-unknown"),
        custom.replace("has-css-opacity", "has-css-opacity has-alpha-channel-opacity"),
        custom.replace("alignfull", "alignfull alignwide"),
      ]) {
        expect(applyBlockHtml(view, codec, "separator", source(), invalid), invalid).toBe(
          "invalid",
        );
        expect(docToTree(codec, view.state.doc)).toEqual(customTree);
      }
      const gradient = "linear-gradient(135deg,#0693e3 0%,#9b51e0 100%)";
      const gradientNode = treeToDoc(codec, {
        v: 1,
        blocks: [
          {
            id: "g",
            type: "core/separator",
            attrs: {
              customGradient: gradient,
              customBackgroundColor: "#123456",
              customMarginTop: "3px",
              pluginHint: { keep: true },
            },
          },
        ],
      }).firstChild!;
      const gradientSource = separatorHtmlSource(gradientNode);
      expect(gradientSource).toBe(
        '<hr class="wp-block-separator has-text-color has-alpha-channel-opacity has-background" style="background-color:#123456;color:#123456;margin-top:3px"/>',
      );
      const parseGradientSource = (html: string) => {
        const template = document.createElement("template");
        template.innerHTML = html;
        return parseSeparatorHtml(gradientNode, template.content.firstElementChild!);
      };
      expect(parseGradientSource(gradientSource)!.eq(gradientNode)).toBe(true);
      const presetGradient = parseGradientSource(
        gradientSource.replace("has-background", "has-sunset-gradient-background has-background"),
      )!;
      expect(presetGradient.attrs.gradient).toBe("sunset");
      expect(presetGradient.attrs.customGradient).toBeNull();
      expect(presetGradient.attrs.customBackgroundColor).toBe("#123456");
      const shadowed = gradientNode.type.createChecked({
        ...gradientNode.attrs,
        gradient: "sunset",
      });
      const shadowedTemplate = document.createElement("template");
      shadowedTemplate.innerHTML = separatorHtmlSource(shadowed);
      expect(
        parseSeparatorHtml(shadowed, shadowedTemplate.content.firstElementChild!)!.eq(shadowed),
      ).toBe(true);
      shadowedTemplate.innerHTML = '<hr class="wp-block-separator has-alpha-channel-opacity"/>';
      const removedPreset = parseSeparatorHtml(
        shadowed,
        shadowedTemplate.content.firstElementChild!,
      )!;
      expect(removedPreset.attrs.gradient).toBeNull();
      expect(removedPreset.attrs.customGradient).toBeNull();
      const handWritten = parseGradientSource(
        gradientSource.replace("margin-top:3px", `background:${gradient};margin-top:3px`),
      )!;
      expect(handWritten.attrs.customGradient).toBe(gradient);
      expect(handWritten.attrs).toMatchObject({ npExtraAttrs: { pluginHint: { keep: true } } });
      for (const invalidGradient of [
        "url(javascript:x)",
        "linear-gradient(red,blue)",
        "linear-gradient(0deg,#fff 90%,#000 20%)",
        `${gradient};position:fixed`,
      ]) {
        expect(
          parseGradientSource(
            gradientSource.replace(
              "margin-top:3px",
              `background:${invalidGradient};margin-top:3px`,
            ),
          ),
        ).toBeNull();
      }
      const clearedGradient = parseGradientSource(
        '<hr class="wp-block-separator has-alpha-channel-opacity"/>',
      )!;
      expect(clearedGradient.attrs.customGradient).toBeNull();
      const noGradient = treeToDoc(codec, {
        v: 1,
        blocks: [{ id: "plain-gradient", type: "core/separator" }],
      }).firstChild!;
      const unsupported = document.createElement("template");
      unsupported.innerHTML =
        '<hr class="wp-block-separator has-alpha-channel-opacity has-background"/>';
      expect(parseSeparatorHtml(noGradient, unsupported.content.firstElementChild!)).toBeNull();
      const rawCss = "  border-bottom-style: dashed;\n color: red; ";
      const cssNode = gradientNode.type.createChecked({
        ...gradientNode.attrs,
        backgroundColor: "base",
        gradient: "midnight",
        customBackgroundColor: null,
        style: "dots",
        className: "plugin",
        customCss: rawCss,
      });
      const cssSource = separatorHtmlSource(cssNode);
      expect(cssSource).toBe(
        '<hr class="wp-block-separator has-text-color has-base-color has-alpha-channel-opacity has-midnight-gradient-background has-background plugin is-style-dots has-custom-css" style="margin-top:3px"/>',
      );
      const cssTemplate = document.createElement("template");
      cssTemplate.innerHTML = cssSource;
      expect(parseSeparatorHtml(cssNode, cssTemplate.content.firstElementChild!)!.eq(cssNode)).toBe(
        true,
      );
      const nestedCss = "  border-bottom-style:dashed; &::before { color:red; }  ";
      const generated = scopedBlockCss(nestedCss)!.className;
      const compiledNode = cssNode.type.createChecked({
        ...cssNode.attrs,
        customCss: nestedCss,
        className: `plugin ${generated}`,
      });
      cssTemplate.innerHTML = separatorHtmlSource(compiledNode);
      expect(cssTemplate.innerHTML).not.toContain(generated);
      const restored = parseSeparatorHtml(compiledNode, cssTemplate.content.firstElementChild!)!;
      expect(restored.attrs.className).toBe("plugin");
      expect(restored.attrs.customCss).toBe(nestedCss);
      cssTemplate.innerHTML = separatorHtmlSource(restored).replace(
        'class="',
        `class="${generated} `,
      );
      expect(
        parseSeparatorHtml(restored, cssTemplate.content.firstElementChild!)!.attrs.className,
      ).toBe("plugin");
      cssTemplate.innerHTML = cssSource.replace(" has-custom-css", "");
      const removedCss = parseSeparatorHtml(cssNode, cssTemplate.content.firstElementChild!)!;
      expect(removedCss.attrs.customCss).toBeNull();
      expect(removedCss.attrs.npExtraAttrs).toEqual(cssNode.attrs.npExtraAttrs);
      cssTemplate.innerHTML = cssSource;
      expect(parseSeparatorHtml(removedCss, cssTemplate.content.firstElementChild!)).toBeNull();
      const rejectedCss = cssNode.type.createChecked({
        ...cssNode.attrs,
        customCss: "background:url(javascript:x)",
      });
      const rejectedSource = separatorHtmlSource(rejectedCss);
      expect(rejectedSource).not.toContain("has-custom-css");
      expect(rejectedSource).not.toContain("javascript");
      cssTemplate.innerHTML = rejectedSource;
      expect(
        parseSeparatorHtml(rejectedCss, cssTemplate.content.firstElementChild!)!.eq(rejectedCss),
      ).toBe(true);
      const cleared = '<div class="wp-block-separator has-alpha-channel-opacity extension"></div>';
      expect(applyBlockHtml(view, codec, "separator", source(), cleared)).toBe("ok");
      expect(source()).toBe(cleared);
      expect(docToTree(codec, view.state.doc).blocks[0]!.attrs).toEqual({
        tagName: "div",
        className: "extension",
        lock: { move: true },
        pluginHint: { keep: true },
      });
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(docToTree(codec, view.state.doc)).toEqual(customTree);
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(source()).toBe(switched);
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(docToTree(codec, view.state.doc)).toEqual(initialTree);
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(source()).toBe(switched);
    } finally {
      view.destroy();
    }
  });

  it("视频旧默认、内联播放与显式预加载经源码和保存重开保持，非法策略不进入正文", () => {
    const view = new EditorView(document.createElement("div"), {
      state: EditorState.create({
        doc: treeToDoc(codec, {
          v: 1,
          blocks: [
            {
              id: "video",
              type: "core/video",
              attrs: {
                src: "/v.mp4",
                caption: "<em>说明</em>",
                pluginHint: { keep: true },
                tracks: [{ src: "/zh.vtt", id: 9 }],
              },
            },
          ],
        }),
        plugins: [history()],
      }),
    });
    try {
      const original = blockHtmlSource(codec, view.state.doc.firstChild!)!;
      expect(original).toContain(" playsinline");
      expect(original).not.toContain("preload=");
      expect(applyBlockHtml(view, codec, "video", original, original)).toBe("ok");
      const old = docToTree(codec, view.state.doc);
      expect(old.blocks[0]!.attrs).not.toHaveProperty("playsInline");
      expect(old.blocks[0]!.attrs).not.toHaveProperty("preload");
      const edited = original.replace(" playsinline", ' preload="none"');
      expect(applyBlockHtml(view, codec, "video", original, edited)).toBe("ok");
      const saved = docToTree(codec, view.state.doc);
      expect(saved.blocks[0]!.attrs).toMatchObject({
        playsInline: false,
        preload: "none",
        caption: "<em>说明</em>",
        pluginHint: { keep: true },
        tracks: [{ src: "/zh.vtt", id: 9 }],
      });
      const current = blockHtmlSource(codec, view.state.doc.firstChild!)!;
      expect(current).not.toContain("playsinline");
      expect(current).toContain('preload="none"');
      const copied = DOMSerializer.fromSchema(schema).serializeNode(
        view.state.doc.firstChild!,
      ) as HTMLElement;
      expect(copied.querySelector("video")!.getAttribute("preload")).toBe("none");
      expect(copied.querySelector("video")!.hasAttribute("playsinline")).toBe(false);
      expect(copied.querySelector("track")!.getAttribute("src")).toBe("/zh.vtt");
      expect(blockHtmlSource(codec, treeToDoc(codec, saved).firstChild!)).toBe(current);
      expect(
        applyBlockHtml(
          view,
          codec,
          "video",
          current,
          current.replace('preload="none"', 'preload="invalid"'),
        ),
      ).toBe("invalid");
      expect(docToTree(codec, view.state.doc)).toEqual(saved);
      const reset = current.replace(' preload="none"', " playsinline");
      expect(applyBlockHtml(view, codec, "video", current, reset)).toBe("ok");
      expect(docToTree(codec, view.state.doc).blocks[0]!.attrs).not.toHaveProperty("preload");
      expect(docToTree(codec, view.state.doc).blocks[0]!.attrs).not.toHaveProperty("playsInline");
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(docToTree(codec, view.state.doc)).toEqual(saved);
    } finally {
      view.destroy();
    }
  });

  it("站点正文从嵌套源码修改、移动、拒绝危险输入到撤销与保存重开都保留原区块", () => {
    const view = new EditorView(document.createElement("div"), {
      state: EditorState.create({
        doc: treeToDoc(codec, {
          v: 1,
          blocks: [
            {
              id: "group",
              type: "core/group",
              attrs: { className: "正文容器", future: { version: 3 } },
              children: [
                {
                  id: "paragraph",
                  type: "core/paragraph",
                  name: "导语",
                  attrs: {
                    text: "原文",
                    lock: { move: false, remove: true },
                    textColor: "primary",
                    className: "导语外观",
                    future: { keep: [1, 2] },
                  },
                },
                {
                  id: "heading",
                  type: "core/heading",
                  attrs: { text: "原标题", level: 2, lock: { remove: true } },
                },
                {
                  id: "code",
                  type: "core/code",
                  attrs: {
                    text: "<b>字面量</b>\n  &amp;\n\n",
                    lock: { remove: true },
                    future: { language: "html" },
                  },
                },
              ],
            },
            {
              id: "bound",
              type: "core/paragraph",
              attrs: { text: "动态标题" },
              bindings: { text: { source: "core/content", args: { key: "title" } } },
            },
            {
              id: "unknown",
              type: "future/card",
              attrs: { payload: { html: "<b>扩展原文</b>" } },
            },
          ],
        }),
        plugins: [idsPlugin(), history(), blockLocksPlugin()],
      }),
    });
    try {
      const target = (id: string) => findById(view.state.doc, id)!;
      const source = (id: string) => blockHtmlSource(codec, target(id).node);
      const initial = docToTree(codec, view.state.doc);
      expect(source("paragraph")).toBe('<p class="has-primary-color has-text-color">原文</p>');
      expect(source("heading")).toBe('<h2 class="wp-block-heading">原标题</h2>');
      expect(source("code")).toBe(
        '<pre class="wp-block-code"><code>&lt;b&gt;字面量&lt;/b&gt;\n  &amp;amp;\n\n</code></pre>',
      );
      for (const id of ["group", "bound", "unknown"]) expect(source(id)).toBeNull();

      const opened = source("paragraph")!;
      const originalAttrs = target("paragraph").node.attrs;
      // 源码打开期间移动节点并改未表现的元数据，应用时仍按稳定 ID 定位正文。
      view.dispatch(
        view.state.tr.setSelection(
          TextSelection.create(view.state.doc, target("paragraph").pos + 1),
        ),
      );
      expect(moveBlocks(1)(view.state, view.dispatch)).toBe(true);
      const moved = target("paragraph");
      view.dispatch(
        view.state.tr.setNodeMarkup(moved.pos, undefined, {
          ...moved.node.attrs,
          customFontSize: "legacy-size",
        }),
      );
      const beforeHtml = view.state.doc;
      const edited =
        '<p><strong>粗</strong><em>斜</em><u>下划线</u><s>删除</s><code>代码</code><mark>高亮</mark><sub>下标</sub><sup>上标</sup><br><a href="https://example.com/" title="站点">安全链接</a><a href="/about">站内</a><a href="mailto:hi@example.com">邮件</a><a href="tel:123">电话</a></p>';
      expect(applyBlockHtml(view, codec, "paragraph", opened, edited)).toBe("ok");
      expect(source("paragraph")).toBe(
        edited.replace("<p>", '<p class="has-primary-color has-text-color">'),
      );
      expect(target("paragraph").node.attrs).toEqual({
        ...originalAttrs,
        customFontSize: "legacy-size",
      });
      expect(
        docToTree(codec, view.state.doc).blocks[0]!.children!.map((block) => block.id),
      ).toEqual(["heading", "paragraph", "code"]);
      const afterHtml = view.state.doc;
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(view.state.doc.eq(beforeHtml)).toBe(true);
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(view.state.doc.eq(afterHtml)).toBe(true);

      // 拒绝任何未支持的结构和属性，画布与历史中的有效内容不受影响。
      for (const invalid of [
        "<p><script>alert(1)</script></p>",
        '<p onclick="alert(1)">事件</p>',
        '<p><strong style="color:red">外观</strong></p>',
        '<p><a href="javascript:alert(1)">脚本链接</a></p>',
        '<p><a href="data:text/html,script">数据链接</a></p>',
        '<p><a href="java&#10;script:alert(1)">隐藏换行</a></p>',
        '<p><a href="/" target="_top">不支持的目标</a></p>',
        '<p><img src="javascript:bad"></p>',
        "<p>甲</p><p>乙</p>",
        "前缀<p>正文</p>",
        "<h2>跨类型</h2>",
        "<p><!--注释--></p>",
      ]) {
        const beforeInvalid = view.state.doc;
        expect(
          applyBlockHtml(view, codec, "paragraph", source("paragraph")!, invalid),
          invalid,
        ).toBe("invalid");
        expect(view.state.doc).toBe(beforeInvalid);
      }

      const headingOpened = source("heading")!;
      expect(applyBlockHtml(view, codec, "heading", headingOpened, "<p>跨类型</p>")).toBe(
        "invalid",
      );
      expect(applyBlockHtml(view, codec, "heading", headingOpened, "<h3><b>新标题</b></h3>")).toBe(
        "ok",
      );
      expect(source("heading")).toBe('<h3 class="wp-block-heading"><strong>新标题</strong></h3>');
      const latest = view.state.doc;
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(source("heading")).toBe(headingOpened);
      expect(source("paragraph")).toBe(
        edited.replace("<p>", '<p class="has-primary-color has-text-color">'),
      );
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(view.state.doc.eq(latest)).toBe(true);
      const beforeConflict = view.state.doc;
      const draft = "<h4>尚未应用的草稿</h4>";
      expect(applyBlockHtml(view, codec, "heading", headingOpened, draft)).toBe("conflict");
      expect(view.state.doc).toBe(beforeConflict);
      expect(applyBlockHtml(view, codec, "missing", opened, edited)).toBe("conflict");
      expect(applyBlockHtml(view, codec, "bound", "<p>动态标题</p>", edited)).toBe("conflict");

      // 代码源码只接收转义后的字面文本，缩进、实体和末尾空行都保存为原文。
      const codeOpened = source("code")!;
      const codeAttrs = target("code").node.attrs;
      const codeEdited =
        '<pre class="wp-block-code"><code>&lt;script&gt;alert(1)&lt;/script&gt;\n  &amp;entity;\n\n</code></pre>';
      expect(applyBlockHtml(view, codec, "code", codeOpened, codeEdited)).toBe("ok");
      expect(source("code")).toBe(codeEdited);
      expect(target("code").node.textContent).toBe("<script>alert(1)</script>\n  &entity;\n\n");
      expect(target("code").node.attrs).toEqual(codeAttrs);
      expect(target("code").node.firstChild!.marks).toEqual([]);
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(source("code")).toBe(codeOpened);
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(source("code")).toBe(codeEdited);
      for (const invalid of [
        "<pre><code>甲</code></pre><pre><code>乙</code></pre>",
        "<pre><code>甲</code><code>乙</code></pre>",
        "<pre><code><script>alert(1)</script></code></pre>",
        '<pre><code><a href="javascript:alert(1)">危险链接</a></code></pre>',
        "<pre><code>甲<br>乙</code></pre>",
        '<pre><code class="html">额外属性</code></pre>',
        "<pre>缺少代码包装</pre>",
        "<p>跨类型</p>",
      ]) {
        const beforeInvalid = view.state.doc;
        expect(applyBlockHtml(view, codec, "code", codeEdited, invalid), invalid).toBe("invalid");
        expect(view.state.doc).toBe(beforeInvalid);
      }

      const saved = docToTree(codec, view.state.doc);
      expect(saved.blocks.slice(1)).toEqual(initial.blocks.slice(1));
      expect(saved.blocks[0]!.attrs).toEqual(initial.blocks[0]!.attrs);
      expect(saved.blocks[0]!.children![0]).toMatchObject({
        id: "heading",
        type: "core/heading",
        attrs: { level: 3, lock: { remove: true }, text: "<strong>新标题</strong>" },
      });
      view.updateState(
        EditorState.create({
          doc: treeToDoc(codec, JSON.parse(JSON.stringify(saved))),
          plugins: [idsPlugin(), history(), blockLocksPlugin()],
        }),
      );
      expect(docToTree(codec, view.state.doc)).toEqual(saved);
      expect(source("paragraph")).toBe(
        edited.replace("<p>", '<p class="has-primary-color has-text-color">'),
      );
      expect(source("heading")).toBe('<h3 class="wp-block-heading"><strong>新标题</strong></h3>');
      expect(source("code")).toBe(codeEdited);
    } finally {
      view.destroy();
    }
  });

  it("图片、按钮和表格源码往返，保留历史地址和元数据，非法草稿不改文档", () => {
    const legacy = {
      url: "/old.png",
      media: 17,
      size: "large",
      width: 120,
      alt: "旧图",
      title: '作者标题 "<&',
      caption: "旧说明",
      pluginKey: { v: 2 },
      lock: { remove: true },
    };
    const tableAttrs = { rows: [{ cells: ["甲", "乙"] }], caption: "原说明", pluginKey: 9 };
    const view = new EditorView(document.createElement("div"), {
      state: EditorState.create({
        doc: treeToDoc(codec, {
          v: 1,
          blocks: [
            { id: "image", type: "core/image", name: "图", attrs: legacy },
            { id: "table", type: "core/table", attrs: tableAttrs },
            {
              id: "bound",
              type: "core/image",
              attrs: { src: "/safe.png" },
              bindings: { src: { source: "core/content", args: { key: "title" } } },
            },
            {
              id: "buttons",
              type: "core/buttons",
              children: [
                {
                  id: "button",
                  type: "core/button",
                  attrs: {
                    text: "作者按钮",
                    url: "/old",
                    target: "named-frame",
                    rel: "opener external",
                    pluginKey: 9,
                  },
                },
                {
                  id: "bound-button",
                  type: "core/button",
                  attrs: { text: "回退按钮", target: "named-frame", rel: "nofollow" },
                  bindings: { target: { source: "core/field", args: { key: "frame" } } },
                },
              ],
            },
          ],
        }),
        plugins: [history(), blockLocksPlugin()],
      }),
    });
    try {
      const source = (id: string) => blockHtmlSource(codec, findById(view.state.doc, id)!.node);
      const saved = () => docToTree(codec, view.state.doc);
      expect(source("bound")).toBeNull();
      expect(source("bound-button")).toBeNull();
      const buttonSaved = () =>
        saved().blocks[3]!.children!.find((block) => block.id === "button")!;
      const authored = source("button")!;
      expect(authored).toContain('target="named-frame" rel="opener external"');
      for (const [target, rel] of [
        ["_self", "nofollow"],
        ["", ""],
        [null, null],
        ["命名框", "external ugc"],
        ["_blank", null],
        ["_blank", ""],
        ["_BLANK", "nofollow NOOPENER"],
      ] as const) {
        const template = document.createElement("template");
        template.innerHTML = source("button")!;
        const anchor = template.content.querySelector("a")!;
        for (const [name, value] of [
          ["target", target],
          ["rel", rel],
        ] as const) {
          if (value === null) anchor.removeAttribute(name);
          else anchor.setAttribute(name, value);
        }
        expect(applyBlockHtml(view, codec, "button", source("button")!, template.innerHTML)).toBe(
          "ok",
        );
        const attrs = buttonSaved().attrs!;
        if (target === null) expect(attrs).not.toHaveProperty("target");
        else expect(attrs.target).toBe(target);
        if (rel === null) expect(attrs).not.toHaveProperty("rel");
        else expect(attrs.rel).toBe(rel);
        expect(attrs.pluginKey).toBe(9);
        const reopened = treeToDoc(codec, saved());
        expect(blockHtmlSource(codec, findById(reopened, "button")!.node)).toBe(source("button"));
      }
      const buttonSource = source("button")!;
      for (const invalid of [
        buttonSource.replace('rel="nofollow NOOPENER"', 'rel="opener"'),
        buttonSource.replace('rel="nofollow NOOPENER"', 'rel="OpEnEr external"'),
        buttonSource.replace('rel="nofollow NOOPENER"', 'rel="noopener NOOPENER"'),
        buttonSource.replace('rel="nofollow NOOPENER"', 'rel="bad/token"'),
        buttonSource.replace('href="/old"', 'href="javascript:alert(1)"'),
        buttonSource.replace("<a ", "<a onclick=bad "),
      ]) {
        const before = view.state.doc;
        expect(applyBlockHtml(view, codec, "button", buttonSource, invalid)).toBe("invalid");
        expect(view.state.doc).toBe(before);
      }
      const withAnchor = buttonSource.replace(
        '<div class="wp-block-button', '<div id="anchor-button" class="wp-block-button',
      );
      expect(applyBlockHtml(view, codec, "button", buttonSource, withAnchor)).toBe("ok");
      expect(buttonSaved().attrs!.anchor).toBe("anchor-button");
      expect(source("button")).toContain('<div class="wp-block-button');
      expect(source("button")).toContain('id="anchor-button"');
      expect(source("button")).not.toMatch(/<a[^>]* id=/);
      for (const invalid of [
        source("button")!.replace('id="anchor-button"', 'id="invalid id"'),
        source("button")!.replace('<a ', '<a id="nested" '),
      ]) expect(applyBlockHtml(view, codec, "button", source("button")!, invalid)).toBe("invalid");
      // HTML 模式复用同一语义元素契约；未重开前链接回退仍在内存。
      for (const type of ["button", "submit", "reset"]) {
        const before = source("button")!;
        const template = document.createElement("template");
        template.innerHTML = before;
        const old = template.content.querySelector("a,button")!;
        const action = document.createElement("button");
        action.className = old.className;
        if (old.hasAttribute("style")) action.setAttribute("style", old.getAttribute("style")!);
        action.type = type as "button" | "submit" | "reset";
        action.title = "作者标题";
        action.innerHTML = old.innerHTML;
        old.replaceWith(action);
        expect(applyBlockHtml(view, codec, "button", before, template.innerHTML)).toBe("ok");
        expect(buttonSaved().attrs).toMatchObject({
          tagName: "button", title: "作者标题", anchor: "anchor-button",
        });
        expect(source("button")).not.toMatch(/<button[^>]* id=/);
        expect(buttonSaved().attrs).not.toHaveProperty("url");
        expect(buttonSaved().attrs).not.toHaveProperty("target");
        expect(buttonSaved().attrs).not.toHaveProperty("rel");
        const reopened = treeToDoc(codec, saved());
        expect(blockHtmlSource(codec, findById(reopened, "button")!.node)).toContain(
          `type="${type}"`,
        );
        expect(source("button")).not.toContain("href=");
        expect(undo(view.state, view.dispatch)).toBe(true);
        expect(source("button")).toBe(before);
      }
      const image = source("image")!;
      expect(image).toContain("/old.png");
      expect(image).toContain('title="作者标题 &quot;<&amp;"');
      const captionOnly = image.replace("旧说明", "改<em>说明</em>");
      expect(applyBlockHtml(view, codec, "image", image, captionOnly)).toBe("ok");
      expect(saved().blocks[0]).toMatchObject({
        id: "image",
        name: "图",
        attrs: { ...legacy, caption: "改<em>说明</em>" },
      });
      expect(saved().blocks[0]!.attrs).not.toHaveProperty("src");
      const figure =
        '<figure><a href="/detail?x=1&amp;y=2" target="_blank" rel="ugc" class="source-link"><img src="/new.png" alt="新图" title="新标题 &quot;<&amp;" width="90" height="60"></a><figcaption>新<strong>说明</strong></figcaption></figure>';
      expect(applyBlockHtml(view, codec, "image", image, figure)).toBe("conflict");
      const imageNow = source("image")!;
      for (const bad of [
        figure.replace("/detail?x=1&amp;y=2", "javascript:alert(1)"),
        figure.replace("/detail?x=1&amp;y=2", ""),
        figure.replace('target="_blank"', 'target="external-frame"'),
        figure.replace('width="90"', 'width="-1"'),
        figure.replace('width="90"', 'width="2147483648"'),
        figure.replace("<img ", "<img onerror=x "),
        figure.replace("</figure>", "<!--备注--></figure>"),
      ]) {
        const before = view.state.doc;
        expect(applyBlockHtml(view, codec, "image", imageNow, bad)).toBe("invalid");
        expect(view.state.doc).toBe(before);
      }
      expect(applyBlockHtml(view, codec, "image", imageNow, figure)).toBe("ok");
      const changed = saved().blocks[0]!;
      expect(changed.attrs).toMatchObject({
        media: 17,
        size: "large",
        src: "/new.png",
        width: 90,
        height: 60,
        alt: "新图",
        title: '新标题 "<&',
        link: "/detail?x=1&y=2",
        linkTarget: "_blank",
        rel: "ugc",
        linkClass: "source-link",
        pluginKey: { v: 2 },
      });
      expect(changed.attrs).not.toHaveProperty("url");
      expect(source("image")).toBe(figure);
      const emptyTitle = figure.replace('title="新标题 &quot;<&amp;"', 'title=""');
      expect(applyBlockHtml(view, codec, "image", figure, emptyTitle)).toBe("ok");
      expect(saved().blocks[0]!.attrs!.title).toBe("");
      const removedTitle = emptyTitle.replace(' title=""', "");
      expect(applyBlockHtml(view, codec, "image", source("image")!, removedTitle)).toBe("ok");
      expect(saved().blocks[0]!.attrs).not.toHaveProperty("title");
      expect(source("image")).toBe(removedTitle);
      const dimensioned = removedTitle.replace('width="90" height="60"', 'style="width:auto;height:77px;aspect-ratio:123/77;object-fit:contain;object-position:25% 75%"');
      expect(applyBlockHtml(view, codec, "image", source("image")!, dimensioned)).toBe("ok");
      expect(saved().blocks[0]!.attrs).toMatchObject({ width: "auto", height: "77px", aspectRatio: "123/77", scale: "contain", focalPoint: { x: .25, y: .75 }, media: 17, size: "large" });
      const dimensionSource = source("image")!;
      const dimensionTree = saved();
      expect(applyBlockHtml(view, codec, "image", dimensionSource, dimensionSource)).toBe("ok");
      expect(saved()).toEqual(dimensionTree);
      for (const [width, height] of [
        ["50%", "77px"], ["20em", "77px"], ["-20px", "77px"], ["-1%", "77px"],
        ["-0", "77px"], ["20PX", "77px"], ["2e2px", "77px"], ["50%", "-1px"],
        ["calc(50% - 10px)", "77px"], ["var(--qa-Image-Width, 240px)", "77px"],
      ]) {
        const authored = dimensionSource.replace("width:auto", `width:${width}`).replace("height:77px", `height:${height}`);
        expect(applyBlockHtml(view, codec, "image", source("image")!, authored), width).toBe("ok");
        expect(saved().blocks[0]!.attrs).toMatchObject({ width, height });
        const roundTrip = source("image")!;
        expect(roundTrip).toContain(`width:${width}`);
        expect(roundTrip).not.toMatch(/ (?:width|height)="/);
        const tree = JSON.parse(JSON.stringify(saved()));
        expect(docToTree(codec, treeToDoc(codec, tree))).toEqual(tree);
        const copied = DOMSerializer.fromSchema(schema).serializeNode(findById(view.state.doc, "image")!.node) as HTMLElement;
        // CSSOM 会丢弃负尺寸并规范化单位；复制 HTML 必须保留安全作者原文。
        const copiedStyles = copied.querySelector("img")!.getAttribute("style")!.split(";")
          .map((declaration) => declaration.trim().replace(/:\s*/, ":"));
        expect(copiedStyles).toContain(`width:${width}`);
        expect(copiedStyles).toContain(`height:${height}`);
        expect(copied.querySelector("img")?.getAttribute("width")).toBeNull();
        // 真正复制为 HTML 后重新解析，全部可复制属性及图注内容均应还原。
        const pasted = document.createElement("div");
        pasted.innerHTML = copied.outerHTML;
        const parsed = DOMParser.fromSchema(schema).parse(pasted).firstChild!;
        expect(parsed.type.name).toBe("core_image");
        expect(parsed.attrs).toEqual(schema.nodes.core_image!.create({
          src: "/new.png", alt: "新图", link: "/detail?x=1&y=2",
          linkTarget: "_blank", rel: "ugc", linkClass: "source-link",
          width, height, aspectRatio: "123/77", scale: "contain", focalPoint: { x: .25, y: .75 },
        }).attrs);
        expect(parsed.content.eq(findById(view.state.doc, "image")!.node.content)).toBe(true);
        expect(applyBlockHtml(view, codec, "image", roundTrip, roundTrip)).toBe("ok");
        expect(saved()).toEqual(tree);
        expect(undo(view.state, view.dispatch)).toBe(true);
        expect(saved()).toEqual(dimensionTree);
      }
      for (const style of ["width:expression(alert(1))", "height:calc(1px + 2)", "object-fit:contain!important", "aspect-ratio:1/0", "object-position:200% 50%", "position:fixed"]) {
        const bad = dimensionSource.replace(/style="[^"]*"/, `style="${style}"`);
        expect(applyBlockHtml(view, codec, "image", dimensionSource, bad)).toBe("invalid");
        expect(saved()).toEqual(dimensionTree);
      }
      const resetDimensions = dimensionSource.replace(/ style="[^"]*"/, "");
      expect(applyBlockHtml(view, codec, "image", dimensionSource, resetDimensions)).toBe("ok");
      for (const name of ["width", "height", "aspectRatio", "scale", "focalPoint"]) expect(saved().blocks[0]!.attrs).not.toHaveProperty(name);
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(saved()).toEqual(dimensionTree);
      const originalTable = source("table")!;
      const edited =
        '<figure><table><thead><tr><th colspan="2">表头</th></tr></thead><tbody><tr><td rowspan="2" data-align="right" class="has-text-align-right">甲<strong>中</strong></td><td>乙</td></tr><tr><td>丙</td></tr></tbody></table><figcaption>新<em>说明</em></figcaption></figure>';
      for (const bad of [
        edited.replace('colspan="2"', 'colspan="3"'),
        edited.replace('rowspan="2"', 'rowspan="5"'),
        edited.replace('data-align="right"', 'data-align="left"'),
        edited.replace("<td>乙</td>", "<td><script>1</script></td>"),
      ]) {
        const before = view.state.doc;
        expect(applyBlockHtml(view, codec, "table", originalTable, bad)).toBe("invalid");
        expect(view.state.doc).toBe(before);
      }
      const beforeTable = view.state.doc;
      expect(applyBlockHtml(view, codec, "table", originalTable, edited)).toBe("ok");
      expect(saved().blocks[1]!.attrs).toMatchObject({
        hasHeader: true,
        caption: "新<em>说明</em>",
        pluginKey: 9,
        rows: [
          { cells: ["表头"], spans: [{ colspan: 2 }] },
          {
            cells: ["甲<strong>中</strong>", "乙"],
            alignments: ["right", null],
            spans: [{ rowspan: 2 }, null],
          },
          { cells: ["丙"] },
        ],
      });
      const afterTable = view.state.doc;
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(view.state.doc.eq(beforeTable)).toBe(true);
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(view.state.doc.eq(afterTable)).toBe(true);
      const tree = saved();
      expect(docToTree(codec, treeToDoc(codec, tree))).toEqual(tree);
    } finally {
      view.destroy();
    }
  });
});

describe("当前区块", () => {
  it("光标在哪个顶层块里就是哪个", () => {
    const target = blockTarget(stateOf(THREE, inHeading))!;
    expect(target.node.type.name).toBe(nodeName("core/heading"));
    expect([target.pos, target.end, target.index, target.depth]).toEqual([3, 6, 1, 1]);
  });

  it("列表里的光标选中实际列表项，显式父选区选中列表，栏里的段落算那个段落", () => {
    const list = stateOf(
      `{"v":1,"blocks":[{"id":"l","type":"core/list","children":[{"id":"i","type":"core/list-item","attrs":{"text":"项"}}]}]}`,
      (doc) => TextSelection.create(doc, 3),
    );
    expect(blockTarget(list)!.node.type.name).toBe(nodeName("core/list-item"));
    expect(blockTarget(list)!.node.attrs.id).toBe("i");
    const parent = list.apply(list.tr.setSelection(NodeSelection.create(list.doc, 0)));
    expect(blockTarget(parent)!.node.type.name).toBe(nodeName("core/list"));
    expect(blockTarget(parent)!.node.attrs.id).toBe("l");
    const columns = stateOf(
      `{"v":1,"blocks":[{"id":"cs","type":"core/columns","children":[{"id":"c1","type":"core/column","children":[{"id":"p","type":"core/paragraph","attrs":{"text":"栏里"}}]}]}]}`,
      (doc) => TextSelection.create(doc, 3),
    );
    const target = blockTarget(columns)!;
    expect(target.node.type.name).toBe(nodeName("core/paragraph"));
    expect(target.depth).toBe(3);
  });

  it("节点选区就是选中的那个", () => {
    const state = stateOf(THREE, (doc) => NodeSelection.create(doc, 6));
    expect(blockTarget(state)!.index).toBe(2);
  });
});

describe("多选范围", () => {
  it("嵌套同级整块复制、创建副本、移动、删除及撤销都保留父容器", () => {
    const initial = stateOf(
      JSON.stringify({
        v: 1,
        blocks: [
          {
            id: "g",
            type: "core/group",
            children: [
              { id: "a", type: "core/paragraph", attrs: { text: "一" } },
              { id: "b", type: "core/paragraph", attrs: { text: "二" } },
              { id: "s", type: "core/separator" },
            ],
          },
          { id: "out", type: "core/paragraph", attrs: { text: "外" } },
        ],
      }),
      (doc) => SiblingSelection.betweenBlocks(doc, 7, 4),
    ).reconfigure({ plugins: [idsPlugin(), history()] });
    const range = blockRange(initial)!;
    expect([range.from, range.to, range.index, range.count]).toEqual([4, 8, 1, 2]);
    expect(range.parent).toBe(initial.doc.firstChild);
    const copied = initial.selection.content();
    expect([copied.openStart, copied.openEnd]).toEqual([0, 0]);
    expect(copied.content.childCount).toBe(2);
    expect(copied.content.child(0).textContent).toBe("二");
    expect(copied.content.child(1).type.name).toBe(nodeName("core/separator"));

    // 每个编辑动作都从同一倒选范围开始，撤销必须恢复方向和完整边界。
    for (const [command, expected] of [
      [
        duplicateBlocks,
        ["core/paragraph", "core/paragraph", "core/separator", "core/paragraph", "core/separator"],
      ],
      [moveBlocks(-1), ["core/paragraph", "core/separator", "core/paragraph"]],
      [removeBlocks, ["core/paragraph"]],
    ] as const) {
      const next = run(command, initial)!;
      const blocks = docToTree(codec, next.doc).blocks;
      expect(blocks.map((block) => block.id)).toEqual(["g", "out"]);
      expect(blocks[0]!.children!.map((block) => block.type)).toEqual(expected);
      expect(next.doc.firstChild!.textContent).toBe(
        command === duplicateBlocks ? "一二二" : command === removeBlocks ? "一" : "二一",
      );
      const childIds = blocks[0]!.children!.map((block) => block.id);
      expect(new Set(childIds).size).toBe(childIds.length);
      expect(blocks[1]).toEqual(docToTree(codec, initial.doc).blocks[1]);
      if (command !== removeBlocks) {
        expect(next.selection).toBeInstanceOf(SiblingSelection);
        expect(next.selection.anchor).toBeGreaterThan(next.selection.head);
        expect(blockRange(next)?.parent.attrs.id).toBe("g");
      }
      const restored = run(undo, next)!;
      expect(restored.doc.eq(initial.doc)).toBe(true);
      expect(restored.selection.eq(initial.selection)).toBe(true);
    }

    // 最后一项是原子节点，单选不能冒充父容器；向上扩展再向下收缩仍选回它。
    const atom = initial.apply(initial.tr.setSelection(NodeSelection.create(initial.doc, 7)));
    expect(blockTarget(atom)?.node.attrs.id).toBe("s");
    expect(blockRange(atom)).toBeNull();
    expect(run(extendBlockSelection(1), atom)).toBeNull();
    const expanded = run(extendBlockSelection(-1), atom)!;
    expect(blockRange(expanded)?.count).toBe(2);
    const shrunk = run(extendBlockSelection(1), expanded)!;
    expect(shrunk.selection).toBeInstanceOf(NodeSelection);
    expect(blockTarget(shrunk)?.node.attrs.id).toBe("s");
  });

  it("跨过三块", () => {
    const range = blockRange(stateOf(THREE, acrossAll))!;
    expect([range.from, range.to, range.count, range.index]).toEqual([0, 9, 3, 0]);
  });

  it("尾巴刚落在下一块开头不算那一块", () => {
    expect(blockRange(stateOf(THREE, (doc) => TextSelection.create(doc, 1, 4)))).toBeNull();
    // 7 是「三」的开头：只到那里不算第三块
    expect(blockRange(stateOf(THREE, (doc) => TextSelection.create(doc, 1, 7)))?.count).toBe(2);
    expect(blockRange(stateOf(THREE, acrossAll))?.count).toBe(3);
  });

  it("一个块里的选区不是多选", () => {
    expect(blockRange(stateOf(THREE, (doc) => TextSelection.create(doc, 4, 5)))).toBeNull();
  });
});

describe("移动", () => {
  it("下移换位置，选区跟着走", () => {
    const next = run(moveBlocks(1), stateOf(THREE, inHeading))!;
    expect(texts(next)).toEqual(["一", "三", "二"]);
    expect(next.selection.$from.parent.textContent).toBe("二");
  });

  it("第一块不能上移", () => {
    expect(
      run(
        moveBlocks(-1),
        stateOf(THREE, (doc) => TextSelection.create(doc, 1)),
      ),
    ).toBeNull();
  });

  it("多选一起移", () => {
    const next = run(
      moveBlocks(1),
      stateOf(THREE, (doc) => TextSelection.create(doc, 1, 5)),
    )!;
    expect(texts(next)).toEqual(["三", "一", "二"]);
  });
});

describe("重复与删除", () => {
  it("重复一份，副本在后面、id 不同、选区移到副本", () => {
    const next = run(duplicateBlocks, stateOf(THREE, inHeading))!;
    const blocks = docToTree(codec, next.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual([
      "core/paragraph",
      "core/heading",
      "core/heading",
      "core/paragraph",
    ]);
    expect(blocks[2]!.id).not.toBe(blocks[1]!.id);
    expect(next.selection.$from.index(0)).toBe(2);
  });

  it("删除当前块，光标落在前一块末尾", () => {
    const next = run(removeBlocks, stateOf(THREE, inHeading))!;
    expect(texts(next)).toEqual(["一", "三"]);
    expect(next.selection.$from.parent.textContent).toBe("一");
  });

  it("删光了补一个空段落", () => {
    const next = run(
      removeBlocks,
      stateOf(
        `{"v":1,"blocks":[{"id":"a","type":"core/paragraph","attrs":{"text":"唯一"}}]}`,
        (doc) => TextSelection.create(doc, 1),
      ),
    )!;
    expect(types(next)).toEqual(["core/paragraph"]);
    expect(next.doc.textContent).toBe("");
  });
});

describe("前后插入与包进", () => {
  it("后面插一个空段落并把光标放进去", () => {
    const next = run(insertParagraph("after"), stateOf(THREE, inHeading))!;
    expect(types(next)).toEqual([
      "core/paragraph",
      "core/heading",
      "core/paragraph",
      "core/paragraph",
    ]);
    expect(next.selection.$from.index(0)).toBe(2);
    expect(next.selection.$from.parent.content.size).toBe(0);
  });

  it("多列里不能插段落", () => {
    const state = stateOf(
      `{"v":1,"blocks":[{"id":"cs","type":"core/columns","children":[{"id":"c1","type":"core/column","children":[{"id":"p","type":"core/paragraph","attrs":{"text":"栏"}}]}]}]}`,
      (doc) => NodeSelection.create(doc, 1),
    );
    expect(run(insertParagraph("after"), state)).toBeNull();
  });

  it("多选包进分组", () => {
    const next = run(wrapBlocks(codec, "core/group"), stateOf(THREE, acrossAll))!;
    const blocks = docToTree(codec, next.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual(["core/group"]);
    expect(blocks[0]!.children!.map((b) => b.type)).toEqual([
      "core/paragraph",
      "core/heading",
      "core/paragraph",
    ]);
  });

  it("解除组原位保留子块和多选历史，父限制与移动/移除锁均不能绕过", () => {
    const host = document.createElement("div");
    document.body.append(host);
    const children = [
      { id: "a", type: "core/paragraph", attrs: { text: "<strong>一</strong>" } },
      { id: "b", type: "core/heading", attrs: { text: "二", level: 3 } },
    ];
    const group = { id: "group", type: "core/group", children };
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1,
        blocks: [group, { id: "tail", type: "core/paragraph", attrs: { text: "尾" } }],
      },
    });
    const { view } = canvas;
    const select = () => {
      const found = findById(view.state.doc, "group")!;
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found.pos)));
    };
    try {
      select();
      const before = canvas.getTree();
      expect(ungroupBlocks(view.state, view.dispatch)).toBe(true);
      const after = canvas.getTree();
      expect(after.blocks).toEqual([...children, before.blocks[1]]);
      expect(view.state.selection).toBeInstanceOf(SiblingSelection);
      expect(view.state.selection.from).toBe(0);
      expect(view.state.selection.to).toBe(
        view.state.doc.child(0).nodeSize + view.state.doc.child(1).nodeSize,
      );
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(before);
      expect(view.state.selection).toBeInstanceOf(NodeSelection);
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(after);
      canvas.setTree(after);
      expect(canvas.getTree()).toEqual(after);
      const locked = [
        { ...group, attrs: { lock: { remove: true } } },
        { ...group, attrs: { templateLock: "all" } },
        {
          ...group,
          children: [
            { ...children[0]!, attrs: { ...children[0]!.attrs, lock: { move: true } } },
            children[1]!,
          ],
        },
        {
          ...group,
          children: [
            { ...children[0]!, attrs: { ...children[0]!.attrs, lock: { remove: true } } },
            children[1]!,
          ],
        },
      ];
      for (const block of locked) {
        canvas.setTree({ v: 1, blocks: [block] });
        select();
        const snapshot = view.state.doc;
        expect(ungroupBlocks(view.state, view.dispatch)).toBe(false);
        expect(view.state.doc).toBe(snapshot);
      }
      canvas.setTree({
        v: 1,
        blocks: [
          {
            id: "parent",
            type: "core/quote",
            attrs: { allowedBlocks: ["core/group"] },
            children: [group],
          },
        ],
      });
      select();
      expect(ungroupBlocks(view.state, view.dispatch)).toBe(false);
      canvas.setTree({ v: 1, blocks: [{ id: "parent", type: "core/group", children: [group] }] });
      select();
      expect(ungroupBlocks(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree().blocks[0]!.children).toEqual(children);
    } finally {
      canvas.destroy();
      host.remove();
    }
  });
});

describe("变换", () => {
  it("图片、视频、封面和媒体与文字的直接变换保留原版支持的内容并可撤销", () => {
    const cover = "core/cover";
    const mediaText = "core/media-text";
    const image = "core/image";
    const video = "core/video";
    const caption = '<strong>滨海</strong> <a href="/route"><em>路线</em></a>';
    const duotone = ["#142338", "#ffe2bf"];
    const media = [
      { id: "photo", type: image, kind: "image", attrs: { src: "/shore.jpg", media: 17, alt: "滨海", duotone } },
      { id: "clip", type: video, kind: "video", attrs: { src: "/shore.mp4", media: 18 } },
    ] as const;
    const body: Block[] = [
      { id: "headline", type: "core/heading", attrs: { text: "沿海步道", level: 3 } },
      { id: "group", type: "core/group", children: [{ id: "description", type: "core/paragraph", attrs: { text: caption } }] },
    ];
    const focalPoint = { x: 0.25, y: 0.75 };
    const textColors = { textColor: "base", customTextColor: "#eeeeee" };
    const customGradient = "linear-gradient(135deg,#32465b 0%,#a07182 100%)";
    const story: Block = {
      id: "story", type: mediaText, children: body,
      attrs: {
        anchor: "story", align: "wide", mediaUrl: "/story.jpg", mediaId: 19, mediaType: "image", mediaAlt: "海岸",
        focalPoint, backgroundColor: "contrast", gradient: "dusk", customGradient, ...textColors,
      },
    };
    const host = document.createElement("div");
    document.body.append(host);
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1, blocks: [
          ...media.map(({ id, type, attrs }) => ({ id, type, attrs: { ...attrs, anchor: id, align: "wide", caption } })),
          story,
          {
            id: "film", type: mediaText,
            attrs: { anchor: "film", mediaType: "video", mediaId: 20, mediaUrl: "/tour.mp4", href: "/route" },
            children: [{ id: "credits", type: "core/paragraph", attrs: { text: caption } }],
          },
          {
            id: "featured", type: cover,
            attrs: { anchor: "featured", useFeaturedImage: true, customOverlayColor: "#334455", dimRatio: 70 },
            children: [{ id: "intro", type: "core/paragraph", attrs: { text: "导览" } }],
          },
          { id: "empty-media", type: mediaText, attrs: { customBackgroundColor: "#334455" } },
          { id: "empty-cover", type: cover },
          { id: "embed", type: cover, attrs: { backgroundType: "embed-video", src: "https://example.com/embed" } },
        ],
      },
    });
    const { view } = canvas;
    const execute = (command: Command) => command(view.state, view.dispatch, view);
    const select = (id: string) => {
      const { doc } = view.state;
      const pos = findById(doc, id)!.pos;
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(doc, pos)));
      return pos;
    };
    const options = () => transformOptions(canvas.codec, blockTarget(view.state)!).map(({ name }) => name);
    const saved = (id: string) => canvas.getTree().blocks.find((block) => block.id === id)!;
    const convert = (id: string, type: string) => {
      const pos = select(id);
      const command = transformBlock(canvas.codec, type);
      expect(options()).toContain(type);
      expect(command(view.state)).toBe(true);
      expect(execute(command)).toBe(true);
      expect(view.state.selection.eq(NodeSelection.create(view.state.doc, pos))).toBe(true);
      const result = saved(id);
      expect(result).toMatchObject({ id, type });
      return result;
    };
    const refuse = (type: string) => {
      const state = view.state;
      const command = transformBlock(canvas.codec, type);
      expect(command(state)).toBe(false);
      expect(execute(command)).toBe(false);
      expect(view.state).toBe(state);
    };

    try {
      // 封面从富图注生成标题段落，媒体与文字从空段落开始。
      for (const { id, type, kind, attrs } of media) {
        const original = saved(id);
        const result = convert(id, cover);
        expect(result.attrs).toMatchObject({ ...attrs, anchor: id, align: "wide", dimRatio: 50 });
        expect(view.state.doc.nodeAt(view.state.selection.from)!.attrs.backgroundType).toBe(kind);
        expect(result.children).toEqual([expect.objectContaining({
          type: "core/paragraph", attrs: { text: caption, align: "center", fontSize: "large" },
        })]);
        expect(execute(undo)).toBe(true);
        expect(saved(id)).toEqual(original);
        const layout = convert(id, mediaText);
        expect(layout.attrs).toMatchObject({ mediaId: attrs.media, mediaUrl: attrs.src, mediaType: kind, anchor: id });
        expect(layout.children).toEqual([{ id: expect.any(String), type: "core/paragraph" }]);
        expect(options()).toEqual([cover, type]);
      }

      const beforeStory = saved(story.id);
      expect(convert(story.id, cover)).toMatchObject({
        attrs: {
          media: 19, src: "/story.jpg", alt: "海岸", anchor: "story", align: "wide", dimRatio: 50, focalPoint,
          overlayColor: "contrast", overlayGradient: "dusk", customOverlayGradient: customGradient, ...textColors,
        },
        children: beforeStory.children,
      });
      expect(options()).toEqual([mediaText, image]);
      refuse("core/group");
      const back = convert(story.id, mediaText);
      expect(back).toMatchObject({
        attrs: {
          mediaId: 19, mediaUrl: "/story.jpg", mediaAlt: "海岸", mediaType: "image", anchor: "story", align: "wide",
          backgroundColor: "contrast", gradient: "dusk", customGradient, ...textColors,
        },
        children: beforeStory.children,
      });
      expect(back.attrs?.focalPoint).toBeUndefined();
      expect(back.attrs?.dimRatio).toBeUndefined();

      const featuredBody = saved("featured").children;
      expect(convert("featured", mediaText)).toMatchObject({
        attrs: { useFeaturedImage: true, customBackgroundColor: "#334455", anchor: "featured" }, children: featuredBody,
      });
      expect(convert("featured", cover)).toMatchObject({
        attrs: { useFeaturedImage: true, customOverlayColor: "#334455", dimRatio: 50, anchor: "featured" }, children: featuredBody,
      });

      // 独立媒体只保存可表达的媒体属性；一次撤销恢复完整来源及选区。
      convert(story.id, cover);
      for (const { id, type, attrs } of [
        { id: story.id, type: image, attrs: { anchor: "story", src: "/story.jpg", media: 19 } },
        { id: "film", type: video, attrs: { anchor: "film", src: "/tour.mp4", media: 20 } },
      ]) {
        const pos = select(id);
        const before = canvas.getTree();
        const result = convert(id, type);
        expect(result.attrs).toMatchObject(attrs);
        expect(result.children).toBeUndefined();
        expect(result.attrs?.caption).toBeUndefined();
        expect(result.attrs?.href).toBeUndefined();
        expect(execute(undo)).toBe(true);
        expect(canvas.getTree()).toEqual(before);
        expect(view.state.selection.eq(NodeSelection.create(view.state.doc, pos))).toBe(true);
        expect(execute(redo)).toBe(true);
        expect(saved(id)).toEqual(result);
      }

      select("empty-media");
      expect(options()).toEqual([cover, image, video]);
      expect(convert("empty-media", video).attrs).toMatchObject({ keepEmptyFrame: true });
      expect(execute(undo)).toBe(true);
      expect(convert("empty-media", cover).attrs).toMatchObject({ customOverlayColor: "#334455" });
      expect(view.state.doc.nodeAt(view.state.selection.from)!.attrs.dimRatio).toBe(100);
      expect(options()).toEqual(["core/group", mediaText]);
      refuse(video);
      select("empty-cover");
      expect(options()).toEqual(["core/group", mediaText, image, video]);
      expect(convert("empty-cover", video).attrs).toMatchObject({ keepEmptyFrame: true });
      select("embed");
      expect(options()).toEqual([]);
      refuse(mediaText);
      const persisted = canvas.getTree();
      canvas.setTree(JSON.parse(JSON.stringify(persisted)));
      expect(canvas.getTree()).toEqual(persisted);

      const restrictions: Block[] = [
        { ...story, bindings: { mediaUrl: { source: "core/field", args: { key: "photo" } } } },
        { ...story, attrs: { ...story.attrs, lock: { remove: true } } },
        { ...story, attrs: { ...story.attrs, templateLock: "contentOnly" } },
        { id: "parent", type: "core/group", attrs: { templateLock: "insert" }, children: [story] },
        { id: "parent", type: "core/quote", attrs: { allowedBlocks: [mediaText] }, children: [story] },
      ];
      for (const block of restrictions) {
        canvas.setTree({ v: 1, blocks: [block] });
        select(story.id);
        if (block.attrs?.allowedBlocks) expect(options()).toEqual([]);
        refuse(cover);
      }
      canvas.setTree({ v: 1, blocks: [story, { id: "next", type: "core/paragraph" }] });
      const { doc } = view.state;
      view.dispatch(view.state.tr.setSelection(SiblingSelection.betweenBlocks(doc, 0, findById(doc, "next")!.pos)));
      refuse(cover);
    } finally {
      canvas.destroy();
      host.remove();
    }
  });

  it("分组与无媒体封面直接往返保留布局、原子树和唯一锚点，内层背景优先", () => {
    const group = "core/group";
    const cover = "core/cover";
    const layout = { type: "grid", columnCount: 2 };
    const customBackgroundColor = "#334455";
    const customGradient = "linear-gradient(135deg,#32465b 0%,#a07182 100%)";
    const host = document.createElement("div");
    document.body.append(host);
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: { v: 1, blocks: [{
        id: "harbor", type: group,
        attrs: { anchor: "harbor-guide", align: "wide", layout, customBackgroundColor, customGradient },
        children: [
          { id: "heading", type: "core/heading", attrs: { text: "港口导览" } },
          { id: "body", type: "core/quote", children: [{
            id: "route", type: "core/paragraph", attrs: { text: '<a href="/route"><strong>步行路线</strong></a>' },
          }] },
        ],
      }] },
    });
    const { view } = canvas;
    const select = (pos: number) =>
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
    const execute = (command: Command) => command(view.state, view.dispatch, view);
    const options = () => transformOptions(canvas.codec, blockTarget(view.state)!).map(({ name }) => name);
    const saved = () => canvas.getTree().blocks[0]!;
    const toCover = transformBlock(canvas.codec, cover);
    const toGroup = transformBlock(canvas.codec, group);

    try {
      select(0);
      const original = saved();
      expect(options()).toContain(cover);
      expect(execute(toCover)).toBe(true);
      expect(view.state.selection.eq(NodeSelection.create(view.state.doc, 0))).toBe(true);
      const converted = saved();
      expect(converted).toMatchObject({
        id: original.id, type: cover,
        attrs: {
          anchor: "harbor-guide", align: "wide", customOverlayColor: customBackgroundColor,
          customOverlayGradient: customGradient,
        },
      });
      expect(blockTarget(view.state)!.node.attrs.dimRatio).toBe(100);
      expect(converted.children).toEqual([{
        id: expect.any(String), type: group, attrs: { align: "wide", layout }, children: original.children,
      }]);
      const innerId = converted.children![0]!.id;
      expect(innerId).not.toBe(original.id);
      expect(host.querySelectorAll("#harbor-guide")).toHaveLength(1);

      expect(options()).toContain(group);
      expect(execute(toGroup)).toBe(true);
      expect(saved()).toEqual(original);
      expect(execute(undo)).toBe(true);
      expect(saved()).toEqual(converted);
      expect(view.state.selection.eq(NodeSelection.create(view.state.doc, 0))).toBe(true);

      select(findById(view.state.doc, innerId)!.pos);
      expect(execute(setBlockAttr("customBackgroundColor", "#dce8e3"))).toBe(true);
      select(0);
      expect(execute(toGroup)).toBe(true);
      expect(saved()).toEqual({ ...original, attrs: {
        anchor: "harbor-guide", align: "wide", layout, customBackgroundColor: "#dce8e3",
      } });

      expect(execute(setBlockAttr("lock", { remove: true }))).toBe(true);
      const locked = view.state;
      expect(execute(toCover)).toBe(false);
      expect(view.state).toBe(locked);
    } finally {
      canvas.destroy();
      host.remove();
    }
  });

  it("布局变换保留正文、外观和选区历史，并遵守结构限制", () => {
    const paragraph = (id: string): Block => ({ id, type: "core/paragraph", attrs: { text: id } });
    const gridLayout = { type: "grid", columnCount: 2 };
    const style = { color: { background: "#e8eef3" }, spacing: { padding: { top: "12px" } } };
    const appearance = { align: "wide", anchor: "layout-anchor", className: "layout", style };
    const dense: Block = {
      id: "dense", type: "core/group", attrs: { ...appearance, layout: gridLayout },
      children: [
        { id: "rich", type: "core/heading", attrs: { text: '<strong>标题</strong> <a href="/details">详情</a>' } },
        paragraph("second"),
        paragraph("third"),
      ],
    };
    const sparse: Block = {
      id: "sparse", type: "core/group",
      attrs: { layout: { type: "grid", columnCount: 3 } }, children: [paragraph("only")],
    };
    const automatic: Block = {
      id: "automatic", type: "core/group",
      attrs: { layout: { type: "grid", minimumColumnWidth: "12rem" } }, children: [paragraph("auto-item")],
    };
    const mediaSamples = [
      {
        id: "photo", widths: ["35%", "65%"], side: 0,
        source: {
          align: "full", style, verticalAlignment: "center", isStackedOnMobile: false,
          mediaType: "image", mediaWidth: 35, mediaUrl: "/photo.png", mediaId: 210,
          mediaAlt: "照片", mediaSizeSlug: "large", href: "/details",
          linkClass: "linked-media", linkTarget: "_blank", linkDestination: "custom", rel: "noopener",
        },
        expected: {
          type: "core/image", attrs: {
            src: "/photo.png", media: 210, alt: "照片", size: "large", link: "/details",
            linkClass: "linked-media", linkTarget: "_blank", linkDestination: "custom", rel: "noopener",
          },
        },
      },
      {
        id: "video", widths: ["39%", "61%"], side: 1,
        source: { mediaType: "video", mediaPosition: "right", mediaWidth: 61, mediaUrl: "/clip.mp4", mediaId: 211 },
        expected: { type: "core/video", attrs: { src: "/clip.mp4", media: 211 } },
      },
      {
        id: "empty", widths: ["45%", "55%"], side: 0, source: { mediaWidth: 45 },
        expected: { type: "core/image" },
      },
      {
        id: "featured", widths: ["40%", "60%"], side: 0, source: { mediaWidth: 40, useFeaturedImage: true },
        expected: { type: "core/image" },
      },
    ];
    const restricted = (source: Block): Block[] => [
      { ...source, id: source.id + "-remove", attrs: { ...source.attrs, lock: { remove: true } } },
      ...[
        { key: "template", type: "core/group", attrs: { templateLock: "insert" } },
        { key: "allowed", type: "core/media-text", attrs: { allowedBlocks: [source.type] } },
      ].map(({ key, type, attrs }) => ({
        id: source.id + "-" + key + "-parent", type, attrs,
        children: [{ ...source, id: source.id + "-" + key }],
      })),
    ];
    const host = document.createElement("div");
    document.body.append(host);
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1, blocks: [
          dense, sparse, automatic,
          ...mediaSamples.map(({ id, source }) => ({
            id, type: "core/media-text", attrs: source,
            children: [
              paragraph(id + "-body"),
              { id: id + "-nested", type: "core/group", children: [paragraph(id + "-child")] },
            ],
          })),
          ...restricted({ id: "blocked-grid", type: "core/group", attrs: { layout: gridLayout } }),
          ...restricted({ id: "blocked-columns", type: "core/columns" }),
        ],
      },
    });
    const { view } = canvas;
    const toColumns = transformBlock(canvas.codec, "core/columns");
    const toGrid = transformColumnsToGrid(canvas.codec);
    const select = (id: string) => {
      const { doc } = view.state;
      const selection = NodeSelection.create(doc, findById(doc, id)!.pos);
      view.dispatch(view.state.tr.setSelection(selection));
    };
    const savedBlock = (id: string) => canvas.getTree().blocks.find((block) => block.id === id)!;
    const execute = (command: Command) => command(view.state, view.dispatch, view);
    const convert = (id: string, command: Command) => {
      select(id);
      const pos = view.state.selection.from;
      expect(execute(command)).toBe(true);
      expect(view.state.selection.eq(NodeSelection.create(view.state.doc, pos))).toBe(true);
      return canvas.getTree().blocks[view.state.doc.resolve(pos).index()]!;
    };
    try {
      const original = canvas.getTree();
      const [first, second, third] = savedBlock("dense").children!;
      const columns = convert("dense", toColumns);
      const afterColumns = canvas.getTree();
      expect(columns).toMatchObject({ id: "dense", type: "core/columns", attrs: appearance });
      expect(columns.attrs).not.toHaveProperty("layout");
      expect(columns.children!.map(({ attrs, children }) => [attrs?.width, children])).toEqual([
        ["50%", [first, third]], ["50%", [second]],
      ]);
      expect(convert("dense", toGrid)).toMatchObject({
        id: "dense", type: "core/group", attrs: { ...appearance, layout: gridLayout },
        children: [{ type: "core/group", attrs: { layout: { type: "constrained" } }, children: [first, third] }, second],
      });
      const afterGrid = canvas.getTree();
      expect(execute(undo)).toBe(true);
      expect(canvas.getTree()).toEqual(afterColumns);
      expect(execute(undo)).toBe(true);
      expect(canvas.getTree()).toEqual(original);
      expect(view.state.selection.eq(NodeSelection.create(view.state.doc, 0))).toBe(true);
      expect(execute(redo)).toBe(true);
      expect(execute(redo)).toBe(true);
      expect(canvas.getTree()).toEqual(afterGrid);
      expect(view.state.selection.eq(NodeSelection.create(view.state.doc, 0))).toBe(true);

      const only = savedBlock("sparse").children![0];
      expect(convert("sparse", toColumns).children!.map(({ attrs, children }) => [attrs?.width, children])).toEqual([
        ["33.33%", [only]], ["33.33%", undefined], ["33.33%", undefined],
      ]);
      expect(convert("sparse", toGrid)).toMatchObject({
        attrs: { layout: { type: "grid", columnCount: 3 } }, children: [only],
      });
      const auto = savedBlock("automatic");
      expect(convert("automatic", toColumns).children).toEqual([
        expect.objectContaining({ type: "core/column", attrs: { width: "100%" }, children: [auto] }),
      ]);

      for (const { id, widths, side, expected } of mediaSamples) {
        const body = savedBlock(id).children!;
        const result = convert(id, toColumns);
        expect(result).toMatchObject({ id, type: "core/columns" });
        const sides = result.children!;
        expect(sides.map(({ attrs }) => attrs?.width)).toEqual(widths);
        expect(sides[1 - side]!.children).toEqual(body);
        const media = sides[side]!.children!;
        expect(media).toHaveLength(1);
        expect(media[0]).toMatchObject(expected);
        if (id === "empty" || id === "featured") {
          expect(media[0]!.attrs?.src || "").toBe("");
          expect(media[0]!.attrs?.media).toBeUndefined();
        }
      }
      select("photo");
      expect(savedBlock("photo").attrs).toMatchObject({ align: "full", style, verticalAlign: "center" });
      expect(blockTarget(view.state)!.node.attrs.isStackedOnMobile).toBe(true);
      expect(execute(setBlockAttr("isStackedOnMobile", false))).toBe(true);
      const photoGrid = convert("photo", toGrid);
      expect(photoGrid.attrs).not.toHaveProperty("verticalAlign");
      expect(photoGrid.attrs).not.toHaveProperty("isStackedOnMobile");

      for (const [id, command] of [["blocked-grid", toColumns], ["blocked-columns", toGrid]] as const) {
        for (const rule of ["remove", "template", "allowed"]) {
          select(id + "-" + rule);
          const state = view.state;
          expect(command(state), id + "-" + rule).toBe(false);
          expect(execute(command)).toBe(false);
          expect(view.state).toBe(state);
        }
      }
      const saved = canvas.getTree();
      canvas.setTree(JSON.parse(JSON.stringify(saved)));
      expect(canvas.getTree()).toEqual(saved);
    } finally {
      canvas.destroy();
      host.remove();
    }
  });

  it("单块可变为详情或一列满宽栏目，容器选项独立于直接变换", () => {
    const state = stateOf(THREE, inHeading);
    const target = blockTarget(state)!;
    const options = containerTransformOptions(codec, target).map((option) => option.name);
    expect(options).toEqual(["core/columns", "core/details"]);
    const direct = transformOptions(codec, target).map((option) => option.name);
    expect(direct.filter((name) => options.includes(name))).toEqual([]);
    const heading = docToTree(codec, state.doc).blocks[1]!;

    const next = run(transformBlock(codec, "core/columns"), state)!;
    const blocks = docToTree(codec, next.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual(["core/paragraph", "core/columns", "core/paragraph"]);
    expect(blocks[1]!.children).toEqual([
      expect.objectContaining({
        type: "core/column",
        attrs: { width: "100%" },
        children: [heading],
      }),
    ]);
    expect(next.selection.eq(NodeSelection.create(next.doc, target.pos))).toBe(true);

    const details = run(transformBlock(codec, "core/details"), state)!;
    expect(types(details)).toEqual(["core/paragraph", "core/details", "core/paragraph"]);
    expect(docToTree(codec, details.doc).blocks[1]!.children).toEqual([heading]);
    expect(details.selection.eq(NodeSelection.create(details.doc, target.pos))).toBe(true);
  });

  it("混合内容的同级多选变为详情或栏目，保留子树、选区历史和保存结果", () => {
    const host = document.createElement("div");
    document.body.append(host);
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1,
        blocks: [{
          id: "parent",
          type: "core/group",
          children: [
            { id: "before", type: "core/paragraph", attrs: { text: "前文" } },
            {
              id: "text",
              type: "core/paragraph",
              attrs: { text: '<strong>重点</strong><a href="/route">路线</a>' },
            },
            { id: "image", type: "core/image", attrs: { src: "/route.png", alt: "路线图" } },
            {
              id: "nested",
              type: "core/group",
              children: [{ id: "heading", type: "core/heading", attrs: { text: "嵌套标题", level: 3 } }],
            },
            { id: "after", type: "core/paragraph", attrs: { text: "后文" } },
          ],
        }],
      },
    });
    const { view } = canvas;
    const before = canvas.getTree();
    const children = before.blocks[0]!.children!;
    const selected = children.slice(1, 4);
    try {
      for (const type of ["core/details", "core/columns"]) {
        const { doc } = view.state;
        const start = findById(doc, "text")!.pos;
        const end = findById(doc, "nested")!.pos;
        const selection = SiblingSelection.betweenBlocks(doc, end, start);
        view.dispatch(view.state.tr.setSelection(selection));
        const command = transformBlock(canvas.codec, type);
        expect(command(view.state, view.dispatch, view)).toBe(true);
        const saved = canvas.getTree();
        const wrapper = saved.blocks[0]!.children![1]!;
        expect(saved.blocks[0]!.children).toEqual([children[0], wrapper, children[4]]);
        expect(wrapper.type).toBe(type);
        expect(view.state.selection.eq(NodeSelection.create(view.state.doc, start))).toBe(true);
        if (type === "core/details") {
          expect(wrapper.children).toEqual(selected);
          const details = DOMSerializer.fromSchema(view.state.schema)
            .serializeNode(view.state.doc.nodeAt(start)!) as HTMLElement;
          expect(details.querySelector("summary")?.textContent).toBe("");
          expect(details.hasAttribute("open")).toBe(false);
        } else {
          expect(wrapper.children).toEqual(selected.map((child) => expect.objectContaining({
            type: "core/column",
            attrs: { width: "33.33%" },
            children: [child],
          })));
        }
        expect(command(view.state, view.dispatch, view)).toBe(false);
        expect(undo(view.state, view.dispatch)).toBe(true);
        expect(canvas.getTree()).toEqual(before);
        expect(view.state.selection.eq(selection)).toBe(true);
        expect(redo(view.state, view.dispatch)).toBe(true);
        expect(canvas.getTree()).toEqual(saved);
        expect(view.state.selection.eq(NodeSelection.create(view.state.doc, start))).toBe(true);
        canvas.setTree(JSON.parse(JSON.stringify(saved)));
        expect(canvas.getTree()).toEqual(saved);
        canvas.setTree(before);
      }
    } finally {
      canvas.destroy();
      host.remove();
    }
  });

  it("栏目最多接受六块，结构变换受移除锁、模板锁和父级白名单约束", () => {
    const blocks = Array.from({ length: 7 }, (_, index) => ({
      id: `p${index}`,
      type: "core/paragraph",
      attrs: { text: `第 ${index + 1} 段` },
    }));
    const state = stateOf(JSON.stringify({ v: 1, blocks }));
    const select = (doc: Node, last: number) =>
      SiblingSelection.betweenBlocks(doc, 0, findById(doc, `p${last}`)!.pos);
    const six = state.apply(state.tr.setSelection(select(state.doc, 5)));
    const columns = transformBlock(codec, "core/columns");
    const next = run(columns, six)!;
    expect(docToTree(codec, next.doc).blocks[0]!.children!.map((column) => [
      column.attrs?.width, column.children?.[0]?.id,
    ])).toEqual(blocks.slice(0, 6).map((block) => ["16.67%", block.id]));
    expect(run(columns, state.apply(state.tr.setSelection(select(state.doc, 6))))).toBeNull();

    const paragraph = blocks[0]!;
    const restricted = [
      { ...paragraph, attrs: { ...paragraph.attrs, lock: { remove: true } } },
      {
        id: "quote",
        type: "core/quote",
        attrs: { allowedBlocks: ["core/paragraph"] },
        children: [paragraph],
      },
      {
        id: "template",
        type: "core/group",
        attrs: { templateLock: "insert" },
        children: [{ ...paragraph, attrs: { ...paragraph.attrs, lock: { remove: false } } }],
      },
    ];
    for (const block of restricted) {
      const selected = stateOf(JSON.stringify({ v: 1, blocks: [block] }), (doc) =>
        NodeSelection.create(doc, findById(doc, paragraph.id)!.pos),
      );
      expect(run(columns, selected)).toBeNull();
      expect(run(transformBlock(codec, "core/details"), selected)).toBeNull();
    }
  });

  it("标题变段落保留文字与 id", () => {
    const next = run(transformBlock(codec, "core/paragraph"), stateOf(THREE, inHeading))!;
    const blocks = docToTree(codec, next.doc).blocks;
    expect(blocks[1]).toMatchObject({ id: "b", type: "core/paragraph", attrs: { text: "二" } });
  });

  it("段落变列表，每段一项；列表变段落，每项一段", () => {
    const list = run(transformBlock(codec, "core/list"), stateOf(THREE, inHeading))!;
    const listBlock = docToTree(codec, list.doc).blocks[1]!;
    expect(listBlock.type).toBe("core/list");
    expect(listBlock.children!.map((c) => c.attrs?.text)).toEqual(["二"]);

    const two = stateOf(
      `{"v":1,"blocks":[{"id":"l","type":"core/list","children":[{"id":"i1","type":"core/list-item","attrs":{"text":"甲"}},{"id":"i2","type":"core/list-item","attrs":{"text":"乙"}}]}]}`,
      (doc) => TextSelection.create(doc, 3),
    );
    expect(blockTarget(two)!.node.attrs.id).toBe("i1");
    const parent = two.apply(two.tr.setSelection(NodeSelection.create(two.doc, 0)));
    const paragraphs = run(transformBlock(codec, "core/paragraph"), parent)!;
    expect(texts(paragraphs)).toEqual(["甲", "乙"]);
    expect(docToTree(codec, paragraphs.doc).blocks[0]!.id).toBe("l");
  });

  it("标题转引用保留标题块，引用转段落保持正文顺序", () => {
    const quote = run(transformBlock(codec, "core/quote"), stateOf(THREE, inHeading))!;
    expect(types(quote)).toEqual(["core/paragraph", "core/quote", "core/paragraph"]);
    expect(docToTree(codec, quote.doc).blocks[1]!.children).toMatchObject([
      { id: "b", type: "core/heading", attrs: { text: "二" } },
    ]);
    const back = run(transformBlock(codec, "core/paragraph"), quote)!;
    expect(texts(back)).toEqual(["一", "二", "三"]);
  });

  it("旧纯文本出处转换时保留字面的标签和实体字符", () => {
    const quote = stateOf(
      `{"v":1,"blocks":[{"id":"q","type":"core/quote","attrs":{"text":"正文","citation":"旧 <literal> &amp; 出处"}}]}`,
      (doc) => NodeSelection.create(doc, 0),
    );
    const pullquote = run(transformBlock(codec, "core/pullquote"), quote)!;
    const attrs = docToTree(codec, pullquote.doc).blocks[0]!.attrs;
    expect(attrs?.citation).toBe("旧 &lt;literal&gt; &amp;amp; 出处");
    const paragraphs = run(transformBlock(codec, "core/paragraph"), quote)!;
    expect(texts(paragraphs)).toEqual(["正文", "旧 &lt;literal&gt; &amp;amp; 出处"]);
    expect(paragraphs.doc.child(1).textContent).toBe("旧 <literal> &amp; 出处");
  });

  it("富文本与代码互转保留换行、字面量和 ID，去掉标记；同类型只改属性", () => {
    const bold = stateOf(
      `{"v":1,"blocks":[{"id":"p","type":"core/paragraph","attrs":{"text":"<strong>粗</strong><br><em>斜</em><br><br>&lt;b&gt;字面量&lt;/b&gt;<br>"}}]}`,
      (doc) => TextSelection.create(doc, 1),
    );
    const code = run(transformBlock(codec, "core/code"), bold)!;
    expect(docToTree(codec, code.doc).blocks[0]).toMatchObject({
      id: "p",
      type: "core/code",
      attrs: { text: "粗\n斜\n\n<b>字面量</b>\n" },
    });
    expect(code.doc.firstChild!.childCount).toBe(1);
    expect(code.doc.firstChild!.firstChild!.marks).toEqual([]);
    expect(code.doc.firstChild!.type.validContent(code.doc.firstChild!.content)).toBe(true);
    const paragraph = run(transformBlock(codec, "core/paragraph"), code)!;
    expect(docToTree(codec, paragraph.doc).blocks[0]).toMatchObject({
      id: "p",
      type: "core/paragraph",
      attrs: { text: "粗<br>斜<br><br>&lt;b&gt;字面量&lt;/b&gt;<br>" },
    });
    const breaks: Node[] = [];
    paragraph.doc.firstChild!.forEach((node) => {
      expect(node.marks).toEqual([]);
      if (node.type.name === "hard_break") breaks.push(node);
    });
    expect(breaks).toHaveLength(4);
    expect(run(transformBlock(codec, "core/code"), paragraph)!.doc.eq(code.doc)).toBe(true);
    const reopened = treeToDoc(codec, docToTree(codec, code.doc));
    expect(reopened.eq(code.doc)).toBe(true);
    const list = run(transformBlock(codec, "core/list"), stateOf(THREE, inHeading))!;
    expect(blockTarget(list)!.node.type.name).toBe(nodeName("core/list-item"));
    const parent = list.apply(
      list.tr.setSelection(NodeSelection.create(list.doc, findById(list.doc, "b")!.pos)),
    );
    const ordered = run(transformBlock(codec, "core/list", { ordered: true }), parent)!;
    expect(docToTree(codec, ordered.doc).blocks[1]!.attrs?.ordered).toBe(true);
  });

  it("媒体可转换为文件；标题可转换到六种文本类型", () => {
    const image = stateOf(
      `{"v":1,"blocks":[{"id":"i","type":"core/image","attrs":{"src":"/a.png"}}]}`,
      (doc) => NodeSelection.create(doc, 0),
    );
    expect(transformOptions(codec, blockTarget(image)!).map(item => item.name)).toEqual([
      "core/file", "core/cover", "core/media-text",
    ]);
    const file = run(transformBlock(codec, "core/file"), image)!;
    expect(docToTree(codec, file.doc).blocks[0]).toMatchObject({ id: "i", type: "core/file", attrs: { href: "/a.png", textLinkHref: "/a.png", fileName: "a.png" } });
    expect(transformOptions(codec, blockTarget(file)!)).toEqual([]);
    expect(
      transformOptions(codec, blockTarget(stateOf(THREE, inHeading))!).map((d) => d.name),
    ).toEqual(["core/paragraph", "core/heading", "core/list", "core/quote", "core/pullquote", "core/code"]);
  });

  it("改属性", () => {
    const next = run(setBlockAttr("align", "center"), stateOf(THREE, inHeading))!;
    expect(docToTree(codec, next.doc).blocks[1]!.attrs?.align).toBe("center");
  });
});

describe("插入新区块", () => {
  const separator = definitions.get("core/separator")!;
  const paragraph = definitions.get("core/paragraph")!;

  it("空段落被替换，原子选中整块", () => {
    const next = run(insertBlock(codec, separator), stateOf(`{"v":1,"blocks":[]}`))!;
    expect(types(next)).toEqual(["core/separator"]);
    expect(next.selection).toBeInstanceOf(NodeSelection);
  });

  it("有字的块后面插入，光标进新块", () => {
    const next = run(insertBlock(codec, paragraph), stateOf(THREE, inHeading))!;
    expect(types(next)).toEqual([
      "core/paragraph",
      "core/heading",
      "core/paragraph",
      "core/paragraph",
    ]);
    expect(next.selection.$from.index(0)).toBe(2);
  });

  it("指定位置插入；多列里放不下段落", () => {
    const at = run(insertBlock(codec, separator, 3), stateOf(THREE, inHeading))!;
    expect(types(at)).toEqual([
      "core/paragraph",
      "core/separator",
      "core/heading",
      "core/paragraph",
    ]);
    const columns = stateOf(
      `{"v":1,"blocks":[{"id":"cs","type":"core/columns","children":[{"id":"c1","type":"core/column","children":[{"id":"p","type":"core/paragraph","attrs":{"text":"栏"}}]}]}]}`,
    );
    // 位置 1：多列里、第一栏前面
    expect(insertionPoint(columns, 1).parent.type.name).toBe(nodeName("core/columns"));
    expect(run(insertBlock(codec, paragraph, 1), columns)).toBeNull();
    expect(run(insertBlock(codec, definitions.get("core/column")!, 1), columns)).not.toBeNull();
  });

  it("多列新建时先保留空壳以选择布局", () => {
    const next = run(
      insertBlock(codec, definitions.get("core/columns")!),
      stateOf(`{"v":1,"blocks":[]}`),
    )!;
    expect(docToTree(codec, next.doc).blocks[0]!.children).toBeUndefined();
    expect(next.selection).toBeInstanceOf(NodeSelection);
  });

  it("按变体插入：只合定义与 supports 里有的属性名，类型不对的忽略", () => {
    const group = definitions.get("core/group")!;
    const next = run(
      insertBlockWith(codec, group, {
        tagName: "section",
        // supports 的隐含属性，节点上有
        backgroundColor: "primary",
        // 定义里没有这个属性名
        bogus: "x",
        // 类型不对（enum 要字符串）
        align: 3,
        // 不许变体改 id
        id: "fake",
      }),
      stateOf(`{"v":1,"blocks":[]}`),
    )!;
    const node = next.doc.child(0);
    expect(node.attrs.tagName).toBe("section");
    expect(node.attrs.backgroundColor).toBe("primary");
    expect(node.attrs.align).toBeNull();
    expect(node.attrs.id).not.toBe("fake");
    expect("bogus" in node.attrs).toBe(false);
  });

  it("按变体插入：容器与表格也合属性，没变体时跟缺省一样", () => {
    const columns = definitions.get("core/columns")!;
    const wide = run(
      insertBlockWith(codec, columns, { align: "wide" }),
      stateOf(`{"v":1,"blocks":[]}`),
    )!;
    expect(wide.doc.child(0).attrs.align).toBe("wide");
    expect(wide.doc.child(0).childCount).toBe(0);
    const table = definitions.get("core/table")!;
    const head = run(
      insertBlockWith(codec, table, { hasHeader: true }),
      stateOf(`{"v":1,"blocks":[]}`),
    )!;
    expect(head.doc.child(0).attrs.hasHeader).toBe(true);
    expect(docToTree(codec, head.doc).blocks[0]?.attrs?.rows).toEqual([]);
    const plain = run(insertBlockWith(codec, table, undefined), stateOf(`{"v":1,"blocks":[]}`))!;
    expect(plain.doc.child(0).attrs.hasHeader).toBe(false);
  });
});

describe("整块多选的扩展", () => {
  it("从节点选区向下扩一块", () => {
    const state = stateOf(THREE, (doc) => NodeSelection.create(doc, 0));
    const next = run(extendBlockSelection(1), state)!;
    expect(blockRange(next)?.count).toBe(2);
    const more = run(extendBlockSelection(1), next)!;
    expect(blockRange(more)?.count).toBe(3);
    expect(run(extendBlockSelection(1), more)).toBeNull();
  });
});

it("同级多选组合为行后原位换堆叠和群组，保存子 ID、绑定和撤销约束", () => {
  let state = stateOf(THREE, acrossAll).reconfigure({
    plugins: [idsPlugin(), history(), blockLocksPlugin()],
  });
  const execute = (command: Command) => {
    const accepted = command(state, (tr) => {
      state = state.apply(tr);
    });
    return accepted;
  };
  expect(execute(wrapBlocks(codec, "core/group", groupLayout(null, "row")!))).toBe(true);
  expect(state.selection).toBeInstanceOf(NodeSelection);
  const group = () => docToTree(codec, state.doc).blocks[0]!;
  const id = group().id;
  expect(group().attrs?.layout).toEqual({ type: "flex", flexWrap: "nowrap" });
  expect(group().children!.map((child) => child.id)).toEqual(["a", "b", "c"]);
  expect(execute(setBlockAttr("className", "custom-group"))).toBe(true);
  expect(
    execute(
      setBlockAttr("layout", {
        ...state.doc.firstChild!.attrs.layout,
        extension: "keep",
        justifyContent: "space-between",
        verticalAlignment: "stretch",
      }),
    ),
  ).toBe(true);
  state = state.apply(closeHistory(state.tr));
  expect(
    execute(setBlockAttr("layout", groupLayout(state.doc.firstChild!.attrs.layout, "stack"))),
  ).toBe(true);
  expect(group()).toMatchObject({
    id,
    attrs: {
      className: "custom-group",
      layout: {
        type: "flex",
        orientation: "vertical",
        justifyContent: "left",
        verticalAlignment: "top",
        extension: "keep",
      },
    },
  });
  expect(execute(undo)).toBe(true);
  expect(group().attrs?.layout).toMatchObject({
    justifyContent: "space-between",
    verticalAlignment: "stretch",
  });
  expect(execute(redo)).toBe(true);
  expect(
    execute(setBlockAttr("layout", groupLayout(state.doc.firstChild!.attrs.layout, "group"))),
  ).toBe(true);
  const saved = docToTree(codec, treeToDoc(codec, docToTree(codec, state.doc))).blocks[0]!;
  expect(saved).toMatchObject({
    id,
    attrs: { className: "custom-group", layout: { type: "constrained", extension: "keep" } },
  });
  expect(saved.children!.map((child) => child.id)).toEqual(["a", "b", "c"]);
  expect(
    execute(setBlockAttr("layout", groupLayout(state.doc.firstChild!.attrs.layout, "grid"))),
  ).toBe(true);
  expect(group().attrs?.layout).toMatchObject({ type: "grid", extension: "keep" });
  expect(
    execute(
      setBlockAttr("layout", {
        ...state.doc.firstChild!.attrs.layout,
        columnCount: 3,
        minimumColumnWidth: "15rem",
        rowCount: 4,
        isManualPlacement: true,
      }),
    ),
  ).toBe(true);
  const gridBeforeReset = state.doc.firstChild!.attrs.layout;
  state = state.apply(closeHistory(state.tr));
  expect(
    execute(
      setBlockAttr("layout", {
        type: "grid",
        rowCount: 4,
        isManualPlacement: true,
        extension: "keep",
      }),
    ),
  ).toBe(true);
  expect(execute(undo)).toBe(true);
  expect(group().attrs?.layout).toEqual(gridBeforeReset);
  expect(group().id).toBe(id);
  expect(group().children!.map((child) => child.id)).toEqual(["a", "b", "c"]);
  expect(
    execute(setBlockAttr("layout", groupLayout(state.doc.firstChild!.attrs.layout, "row"))),
  ).toBe(true);
  expect(group().attrs?.layout).toEqual({
    type: "flex",
    flexWrap: "nowrap",
    extension: "keep",
  });
  const locked = stateOf(
    JSON.stringify({
      v: 1,
      blocks: [
        { id: "locked", type: "core/paragraph", attrs: { text: "锁", lock: { remove: true } } },
        { id: "other", type: "core/paragraph", attrs: { text: "另" } },
      ],
    }),
    (doc) => new SiblingSelection(doc.resolve(0), doc.resolve(doc.content.size)),
  );
  expect(wrapBlocks(codec, "core/group", groupLayout(null, "row")!)(locked)).toBe(false);
});
