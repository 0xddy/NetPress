import type { Block } from "@netpress/editor-sdk";
import { history, redo, undo } from "prosemirror-history";
import { Slice } from "prosemirror-model";
import { AllSelection, EditorState, NodeSelection, TextSelection } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { afterEach, expect, it, vi } from "vitest";
import { createCanvas, idsPlugin } from "../canvas/create";
import { findById } from "../serialize/ids";
import { blockLocksPlugin } from "../canvas/locks";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { parseBlockClipboard } from "../serialize/clipboard";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { copyBlocks as copyMenuBlocks } from "../toolbar/clipboard";
import { createPastePlugin } from "./index";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));
const views: EditorView[] = [];

function open(blocks: readonly Block[], announce = (_text: string) => {}): EditorView {
  const element = document.createElement("div");
  document.body.append(element);
  const view = new EditorView(element, {
    state: EditorState.create({
      doc: treeToDoc(codec, { v: 1, blocks }),
      plugins: [history(), idsPlugin(), blockLocksPlugin(), createPastePlugin(codec, announce)],
    }),
  });
  views.push(view);
  return view;
}

/** jsdom 没有 ClipboardEvent，补齐原生处理器使用的剪贴板接口。 */
function clipboardEvent(type: string, data: Record<string, string> = {}): ClipboardEvent {
  const event = new Event(type, { bubbles: true, cancelable: true });
  Object.defineProperty(event, "clipboardData", {
    value: {
      files: [],
      getData: (format: string) => data[format] ?? "",
      setData: (format: string, value: string) => (data[format] = value),
      clearData: () => Object.keys(data).forEach((format) => delete data[format]),
    },
  });
  return event as ClipboardEvent;
}

function paste(view: EditorView, data: Record<string, string>): void {
  const event = clipboardEvent("paste", data);
  view.dom.dispatchEvent(event);
  expect(event.defaultPrevented).toBe(true);
}

function selectAll(view: EditorView): void {
  view.dispatch(view.state.tr.setSelection(new AllSelection(view.state.doc)));
}

function blocksOf(view: EditorView): readonly Block[] {
  return docToTree(codec, view.state.doc).blocks;
}

/** 只忽略区块身份，属性对象内部的同名字段仍须完整保留。 */
function withoutIds(blocks: readonly Block[]): unknown[] {
  return blocks.map(({ id: _id, children, ...rest }) =>
    children ? { ...rest, children: withoutIds(children) } : rest,
  );
}

function idsOf(blocks: readonly Block[]): string[] {
  return blocks.flatMap((block) => [block.id, ...idsOf(block.children ?? [])]);
}

afterEach(() => {
  for (const view of views.splice(0)) view.destroy();
  document.body.replaceChildren();
  vi.unstubAllGlobals();
});

