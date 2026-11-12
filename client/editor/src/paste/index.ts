/**
 * 粘贴转换插件：
 * - 自己的 JSON 区块树优先，深复制后重新分配区块 ID；
 * - 裸地址按画布位置转换为空段落中的嵌入、插入链接或给所选文字加链接；
 * - 其余 text/html 清洗后交给 ProseMirror 解析；
 * - 其余纯文本：像 Markdown 就按 Markdown 转成区块，多段纯文本按段落切开，单行文字走默认行为。
 */
import { sprintf, __ } from "@netpress/editor-sdk";
import type { Block } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import { Fragment, Slice, type Node } from "prosemirror-model";
import { AllSelection, NodeSelection, Plugin, Selection, TextSelection } from "prosemirror-state";
import { canSplit } from "prosemirror-transform";
import type { EditorView } from "prosemirror-view";
import { permitsAllowedBlocks } from "../canvas/allowed-blocks";
import { canInsert, insertionPoint, isEmptyParagraph } from "../canvas/blocks";
import { canInsertChildren, canRemoveBlock } from "../canvas/locks";
import { copyBlocks } from "../patterns/commands";
import { nodeName } from "../schema/schema";
import { blockClipboardText, parseBlockClipboard } from "../serialize/clipboard";
import { newId } from "../serialize/ids";
import { blocksToNodes, treeToDoc, type Codec } from "../serialize/json";
import { embedUrlOf } from "./embed";
import { cleanPastedHtml } from "./html";
import { looksLikeMarkdown, markdownToBlocks, textToParagraphs } from "./markdown";
import { clipboardEmbed, embedClipboardParagraphs, isClipboardEmbedUrl, standaloneInlineUrl, standaloneWebUrl } from "./urls";
import { canPasteWordPressBlocks, pasteWordPressNodes, readWordPressClipboard, wordpressClipboardMarkup, type WordPressClipboardContext } from "./wordpress";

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
  context?: WordPressClipboardContext,
): Plugin {
  let pending: { view: EditorView; request: AbortController; doc: Node; selection: Selection } | null = null;
  const cancel = () => {
    pending?.request.abort();
    pending = null;
  };
  const pasteWordPress = (view: EditorView, data: DataTransfer): boolean => {
    const markup = context && wordpressClipboardMarkup(data);
    if (!context || !markup || !view.editable || !canPasteWordPressBlocks(view.state.selection)) return false;
    const { doc, selection } = view.state;
    const request = new AbortController();
    pending = { view, request, doc, selection };
    const currentTarget = () => pending?.request === request && !view.isDestroyed && view.editable &&
      view.hasFocus() && view.state.doc === doc && view.state.selection.eq(selection);
    void readWordPressClipboard(context, markup, request.signal).then(result => {
      if (!currentTarget()) return;
      pending = null;
      const nodes = blocksToNodes(codec, copyBlocks(result.blocks));
      const transaction = pasteWordPressNodes(view.state, nodes);
      if (!transaction) return;
      view.dispatch(transaction);
      if (view.state.doc !== doc) announce(sprintf(__("Common.PastedBlocks"), nodes.length));
    }).catch((error: unknown) => {
      if (currentTarget() && error instanceof Error) announce(error.message);
    }).finally(() => {
      if (pending?.request === request) pending = null;
    });
    return true;
  };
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
    view(view) {
      return {
        update() {
          if (pending?.view === view && (view.state.doc !== pending.doc || !view.state.selection.eq(pending.selection)))
            cancel();
        },
        destroy() {
          if (pending?.view === view) cancel();
        },
      };
    },
    props: {
      clipboardTextSerializer: (slice) => blockClipboardText(codec, slice),
      handleDOMEvents: {
        blur(view, event) {
          if (pending?.view === view && !(event.relatedTarget instanceof globalThis.Node && view.dom.contains(event.relatedTarget)))
            cancel();
          return false;
        },
        paste(view, event) {
          cancel();
          const data = event.clipboardData;
          // 源码与序列化区块先于原生 HTML 解析，否则区块注释会被清掉。
          if (
            !pasteSource(view, event) &&
            !pasteBlocks(view, data?.getData("text/plain") ?? "") &&
            !(data && pasteWordPress(view, data))
          )
            return false;
          event.preventDefault();
          return true;
        },
      },
      transformPastedHTML: (html: string) => cleanPastedHtml(html),
      // 整块粘贴（复制出去的区块粘回来）：切片两头都是闭合的，数一下几块
      transformPasted(slice, view) {
        const { $from, $to } = view.state.selection;
        const link = view.state.schema.marks.link;
        if (link && $from.sameParent($to) && $from.parent.type.name === nodeName("core/button")) {
          const withoutLink = (node: Node): Node => node.isInline
            ? node.mark(link.removeFromSet(node.marks))
            : node.copy(Fragment.fromArray(node.content.content.map(withoutLink)));
          slice = new Slice(Fragment.fromArray(slice.content.content.map(withoutLink)), slice.openStart, slice.openEnd);
        }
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
        const html = data.getData("text/html").trim();
        if (pasteUrl(view, text, html, slice, announce)) return true;
        // 有 HTML 就用清洗过的 HTML（ProseMirror 的解析器认 schema 里的 parseDOM 规则）
        if (html !== "")
          return !permitsAllowedBlocks(view.state.tr.replaceSelection(slice), view.state);
        if (text.trim() === "") return false;
        const blocks = looksLikeMarkdown(text) ? markdownToBlocks(text) : textToParagraphs(text);
        if (blocks.length === 0) return false;
        if (insert(view, codec, blocks))
          announce(sprintf(__("Common.PastedBlocks"), blocks.length));
        return true;
      },
    },
  });
}

