import type { BlockTree } from "@netpress/editor-sdk";
import { history, undo } from "prosemirror-history";
import { Slice } from "prosemirror-model";
import { EditorState, TextSelection } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { afterEach, describe, expect, it, vi } from "vitest";
import { blockLocksPlugin } from "../canvas/locks";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { createPastePlugin } from "./index";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));
const clipboardContext = { apiBase: "/test/api/v1", csrf: { header: "X-CSRF", token: "test" } };

const views: EditorView[] = [];

function open(announce?: (text: string) => void, tree?: BlockTree): EditorView {
  const element = document.createElement("div");
  document.body.appendChild(element);
  const view = new EditorView(element, {
    state: EditorState.create({
      doc: treeToDoc(codec, tree),
      plugins: [history(), blockLocksPlugin(), createPastePlugin(codec, announce, clipboardContext)],
    }),
  });
  views.push(view);
  return view;
}

/** 伪造一次粘贴：只给 clipboardData.getData。 */
function paste(view: EditorView, data: Readonly<Record<string, string>>): boolean {
  const event = {
    clipboardData: { getData: (type: string) => data[type] ?? "" },
  } as unknown as ClipboardEvent;
  return view.someProp("handlePaste", (handler) => handler(view, event, Slice.empty)) === true;
}

/** 用 DOM 事件走完整粘贴流程，包括解析、事务和历史。 */
function pasteFromClipboard(view: EditorView, data: Readonly<Record<string, string>>): void {
  const event = new Event("paste", { bubbles: true, cancelable: true });
  Object.defineProperty(event, "clipboardData", {
    value: { getData: (type: string) => data[type] ?? "" },
  });
  view.dom.dispatchEvent(event);
  expect(event.defaultPrevented).toBe(true);
}

afterEach(() => {
  while (views.length > 0) views.pop()!.destroy();
  document.body.innerHTML = "";
  vi.unstubAllGlobals();
});

