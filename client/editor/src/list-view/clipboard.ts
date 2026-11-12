import { apiFetch, type Block, type BlockEditContext, type BlockTree } from "@netpress/editor-sdk";
import { DOMParser as BlockParser, Fragment, type Node } from "prosemirror-model";
import { NodeSelection, Selection, type EditorState } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { allowsBlockNodes, permitsAllowedBlocks } from "../canvas/allowed-blocks";
import { type BlockSpan } from "../canvas/blocks";
import { canChangeBlocks, canInsertChildren } from "../canvas/locks";
import { navigationSubmenuWithChildren } from "../canvas/navigation-menu";
import { publicationEmbedSourceOf } from "../media/publication-embed";
import { embedUrlOf } from "../paste/embed";
import { cleanPastedHtml } from "../paste/html";
import { looksLikeMarkdown, markdownToBlocks, textToParagraphs } from "../paste/markdown";
import { copyBlocks } from "../patterns/commands";
import { nodeName } from "../schema/schema";
import { newId } from "../serialize/ids";
import { blocksToNodes, type Codec } from "../serialize/json";

/** 复制网页多图时 Chrome 也提供一张位图，整段 HTML 保留所有图和对应地址。 */
export function clipboardFiles(data: DataTransfer): readonly File[] {
  const files = Array.from(data.files ?? []);
  for (const item of Array.from(data.items ?? [])) {
    const file = item.getAsFile();
    if (file && !files.some(existing => existing.name === file.name && existing.type === file.type && existing.size === file.size))
      files.push(file);
  }
  const html = data.getData("text/html");
  if (files.length !== 1 || !files[0]!.type.startsWith("image/") || !html) return files;
  const template = document.createElement("template");
  template.innerHTML = html;
  const images = template.content.querySelectorAll("img");
  return images.length === 1 && !images[0]!.getAttribute("src")?.startsWith("file://") ? files : [];
}

/** 序列化正文优先读 HTML。 */
export function wordpressClipboardMarkup(data: DataTransfer): string | null {
  const markup = data.getData("text/html") || data.getData("text/plain");
  return markup.includes("<!-- wp:") ? markup : null;
}

export function readWordPressClipboard(context: Pick<BlockEditContext, "apiBase" | "csrf">, markup: string, signal: AbortSignal) {
  return apiFetch<BlockTree>(context, `${context.apiBase}/blocks/clipboard`, { body: { markup }, signal });
}