function pasteUrl(view: EditorView, text: string, html: string, slice: Slice, announce: (text: string) => void): boolean {
  const { schema, selection } = view.state;
  if (!html && (selection instanceof NodeSelection || selection instanceof AllSelection)) {
    const url = embedUrlOf(text);
    const embed = url && clipboardEmbed(schema, url);
    return !!embed && insertClipboardEmbeds(view, Fragment.from(embed), announce);
  }
  if (!(selection instanceof TextSelection) || !selection.$from.sameParent(selection.$to)) return false;
  const { $from, empty } = selection;
  const paragraph = $from.parent.type.name === nodeName("core/paragraph");
  const first = slice.content.firstChild;
  const inline = slice.content.childCount === 1 && first?.type.name === nodeName("core/paragraph")
    ? first.content
    : slice.content;
  const url = html ? standaloneInlineUrl(inline) : standaloneWebUrl(text);
  if (empty && isEmptyParagraph($from.parent)) {
    let content = Fragment.fromArray(slice.content.content.map(embedClipboardParagraphs));
    if (content.eq(slice.content) && url && isClipboardEmbedUrl(url)) {
      const embed = clipboardEmbed(schema, url);
      if (embed) content = Fragment.from(embed);
    }
    if (!content.eq(slice.content)) {
      if (!canRemoveBlock(view.state, $from.before())) return true;
      if (insertClipboardEmbeds(view, content, announce)) return true;
    }
  }
  if (!url) return false;
  // 按钮的链接来自区块属性；RichText 粘贴只修改标签文字。
  if ($from.parent.type.name === nodeName("core/button")) return false;
  const link = schema.marks.link;
  if (!link || !$from.parent.type.allowsMarkType(link)) return false;
  const htmlParagraph = html !== "" && /^<p(?:\s|>)/i.test(cleanPastedHtml(html).trim());
  if (htmlParagraph && !paragraph) return false;
  const splitParagraph = htmlParagraph && $from.parent.content.size > 0 && isClipboardEmbedUrl(url);
  const mark = link.create({ href: url });
  const tr = closeHistory(view.state.tr).setMeta("uiEvent", "paste");
  if (!empty && !splitParagraph) {
    tr.addMark(selection.from, selection.to, mark);
  } else {
    const marks = view.state.storedMarks ?? $from.marks();
    tr.replaceSelectionWith(schema.text(url, mark.addToSet(marks)), false);
    if (splitParagraph) {
      const cursor = tr.selection.$from;
      const parentPos = $from.depth > 1 ? $from.before(-1) : null;
      const next = [{ type: cursor.parent.type, attrs: { ...cursor.parent.attrs, id: newId() } }];
      if (cursor.parentOffset < cursor.parent.content.size &&
          canInsertChildren(view.state, parentPos, [$from.parent.type]) &&
          canSplit(tr.doc, cursor.pos, 1, next)) {
        tr.split(cursor.pos, 1, next);
        tr.setSelection(TextSelection.create(tr.doc, cursor.pos));
      }
    }
  }
  if (permitsAllowedBlocks(tr, view.state)) view.dispatch(tr.scrollIntoView());
  return true;
}

/** 保留整块选择，混合内容粘贴则把光标放在最后一段。 */
function insertClipboardEmbeds(view: EditorView, content: Fragment, announce: (text: string) => void): boolean {
  const point = insertionPoint(view.state);
  const end = point.index + (point.from === point.to ? 0 : 1);
  const first = content.firstChild!;
  if (!content.content.every(node => canInsert(point, node.type)) ||
      !point.parent.canReplace(point.index, end, content)) return false;
  const tr = closeHistory(view.state.tr).setMeta("uiEvent", "paste").replaceWith(point.from, point.to, content);
  if (!permitsAllowedBlocks(tr, view.state)) return false;
  const single = content.childCount === 1;
  tr.setSelection(single && NodeSelection.isSelectable(first)
    ? NodeSelection.create(tr.doc, point.from)
    : Selection.near(tr.doc.resolve(point.from + content.size), -1));
  view.dispatch(tr.scrollIntoView());
  announce(single ? __("Common.EmbedInserted") : sprintf(__("Common.PastedBlocks"), content.childCount));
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
