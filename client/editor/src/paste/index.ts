/**
 * 粘贴转换插件：
 * - 自己的 JSON 区块树优先，深复制后重新分配区块 ID；
 * - 剪贴板里有 text/html：清洗后交给 ProseMirror 自己解析（`transformPastedHTML`）；
 * - 只有 text/plain，而且整段就是一个可嵌入的媒体地址：插一个嵌入区块；
 * - 其余纯文本：像 Markdown 就按 Markdown 转成区块，多段纯文本按段落切开，单行文字走默认行为。
 */
import { sprintf, __ } from "@netpress/editor-sdk";
import type { Block } from "@netpress/editor-sdk";
import { Slice } from "prosemirror-model";
import { NodeSelection, Plugin } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { canInsert, insertionPoint } from "../canvas/blocks";
import { permitsAllowedBlocks } from "../canvas/allowed-blocks";
import { publicationEmbedSourceOf } from "../media/publication-embed";
import { copyBlocks } from "../patterns/commands";
import { nodeName } from "../schema/schema";
import { blockClipboardText, parseBlockClipboard } from "../serialize/clipboard";
import { treeToDoc, type Codec } from "../serialize/json";
import { embedUrlOf } from "./embed";
import { cleanPastedHtml } from "./html";
import { looksLikeMarkdown, markdownToBlocks, textToParagraphs } from "./markdown";

export { cleanPastedHtml } from "./html";
export { embedUrlOf } from "./embed";
export { looksLikeMarkdown, markdownToBlocks } from "./markdown";

/**
 * 建粘贴插件。
 * @param codec 序列化。
 * @param announce 读屏播报（粘进来几个区块）；行内粘贴（openStart 不为 0）不播，连着打字不吵。
 */
export function createPastePlugin(
  codec: Codec,
  announce: (text: string) => void = () => {},
): Plugin {
  const pasteBlocks = (view: EditorView, text: string): boolean => {
    const tree = parseBlockClipboard(text);
    if (!tree) return false;
    // 空树也由本插件消费，避免默认粘贴生成占位或插入 JSON 文字。
    if (tree.blocks.length > 0) {
      if (insert(view, codec, copyBlocks(tree.blocks)))
        announce(sprintf(__("Common.PastedBlocks"), tree.blocks.length));
    }
    return true;
  };
  // 在原生解析前消费源码粘贴：包括 JSON、URL 和富文本的 text/plain 表示。
  const pasteSource = (view: EditorView, event: ClipboardEvent): boolean => {
    const { $from, $to } = view.state.selection;
    if (!$from.parent.type.spec.code || !$from.sameParent($to)) return false;
    if (!event.clipboardData) return false;
    const text = event.clipboardData.getData("text/plain");
    if (text !== "") view.dispatch(view.state.tr.insertText(text).scrollIntoView());
    return true;
  };
  return new Plugin({
    props: {
      clipboardTextSerializer: (slice) => blockClipboardText(codec, slice),
      handleDOMEvents: {
        paste(view, event) {
          // 原生解析先于 handlePaste；提前消费自己的树，避免 HTML 切片误播报。
          if (
            !pasteSource(view, event) &&
            !pasteBlocks(view, event.clipboardData?.getData("text/plain") ?? "")
          )
            return false;
          event.preventDefault();
          return true;
        },
      },
      transformPastedHTML: (html: string) => cleanPastedHtml(html),
      // 整块粘贴（复制出去的区块粘回来）：切片两头都是闭合的，数一下几块
      transformPasted(slice, view) {
        if (
          slice.openStart === 0 &&
          slice.openEnd === 0 &&
          slice.content.childCount > 0 &&
          permitsAllowedBlocks(view.state.tr.replaceSelection(slice), view.state)
        )
          announce(sprintf(__("Common.PastedBlocks"), slice.content.childCount));
        return slice;
      },
      handlePaste(view, event, slice) {
        if (pasteSource(view, event)) return true;
        const data = event.clipboardData;
        if (!data) return false;
        const text = data.getData("text/plain");
        if (pasteBlocks(view, text)) return true;
        // 有 HTML 就用清洗过的 HTML（ProseMirror 的解析器认 schema 里的 parseDOM 规则）
        if (data.getData("text/html").trim() !== "")
          return !permitsAllowedBlocks(view.state.tr.replaceSelection(slice), view.state);
        if (text.trim() === "") return false;
        // 整段就是一个可嵌入的媒体地址：变成嵌入区块
        if (insertEmbed(view, text)) {
          announce(__("Common.EmbedInserted"));
          return true;
        }
        const blocks = looksLikeMarkdown(text) ? markdownToBlocks(text) : textToParagraphs(text);
        if (blocks.length === 0) return false;
        if (insert(view, codec, blocks))
          announce(sprintf(__("Common.PastedBlocks"), blocks.length));
        return true;
      },
    },
  });
}

/**
 * 在插入点放一个嵌入区块并整块选中，当前是空段落就替换掉它。
 * 出版物先按白名单标记来源，节点视图解析后补齐预览资料。
 */
function insertEmbed(view: EditorView, text: string): boolean {
  const url = embedUrlOf(text);
  if (!url) return false;
  const type = view.state.schema.nodes[nodeName("core/embed")];
  if (!type) return false;
  const publication = publicationEmbedSourceOf(url);
  const node = type.createAndFill(publication ? { url, provider: publication.provider } : { url });
  if (!node) return false;
  const point = insertionPoint(view.state);
  if (!canInsert(point, type)) return false;
  const tr = view.state.tr.replaceWith(point.from, point.to, node);
  if (NodeSelection.isSelectable(node)) tr.setSelection(NodeSelection.create(tr.doc, point.from));
  view.dispatch(tr.scrollIntoView());
  return true;
}

/** 区块当成一个块级切片插进选区（openStart / openEnd 为 0：整块插入，不与当前段落合并）。 */
function insert(view: EditorView, codec: Codec, blocks: readonly Block[]): boolean {
  const doc = treeToDoc(codec, { v: 1, blocks });
  const tr = view.state.tr.replaceSelection(new Slice(doc.content, 0, 0)).scrollIntoView();
  if (!permitsAllowedBlocks(tr, view.state)) return false;
  view.dispatch(tr);
  return true;
}
