/**
 * 粘贴转换插件。两条路：
 * - 剪贴板里有 text/html：清洗后交给 ProseMirror 自己解析（`transformPastedHTML`）；
 * - 只有 text/plain：像 Markdown 就按 Markdown 转成区块，多段纯文本按段落切开，单行文字走默认行为。
 */
import type { Block } from "@netpress/editor-sdk";
import { Slice } from "prosemirror-model";
import { Plugin } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { treeToDoc, type Codec } from "../serialize/json";
import { cleanPastedHtml } from "./html";
import { looksLikeMarkdown, markdownToBlocks, textToParagraphs } from "./markdown";

export { cleanPastedHtml } from "./html";
export { looksLikeMarkdown, markdownToBlocks } from "./markdown";

/** 建粘贴插件。 */
export function createPastePlugin(codec: Codec): Plugin {
  return new Plugin({
    props: {
      transformPastedHTML: (html: string) => cleanPastedHtml(html),
      handlePaste(view, event) {
        const data = event.clipboardData;
        if (!data) return false;
        // 有 HTML 就用清洗过的 HTML（ProseMirror 的解析器认 schema 里的 parseDOM 规则）
        if (data.getData("text/html").trim() !== "") return false;
        const text = data.getData("text/plain");
        if (text.trim() === "") return false;
        const blocks = looksLikeMarkdown(text) ? markdownToBlocks(text) : textToParagraphs(text);
        if (blocks.length === 0) return false;
        insert(view, codec, blocks);
        return true;
      },
    },
  });
}

/** 区块当成一个块级切片插进选区（openStart / openEnd 为 0：整块插入，不与当前段落合并）。 */
function insert(view: EditorView, codec: Codec, blocks: readonly Block[]): void {
  const doc = treeToDoc(codec, { v: 1, blocks });
  view.dispatch(view.state.tr.replaceSelection(new Slice(doc.content, 0, 0)).scrollIntoView());
}
