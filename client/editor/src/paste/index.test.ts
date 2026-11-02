import type { BlockTree } from "@netpress/editor-sdk";
import { Slice } from "prosemirror-model";
import { EditorState } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { afterEach, describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { createPastePlugin } from "./index";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

const views: EditorView[] = [];

function open(announce?: (text: string) => void, tree?: BlockTree): EditorView {
  const element = document.createElement("div");
  document.body.appendChild(element);
  const view = new EditorView(element, {
    state: EditorState.create({
      doc: treeToDoc(codec, tree),
      plugins: [createPastePlugin(codec, announce)],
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

afterEach(() => {
  while (views.length > 0) views.pop()!.destroy();
  document.body.innerHTML = "";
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