describe("粘贴插件", () => {
  it("有 text/html 就交给 ProseMirror 解析（清洗过的 HTML）", () => {
    const view = open();
    expect(paste(view, { "text/html": "<p>x</p>", "text/plain": "# 标题" })).toBe(false);
    expect(view.someProp("transformPastedHTML", (f) => f("<p class=MsoNormal>x</p>", view))).toBe(
      "<p>x</p>",
    );
  });

  it("纯文本的 Markdown 变成区块", () => {
    const view = open();
    expect(paste(view, { "text/plain": "# 标题\n\n- 一项\n- 二项" })).toBe(true);
    const blocks = docToTree(codec, view.state.doc).blocks;
    expect(blocks.map((block) => block.type)).toEqual(["core/heading", "core/list"]);
    expect(blocks[0]!.attrs!.text).toBe("标题");
    expect(blocks[1]!.children!.map((item) => item.attrs!.text)).toEqual(["一项", "二项"]);
    expect(view.dom.querySelectorAll("li")).toHaveLength(2);
  });

  it("多段纯文本按段落切开", () => {
    const view = open();
    expect(paste(view, { "text/plain": "第一段\n还是第一段\n\n第二段" })).toBe(true);
    const blocks = docToTree(codec, view.state.doc).blocks;
    expect(blocks.map((block) => block.attrs?.text)).toEqual(["第一段 还是第一段", "第二段"]);
  });

  it("单行纯文本走默认行为", () => {
    const view = open();
    expect(paste(view, { "text/plain": "一句普通的话。" })).toBe(false);
    expect(paste(view, {})).toBe(false);
    expect(paste(view, { "text/plain": "   " })).toBe(false);
    expect(view.state.doc.textContent).toBe("");
  });

  it("走一遍真的 HTML 粘贴：清洗后由 ProseMirror 解析成区块", () => {
    const view = open();
    // jsdom 里没有 ClipboardEvent 构造函数，给 pasteHTML 一个空的事件
    const event = {
      preventDefault: () => {},
      clipboardData: { getData: () => "" },
    } as unknown as ClipboardEvent;
    view.pasteHTML(
      `<div class="post"><p class=MsoNormal style='x'><b>粗</b>字</p>` +
        `<p class=MsoListParagraph style='mso-list:l0 level1 lfo1'><span>·<span>&nbsp;&nbsp;</span></span>一项</p>` +
        `<pre><code class="language-html">\n  &lt;tag&gt; &amp;amp;\n\n</code></pre></div>`,
      event,
    );
    const blocks = docToTree(codec, view.state.doc).blocks;
    expect(blocks.map((block) => block.type)).toEqual(["core/paragraph", "core/list", "core/code"]);
    expect(blocks[2]!.attrs).toEqual({ text: "\n  <tag> &amp;\n\n", language: "html" });
    expect(blocks[0]!.attrs!.text).toBe("<strong>粗</strong>字");
    expect(blocks[1]!.children![0]!.attrs!.text).toBe("一项");
  });

  it("插在选区处，原有内容不丢", () => {
    const view = open();
    view.dispatch(
      view.state.tr.replaceSelection(
        new Slice(treeToDoc(codec, { v: 1, blocks: [] }).content, 0, 0),
      ),
    );
    paste(view, { "text/plain": "# 标题\n\n正文一\n\n正文二" });
    const types = docToTree(codec, view.state.doc).blocks.map((block) => block.type);
    expect(types).toContain("core/heading");
    expect(types.filter((type) => type === "core/paragraph").length).toBeGreaterThanOrEqual(2);
  });

  it("播报粘进来几个区块；行内粘贴与一句话不播", () => {
    const said: string[] = [];
    const view = open((text) => said.push(text));
    paste(view, { "text/plain": "# 标题\n\n- 一项\n- 二项" });
    expect(said).toEqual(["已粘贴 2 个区块"]);

    // 整块粘贴（复制出去的区块粘回来）：切片两头都是闭合的
    const block = treeToDoc(codec, {
      v: 1,
      blocks: [{ id: "x", type: "core/paragraph", attrs: { text: "块" } }],
    }).content;
    view.someProp("transformPasted", (f) => f(new Slice(block, 0, 0), view, false));
    expect(said).toEqual(["已粘贴 2 个区块", "已粘贴 1 个区块"]);

    // 行内粘贴（openStart 不为 0）与单行文字：不播
    view.someProp("transformPasted", (f) => f(new Slice(block, 1, 1), view, false));
    paste(view, { "text/plain": "一句普通的话。" });
    expect(said).toHaveLength(2);
  });

  it("粘一个视频地址播「已插入嵌入」", () => {
    const said: string[] = [];
    const view = open((text) => said.push(text));
    expect(paste(view, { "text/plain": "https://www.youtube.com/watch?v=dQw4w9WgXcQ" })).toBe(true);
    expect(said).toEqual(["已插入嵌入"]);
  });

  it("在原生粘贴中更新所选粗体文字的链接，保留文字、选区和相邻链接，并可撤销", () => {
    const old = "https://example.test/old";
    const url = "https://example.test/article";
    const view = open(undefined, {
      v: 1,
      blocks: [
        {
          id: "text",
          type: "core/paragraph",
          attrs: { text: `Before <strong><a href="${old}">chosen</a></strong> after` },
        },
      ],
    });
    const { doc } = view.state;
    const selection = TextSelection.create(doc, 1 + "Before ch".length, 1 + "Before chosen".length);
    view.dispatch(view.state.tr.setSelection(selection));

    pasteFromClipboard(view, { "text/plain": url });

    expect(view.state.doc.textContent).toBe(doc.textContent);
    expect(view.state.selection.eq(selection)).toBe(true);
    const bold = Array.from(view.dom.querySelectorAll("strong"), (node) => node.textContent);
    const links = Array.from(view.dom.querySelectorAll("a"), (node) => [node.textContent, node.getAttribute("href")]);
    expect(bold.join("")).toBe("chosen");
    expect(links).toEqual([
      ["ch", old],
      ["osen", url],
    ]);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.eq(doc)).toBe(true);
    expect(view.state.selection.eq(selection)).toBe(true);
  });

  it("在空段落粘贴多段 HTML 时，只将独占段落的网址转换为嵌入", () => {
    const url = "https://example.test/article";
    const namedUrl = "https://example.test/next";
    const view = open();
    const { doc } = view.state;

    pasteFromClipboard(view, {
      "text/plain": `开头\n${url}\n结尾链接`,
      "text/html": `<p><strong>开头</strong></p><p>${url}</p><p><a href="${namedUrl}">结尾链接</a></p>`,
    });

    expect(docToTree(codec, view.state.doc).blocks).toMatchObject([
      { type: "core/paragraph", attrs: { text: "<strong>开头</strong>" } },
      { type: "core/embed", attrs: { url } },
      { type: "core/paragraph" },
    ]);
    expect(view.dom.querySelector(`a[href="${namedUrl}"]`)?.textContent).toBe("结尾链接");
    expect(view.state.selection.$from.parent.textContent).toBe("结尾链接");
    expect(view.state.selection.$from.parentOffset).toBe("结尾链接".length);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.eq(doc)).toBe(true);
  });

  it("在有文字的段落中粘贴已知视频地址时插入行内链接", () => {
    const url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
    const view = open(undefined, {
      v: 1,
      blocks: [{ id: "text", type: "core/paragraph", attrs: { text: "视频：" } }],
    });
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1 + "视频：".length)));

    pasteFromClipboard(view, { "text/plain": url });

    expect(view.state.doc.childCount).toBe(1);
    expect(view.state.doc.textContent).toBe(`视频：${url}`);
    const link = view.dom.querySelector("p a");
    expect(link?.textContent).toBe(url);
    expect(link?.getAttribute("href")).toBe(url);
  });

  it("粘贴独占段落的网址时保留禁止移除的空段落", () => {
    const view = open(undefined, {
      v: 1,
      blocks: [{ id: "locked", type: "core/paragraph", attrs: { lock: { remove: true } } }],
    });
    const { doc, selection } = view.state;

    pasteFromClipboard(view, { "text/plain": "https://example.test/article" });

    expect(view.state.doc.eq(doc)).toBe(true);
    expect(view.state.selection.eq(selection)).toBe(true);
    expect(undo(view.state)).toBe(false);
  });

  it("用 HTML 通道转换 WordPress 区块，首段并入部分选区、原尾文另起段落，一次撤销", async () => {
    const markup = "<!-- wp:paragraph --><p><strong>复制首段</strong></p><!-- /wp:paragraph -->" +
      '<!-- wp:heading {"level":3} --><h3>复制标题</h3><!-- /wp:heading -->';
    const incoming: BlockTree = {
      v: 1,
      blocks: [
        { id: "copied-paragraph", type: "core/paragraph", attrs: { text: "<strong>复制首段</strong>" } },
        { id: "copied-heading", type: "core/heading", attrs: { text: "复制标题", level: 3 } },
      ],
    };
    const fetcher = vi.fn<typeof fetch>().mockResolvedValueOnce(Response.json(incoming));
    vi.stubGlobal("fetch", fetcher);
    const view = open(undefined, {
      v: 1,
      blocks: [
        { id: "target", type: "core/paragraph", attrs: { text: "前文待替换尾文" } },
        { id: "next", type: "core/paragraph", attrs: { text: "后续段落" } },
      ],
    });
    const { doc } = view.state;
    const selection = TextSelection.create(doc, 1 + "前文".length, 1 + "前文待替换".length);
    view.dispatch(view.state.tr.setSelection(selection));
    view.focus();

    pasteFromClipboard(view, {
      "text/html": markup,
      "text/plain": "<!-- wp:paragraph --><p>纯文本通道</p><!-- /wp:paragraph -->",
    });

    expect(fetcher).toHaveBeenCalledExactlyOnceWith("/test/api/v1/blocks/clipboard", expect.objectContaining({
      method: "POST",
      headers: expect.objectContaining({ "X-CSRF": "test", "Content-Type": "application/json" }),
      body: JSON.stringify({ markup }),
    }));
    expect(view.state.doc).toBe(doc);
    await vi.waitFor(() => expect(view.state.doc.childCount).toBe(4));
    expect(docToTree(codec, view.state.doc).blocks).toMatchObject([
      { id: "target", type: "core/paragraph", attrs: { text: "前文<strong>复制首段</strong>" } },
      { type: "core/heading", attrs: { text: "复制标题", level: 3 } },
      { type: "core/paragraph", attrs: { text: "尾文" } },
      { id: "next", type: "core/paragraph", attrs: { text: "后续段落" } },
    ]);
    expect(view.state.selection.$from.parent.textContent).toBe("复制标题");
    expect(view.state.selection.$from.parentOffset).toBe("复制标题".length);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.eq(doc)).toBe(true);
    expect(view.state.selection.eq(selection)).toBe(true);
    expect(undo(view.state)).toBe(false);
  });

  it.each([
    ["选区", (state: EditorState) => state.tr.setSelection(TextSelection.create(state.doc, 2))],
    ["正文", (state: EditorState) => state.tr.insertText("改", 3)],
  ] as const)("%s改变后拒绝迟到的 WordPress 粘贴响应", async (_target, change) => {
    let respond!: (response: Response) => void;
    const request = new Promise<Response>((resolve) => { respond = resolve; });
    const fetcher = vi.fn<typeof fetch>().mockReturnValueOnce(request);
    vi.stubGlobal("fetch", fetcher);
    const view = open(undefined, {
      v: 1,
      blocks: [{ id: "target", type: "core/paragraph", attrs: { text: "原文" } }],
    });
    view.focus();

    pasteFromClipboard(view, { "text/plain": "<!-- wp:paragraph --><p>迟到</p><!-- /wp:paragraph -->" });

    expect(fetcher).toHaveBeenCalledOnce();
    const signal = fetcher.mock.calls[0]?.[1]?.signal;
    expect(signal?.aborted).toBe(false);
    view.dispatch(change(view.state));
    const { doc, selection } = view.state;
    expect(signal?.aborted).toBe(true);

    // 模拟仍然返回成功的请求，让迟到的 JSON 走完异步处理。
    const response = new Response();
    const json = vi.spyOn(response, "json").mockResolvedValue({
      v: 1,
      blocks: [{ id: "late", type: "core/paragraph", attrs: { text: "迟到" } }],
    } satisfies BlockTree);
    respond(response);
    await new Promise<void>((resolve) => setTimeout(resolve, 0));

    expect(json).toHaveBeenCalledOnce();
    expect(view.state.doc).toBe(doc);
    expect(view.state.selection.eq(selection)).toBe(true);
  });

  it("按钮标签粘贴富文本时去掉嵌套链接，保留粗体和原按钮地址", () => {
    const url = "https://example.test/button";
    const view = open(undefined, {
      v: 1,
      blocks: [{
        id: "buttons", type: "core/buttons",
        children: [{ id: "button", type: "core/button", attrs: { text: "旧标签", url } }],
      }],
    });
    const { doc, selection: { $from } } = view.state;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(doc, $from.start(), $from.end())));

    pasteFromClipboard(view, {
      "text/html": '<a href="https://example.test/copied"><strong>新标签</strong></a>',
      "text/plain": "新标签",
    });

    expect(docToTree(codec, view.state.doc).blocks[0]?.children).toMatchObject([
      { id: "button", type: "core/button", attrs: { text: "<strong>新标签</strong>", url } },
    ]);
    expect(view.dom.querySelector("[data-url] strong")?.textContent).toBe("新标签");
    expect(view.dom.querySelector("[data-url] a")).toBeNull();
  });
});

