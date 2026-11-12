import { Fragment, type Node, type Schema } from "prosemirror-model";
import { publicationEmbedSourceOf } from "../media/publication-embed";
import { nodeName } from "../schema/schema";
import { newId } from "../serialize/ids";

export function standaloneWebUrl(text: string): string | null {
  const url = text.trim();
  if (!/^https?:\/\//i.test(url) || /[\s\\\p{Cc}]/u.test(url)) return null;
  try {
    const address = new URL(url);
    return address.username || address.password ? null : url;
  } catch {
    return null;
  }
}

/** WordPress 的裸地址转换只接收独占段落的 HTTPS 页面。 */
export function isClipboardEmbedUrl(url: string): boolean {
  if (!/^https:\/\//i.test(url) || url.match(/https:\/\//gi)?.length !== 1) return false;
  const filename = new URL(url).pathname.split("/").at(-1) ?? "";
  return !/\.(?!(?:html?|php)$)[a-z0-9]+$/i.test(filename);
}

export function clipboardEmbed(schema: Schema, url: string): Node | null {
  const type = schema.nodes[nodeName("core/embed")];
  if (!type) return null;
  const publication = publicationEmbedSourceOf(url);
  return type.createAndFill({ id: newId(), url, ...(publication && { provider: publication.provider }) });
}

/** 不把含图片、换行或其他行内对象的内容误认成裸地址。 */
export function standaloneInlineUrl(content: Fragment): string | null {
  return content.content.every(child => child.isText)
    ? standaloneWebUrl(content.textBetween(0, content.size))
    : null;
}

/** HTML 中独占段落的地址也可嵌入，列表项和表格保留自身结构。 */
export function embedClipboardParagraphs(node: Node): Node {
  if (node.type.name === nodeName("core/paragraph")) {
    const url = standaloneInlineUrl(node.content);
    return (url && isClipboardEmbedUrl(url) && clipboardEmbed(node.type.schema, url)) || node;
  }
  if (node.isLeaf || node.inlineContent) return node;
  const children = Fragment.fromArray(node.content.content.map(embedClipboardParagraphs));
  return !children.eq(node.content) && node.type.validContent(children) ? node.copy(children) : node;
}