it("受限引用的 JSON、HTML 和 Markdown 块粘贴原子拒绝，行内文字仍可编辑且未知类型按原名准入", () => {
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
          attrs: { allowedBlocks: ["core/paragraph"] },
          children: [
            { id: "old-heading", type: "core/heading", attrs: { text: "保留标题" } },
            { id: "edit", type: "core/paragraph", attrs: { text: "原文" } },
          ],
        },
      ],
    },
  });
  const { view } = canvas;
  views.push(view);
  const cursor = (id: string) =>
    view.dispatch(
      view.state.tr.setSelection(
        TextSelection.create(view.state.doc, findById(view.state.doc, id)!.pos + 1),
      ),
    );
  cursor("edit");
  for (const data of [
    {
      "text/plain": JSON.stringify({
        v: 1,
        blocks: [
          { type: "core/paragraph", attrs: { text: "可用" } },
          { type: "core/heading", attrs: { text: "禁用" } },
        ],
      }),
    },
    { "text/html": "<p>前</p><h2>禁用</h2><p>后</p>" },
    { "text/plain": "# 禁用标题\n\n普通段落" },
  ]) {
    const before = view.state.doc;
    paste(view, data);
    expect(view.state.doc).toBe(before);
  }
  cursor("old-heading");
  paste(view, { "text/html": "<em>行内</em>" });
  expect(
    findById(view.state.doc, "old-heading")!.node.firstChild!.marks.map((mark) => mark.type.name),
  ).toContain("em");
  cursor("edit");
  paste(view, { "text/plain": "https://www.youtube.com/watch?v=aqz-KE-bpKQ" });
  expect(findById(view.state.doc, "edit")!.node.textContent).toContain("https://www.youtube.com/");
  expect(canvas.getTree().blocks[0]!.children!.map((block) => block.type)).toEqual([
    "core/heading",
    "core/paragraph",
  ]);
  view.dispatch(view.state.tr.setNodeAttribute(0, "allowedBlocks", ["future/widget"]));
  view.dispatch(
    view.state.tr.setSelection(
      NodeSelection.create(view.state.doc, findById(view.state.doc, "edit")!.pos),
    ),
  );
  paste(view, {
    "text/plain": '{"v":1,"blocks":[{"type":"future/widget","attrs":{"payload":"原样"}}]}',
  });
  expect(
    canvas
      .getTree()
      .blocks[0]!.children!.some(
        (block) => block.type === "future/widget" && block.attrs!.payload === "原样",
      ),
  ).toBe(true);
  view.dispatch(view.state.tr.setNodeAttribute(0, "allowedBlocks", ["future/a-b"]));
  const quote = view.state.doc.firstChild!;
  view.dispatch(
    view.state.tr.setSelection(
      NodeSelection.create(view.state.doc, quote.nodeSize - 1 - quote.lastChild!.nodeSize),
    ),
  );
  const beforeAlias = view.state.doc;
  paste(view, {
    "text/plain":
      '{"v":1,"blocks":[{"type":"future/a_b","attrs":{"payload":"不能冒用另一个原名"}}]}',
  });
  expect(view.state.doc).toBe(beforeAlias);
});