it.each([
  ["core/markdown", "source"],
  ["core/code", "text"],
])("%s 连续粘贴文本、富文本、JSON 和 URL，保持单块和字面内容", (type, attribute) => {
  const said: string[] = [];
  const view = open((text) => said.push(text), {
    v: 1,
    blocks: [{ id: "source", type }],
  });
  const texts = [
    "# 标题\n\n- 一项\n  ",
    "&amp; <tag>\n",
    JSON.stringify({ v: 1, blocks: [{ type: "core/paragraph", attrs: { text: "树" } }] }),
    "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
    "\n\n  \t",
  ];
  for (const text of texts) {
    expect(paste(view, { "text/plain": text, "text/html": "<p><strong>富文本</strong></p>" })).toBe(
      true,
    );
  }
  expect(view.state.doc.childCount).toBe(1);
  expect(view.state.doc.firstChild!.textContent).toBe(texts.join(""));
  expect(docToTree(codec, view.state.doc).blocks[0]!.attrs![attribute]).toBe(texts.join(""));
  expect(said).toEqual([]);
  // 原生事件入口应在 HTML 解析与 JSON 区块识别之前消费源码。
  const event = new Event("paste", { bubbles: true, cancelable: true });
  Object.defineProperty(event, "clipboardData", {
    value: {
      getData: (type: string) => (type === "text/plain" ? "\n原生 <tag> &amp;" : "<b>原生</b>"),
    },
  });
  view.dom.dispatchEvent(event);
  expect(event.defaultPrevented).toBe(true);
  expect(view.state.doc.firstChild!.textContent).toBe(texts.join("") + "\n原生 <tag> &amp;");
  const restored = treeToDoc(codec, docToTree(codec, view.state.doc));
  expect(restored.firstChild!.textContent).toBe(view.state.doc.firstChild!.textContent);
});