function standaloneWebUrl(text: string): string | null {
  const url = text.trim();
  if (!/^https?:\/\//i.test(url) || /[\s\\\p{Cc}]/u.test(url)) return null;
  try {
    const address = new URL(url);
    return address.username || address.password ? null : url;
  } catch {
    return null;
  }
}

function clipboardEmbed(codec: Codec, url: string): Node | null {
  const type = codec.schema.nodes[nodeName("core/embed")];
  if (!type) return null;
  if (!embedUrlOf(url)) {
    const filename = new URL(url).pathname.split("/").at(-1) ?? "";
    if (!/^https:\/\//i.test(url) || url.match(/https:\/\//gi)?.length !== 1 ||
        /\.(?!(?:html?|php)$)[a-z0-9]+$/i.test(filename)) return null;
  }
  const publication = publicationEmbedSourceOf(url);
  return type.createAndFill({ id: newId(), url, ...(publication && { provider: publication.provider }) });
}

/** 富文本里独占段落的地址与纯文本使用同一嵌入规则；列表项和表格保留自身结构。 */
function embedClipboardParagraphs(codec: Codec, node: Node): Node {
  if (node.type.name === nodeName("core/paragraph")) {
    const url = node.content.content.every(child => child.isText) ? standaloneWebUrl(node.textContent) : null;
    return (url && clipboardEmbed(codec, url)) || node;
  }
  if (node.isLeaf || node.inlineContent) return node;
  const children = Fragment.fromArray(node.content.content.map(child => embedClipboardParagraphs(codec, child)));
  return node.type.validContent(children) ? node.copy(children) : node;
}

/** 把剪贴板的普通 HTML 和纯文本解析成列表可插入的完整区块。 */
export function externalClipboardNodes(codec: Codec, data: DataTransfer): readonly Node[] {
  const html = data.getData("text/html");
  const text = data.getData("text/plain");
  const paragraph = codec.schema.nodes[nodeName("core/paragraph")];
  if (html.trim() === "") {
    const url = standaloneWebUrl(text);
    if (url) {
      const embed = clipboardEmbed(codec, url);
      if (embed) return [embed];
      const link = codec.schema.marks.link;
      if (paragraph && link) return [paragraph.create({ id: newId() }, codec.schema.text(url, [link.create({ href: url })]))];
    }
    return blocksToNodes(codec, looksLikeMarkdown(text) ? markdownToBlocks(text) : textToParagraphs(text, true));
  }

  const template = document.createElement("template");
  template.innerHTML = cleanPastedHtml(html);
  // 图片独占段落时是块级粘贴，正文段落里带文字的图片保留为行内对象。
  for (const paragraph of template.content.querySelectorAll("p")) {
    const images = [...paragraph.children].filter(element => element.matches("img[src], a:has(> img[src])"));
    if (!images.length || paragraph.textContent?.trim() || images.length !== paragraph.children.length) continue;
    paragraph.replaceWith(...images.map(image => {
      const figure = document.createElement("figure");
      figure.append(image);
      return figure;
    }));
  }
  for (const image of [...template.content.children].filter(element => element.matches("img[src]"))) {
    const figure = document.createElement("figure");
    image.before(figure);
    figure.append(image);
  }

  const parsed = BlockParser.fromSchema(codec.schema).parseSlice(template.content).content;
  const blocks: Node[] = [];
  let inline: Node[] = [];
  const flushInline = () => {
    if (paragraph && inline.length) blocks.push(embedClipboardParagraphs(codec, paragraph.create(null, inline)));
    inline = [];
  };
  parsed.forEach(node => {
    if (node.isInline) inline.push(node);
    else {
      flushInline();
      if (node.type.spec.npeBlock) blocks.push(embedClipboardParagraphs(codec, node));
    }
  });
  flushInline();
  return blocks;
}

/** 粘贴完整区块。单选容器优先收为子块，否则替换所选的同级区块。 */
export function pasteListBlocks(codec: Codec, state: EditorState, span: BlockSpan, blocks: readonly Block[]) {
  return pasteListNodes(state, span, blocksToNodes(codec, copyBlocks(blocks)));
}

export function pasteListNodes(state: EditorState, span: BlockSpan, nodes: readonly Node[]) {
  if (nodes.length === 0) return null;
  const content = Fragment.fromArray(nodes);
  const types = nodes.map(node => node.type);
  const $from = state.doc.resolve(span.from);
  const target = span.count === 1 ? $from.nodeAfter : null;
  const tr = closeHistory(state.tr).setMeta("uiEvent", "paste");
  let first = span.from;
  if (target && canInsertChildren(state, span.from, types) &&
      (target.attrs.npSharedNavigationEditable === true || allowsBlockNodes(target, nodes)) &&
      target.canReplace(target.childCount, target.childCount, content)) {
    first = span.to - 1;
    tr.insert(first, content);
  } else {
    const submenu = navigationSubmenuWithChildren(state, span, content);
    if (submenu) {
      first += 1 + submenu.firstChild!.nodeSize;
      tr.replaceWith(span.from, span.to, submenu);
    } else {
      if (!canChangeBlocks(state, span.from, span.to, "remove") ||
          !canInsertChildren(state, $from.depth > 0 ? $from.before() : null, types) ||
          !(span.parent.attrs.npSharedNavigationEditable === true || allowsBlockNodes(span.parent, nodes)) ||
          !span.parent.canReplace(span.index, span.index + span.count, content)) return null;
      tr.replaceWith(span.from, span.to, content);
    }
  }
  if (!permitsAllowedBlocks(tr, state)) return null;
  tr.setSelection(NodeSelection.isSelectable(nodes[0]!)
    ? NodeSelection.create(tr.doc, first)
    : Selection.near(tr.doc.resolve(first + 1), 1));
  return { tr, first, count: nodes.length };
}