it("完整区块原生复制、剪切和菜单复制共用序列化，跨页面保留数据并遵守历史、锁和旧粘贴路径", async () => {
  const original: readonly Block[] = [
    {
      id: "source-group",
      type: "core/group",
      name: "命名容器",
      visibility: { viewport: { mobile: false, desktop: true } },
      attrs: { templateLock: "insert", extension: { id: "属性里的身份", values: [1, 2] } },
      children: [
        {
          id: "source-paragraph",
          type: "core/paragraph",
          name: "受保护正文",
          visibility: false,
          v: 2,
          attrs: {
            text: "<strong>正文</strong>与链接",
            lock: { move: true, remove: true },
            align: "center",
            textColor: "#123456",
            extension: { nested: ["原样保留"] },
          },
          bindings: { text: { source: "core/site", args: { key: "name" } } },
          ignoredHookedBlocks: ["extension/hook"],
        },
        {
          id: "source-inner",
          type: "core/group",
          children: [
            {
              id: "source-unknown",
              type: "extension/unavailable",
              name: "缺失插件区块",
              visibility: false,
              v: 7,
              attrs: { lock: { remove: true }, payload: { html: "<b>原始数据</b>" } },
              bindings: { payload: { source: "extension/data", args: { key: "card" } } },
            },
          ],
        },
      ],
    },
    { id: "source-heading", type: "core/heading", attrs: { text: "后续标题", level: 3 } },
  ];
  const source = open(original);
  selectAll(source);
  const serialized = source.serializeForClipboard(source.state.selection.content());
  expect(JSON.parse(serialized.text)).toEqual({ v: 1, blocks: original });
  const copied: Record<string, string> = {};
  source.dom.dispatchEvent(clipboardEvent("copy", copied));
  expect(copied).toEqual({ "text/plain": serialized.text, "text/html": serialized.dom.innerHTML });

  // 菜单在只有纯文本权限时也写出同一棵树，复制样式可直接使用统一解析器。
  const writeText = vi.fn<(text: string) => Promise<void>>().mockResolvedValue(undefined);
  vi.stubGlobal("ClipboardItem", undefined);
  vi.stubGlobal("navigator", { clipboard: { writeText } });
  expect(
    await copyMenuBlocks(source, {
      from: 0,
      to: source.state.doc.content.size,
      parent: source.state.doc,
      count: 2,
      index: 0,
    }),
  ).toBe(true);
  expect(writeText).toHaveBeenCalledExactlyOnceWith(serialized.text);
  expect(parseBlockClipboard(writeText.mock.calls[0]![0])).toEqual({ v: 1, blocks: original });

  // 目标页没有原站 ID，仍必须为所有层级生成新身份，HTML 与树冲突时以树为准。
  const targetStart: Block[] = [{ id: "target-start", type: "core/paragraph" }];
  const said: string[] = [];
  const target = open(targetStart, (text) => said.push(text));
  paste(target, { ...copied, "text/html": "<p>错误的 HTML 正文</p>" });
  const pasted = blocksOf(target);
  expect(withoutIds(pasted)).toEqual(withoutIds(original));
  expect(idsOf(pasted).every((id) => /^[0-9a-hjkmnp-tv-z]{8}$/.test(id))).toBe(true);
  expect(idsOf(pasted).some((id) => idsOf(original).includes(id))).toBe(false);
  expect(new Set(idsOf(pasted)).size).toBe(idsOf(pasted).length);
  expect(said).toEqual(["已粘贴 2 个区块"]);
  expect(blocksOf(source)).toEqual(original);

  // 新副本带有锁，整次粘贴依然只占一步历史，重做沿用这次生成的身份。
  expect(undo(target.state, target.dispatch)).toBe(true);
  expect(blocksOf(target)).toEqual(targetStart);
  expect(undo(target.state, target.dispatch)).toBe(false);
  expect(redo(target.state, target.dispatch)).toBe(true);
  expect(blocksOf(target)).toEqual(pasted);
  selectAll(target);
  expect(target.serializeForClipboard(target.state.selection.content()).text).toBe(
    JSON.stringify({ v: 1, blocks: pasted }),
  );
  const textOnly = open(targetStart);
  paste(textOnly, { "text/plain": serialized.text });
  expect(withoutIds(blocksOf(textOnly))).toEqual(withoutIds(original));
  expect(idsOf(blocksOf(textOnly)).some((id) => idsOf(pasted).includes(id))).toBe(false);
  const handled = open(targetStart);
  expect(
    handled.someProp("handlePaste", (handler) =>
      handler(handled, clipboardEvent("paste", copied), Slice.empty),
    ),
  ).toBe(true);
  expect(withoutIds(blocksOf(handled))).toEqual(withoutIds(original));

  // 未知块的内部原始子树也分配新 ID，不依赖画布实体节点的补 ID 插件。
  const opaque: Block[] = [
    {
      id: "opaque-root",
      type: "extension/container",
      children: [
        {
          id: "opaque-child",
          type: "extension/child",
          children: [{ id: "opaque-grandchild", type: "core/paragraph", attrs: { text: "深层" } }],
        },
      ],
    },
  ];
  const opaqueTarget = open(targetStart);
  paste(opaqueTarget, { "text/plain": JSON.stringify({ v: 1, blocks: opaque }) });
  expect(withoutIds(blocksOf(opaqueTarget))).toEqual(withoutIds(opaque));
  const opaqueIds = idsOf(blocksOf(opaqueTarget));
  expect(opaqueIds).toHaveLength(3);
  expect(opaqueIds.every((id) => /^[0-9a-hjkmnp-tv-z]{8}$/.test(id))).toBe(true);
  expect(opaqueIds.some((id) => idsOf(opaque).includes(id))).toBe(false);
  expect(new Set(opaqueIds).size).toBe(3);

  // 原生剪切和复制使用同一序列化；容器整体剪切允许，内部子块锁仍随数据保存。
  const cut: Record<string, string> = {};
  source.dom.dispatchEvent(clipboardEvent("cut", cut));
  expect(cut["text/plain"]).toBe(serialized.text);
  expect(source.state.doc.textContent).toBe("");
  expect(undo(source.state, source.dispatch)).toBe(true);
  expect(blocksOf(source)).toEqual(original);
  const cutTarget = open(targetStart);
  paste(cutTarget, cut);
  expect(withoutIds(blocksOf(cutTarget))).toEqual(withoutIds(original));

  // 锁定区块的替换和剪切继续由 filterTransaction 阻止，模板锁禁止加入子块。
  const locked = open([original[0]!.children![0]!]);
  locked.dispatch(locked.state.tr.setSelection(NodeSelection.create(locked.state.doc, 0)));
  const lockedBefore = blocksOf(locked);
  paste(locked, copied);
  expect(blocksOf(locked)).toEqual(lockedBefore);
  const lockedCut: Record<string, string> = {};
  locked.dom.dispatchEvent(clipboardEvent("cut", lockedCut));
  expect(parseBlockClipboard(lockedCut["text/plain"]!)!.blocks).toEqual(lockedBefore);
  expect(blocksOf(locked)).toEqual(lockedBefore);
  expect(undo(locked.state, locked.dispatch)).toBe(false);
  const container = open([original[0]!]);
  container.dispatch(container.state.tr.setSelection(TextSelection.create(container.state.doc, 3)));
  paste(container, copied);
  expect(blocksOf(container)).toEqual([original[0]!]);

  // 空树被消费，不生成空段落、不改变当前选区，也不播报。
  const emptySaid: string[] = [];
  const empty = open(original, (text) => emptySaid.push(text));
  selectAll(empty);
  const emptyBefore = empty.state;
  paste(empty, { "text/plain": '{"v":1,"blocks":[]}' });
  paste(empty, { "text/plain": '{"v":1,"blocks":[]}', "text/html": "<p>占位</p>" });
  paste(empty, { "text/plain": '{"v":1,"blocks":[]}', "text/html": "<hr>" });
  expect(empty.state).toBe(emptyBefore);
  expect(emptySaid).toEqual([]);

  // 闭合的 HTML 原子切片也只按 JSON 树播报一次。
  const atomSaid: string[] = [];
  const atomTarget = open(targetStart, (text) => atomSaid.push(text));
  paste(atomTarget, { ...copied, "text/html": "<hr>" });
  expect(atomSaid).toEqual(["已粘贴 2 个区块"]);

  // 行内选区仍输出普通文字，HTML 保留行内标记，纯文本按光标插入。
  const inline = open([
    { id: "inline", type: "core/paragraph", attrs: { text: "<strong>行内</strong>文字" } },
  ]);
  inline.dispatch(inline.state.tr.setSelection(TextSelection.create(inline.state.doc, 1, 3)));
  const inlineData: Record<string, string> = {};
  inline.dom.dispatchEvent(clipboardEvent("copy", inlineData));
  expect(inlineData["text/plain"]).toBe("行内");
  expect(parseBlockClipboard(inlineData["text/plain"]!)).toBeNull();
  const inlineSaid: string[] = [];
  const inlineTarget = open(targetStart, (text) => inlineSaid.push(text));
  paste(inlineTarget, inlineData);
  expect(blocksOf(inlineTarget)[0]!.attrs?.text).toBe("<strong>行内</strong>");
  paste(inlineTarget, { "text/plain": "追加" });
  expect(inlineTarget.state.doc.textContent).toBe("行内追加");
  expect(inlineSaid).toEqual([]);

  // 普通 JSON 和不合法的区块树继续交给默认文本路径，带 HTML 时沿用清洗解析。
  const legacy = open(targetStart);
  for (const text of [
    '{"answer":42}',
    '{"v":2,"blocks":[]}',
    '{"v":1,"blocks":[{"type":7}]}',
    '{"v":1,"blocks":[{"type":"core/group","children":[null]}]}',
  ]) {
    expect(
      legacy.someProp("handlePaste", (handler) =>
        handler(legacy, clipboardEvent("paste", { "text/plain": text }), Slice.empty),
      ),
    ).not.toBe(true);
    selectAll(legacy);
    paste(legacy, { "text/plain": text });
    expect(legacy.state.doc.textContent).toBe(text);
  }
  selectAll(legacy);
  paste(legacy, {
    "text/plain": '{"answer":42}',
    "text/html":
      '<p class="MsoNormal" style="color:red"><b>清洗正文</b></p><script>坏脚本</script>',
  });
  expect(withoutIds(blocksOf(legacy))).toEqual([
    { type: "core/paragraph", attrs: { text: "<strong>清洗正文</strong>" } },
  ]);
  selectAll(legacy);
  paste(legacy, { "text/plain": "# 标题\n\n正文" });
  expect(blocksOf(legacy).map((block) => block.type)).toEqual(["core/heading", "core/paragraph"]);
  selectAll(legacy);
  paste(legacy, { "text/plain": "https://www.youtube.com/watch?v=dQw4w9WgXcQ" });
  expect(blocksOf(legacy).some((block) => block.type === "core/embed")).toBe(true);
});
