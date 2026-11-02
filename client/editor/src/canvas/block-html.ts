import { Fragment, type Node as PmNode } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import type { EditorView } from "prosemirror-view";
import { hasBindings } from "../bindings/service";
import { findById } from "../serialize/ids";
import { parseInline, serializeInline } from "../serialize/inline";
import type { Codec } from "../serialize/json";
import { definitionOf } from "./blocks";

/** 菜单判断只需读取类型和绑定，不必在每次输入时序列化正文。 */
export function editableHtmlTag(codec: Codec, node: PmNode): string | null {
  if (!node.attrs.id || hasBindings(node)) return null;
  const name = definitionOf(codec, node.type)?.name;
  if (name === "core/code") return "pre";
  if (name === "core/paragraph") return "p";
  if (name === "core/heading") {
    const level = node.attrs.level ?? 2;
    if (!Number.isInteger(level) || level < 1 || level > 6) return null;
    return `h${level}`;
  }
  return null;
}

/** 源码只描述本块的正文。外观、身份和锁等元数据继续由原节点持有。 */
export function blockHtmlSource(codec: Codec, node: PmNode): string | null {
  const tag = editableHtmlTag(codec, node);
  if (!tag) return null;
  const body = serializeInline(codec.schema, node.content);
  return tag === "pre" ? `<pre><code>${body}</code></pre>` : `<${tag}>${body}</${tag}>`;
}

function supportedInline(node: Node): boolean {
  if (node.nodeType === Node.TEXT_NODE) return true;
  if (node.nodeType !== Node.ELEMENT_NODE) return false;
  const element = node as Element;
  if (element.localName === "a") {
    const href = element.getAttribute("href");
    if (!href || Array.from(href).some((char) => char.charCodeAt(0) < 32)) return false;
    try {
      if (
        !["http:", "https:", "mailto:", "tel:"].includes(
          new URL(href, "https://netpress.invalid/").protocol,
        )
      )
        return false;
    } catch {
      return false;
    }
    if (!element.getAttributeNames().every((key) => key === "href" || key === "title"))
      return false;
  } else if (
    !["strong", "b", "em", "i", "u", "s", "del", "code", "mark", "sub", "sup", "br"].includes(
      element.localName,
    ) ||
    element.attributes.length
  ) {
    return false;
  }
  return Array.from(element.childNodes).every(supportedInline);
}

/** 应用前再次定位并比对打开时的源码，允许区块移动和无关元数据变化。 */
export function applyBlockHtml(
  view: EditorView,
  codec: Codec,
  id: string,
  original: string,
  source: string,
): "ok" | "invalid" | "conflict" {
  const { state } = view;
  const target = findById(state.doc, id);
  if (!target || blockHtmlSource(codec, target.node) !== original) return "conflict";
  if (original === source) return "ok";
  const template = document.createElement("template");
  template.innerHTML = source.trim();
  const root = template.content.firstElementChild;
  if (template.content.childNodes.length !== 1 || !root || root.attributes.length) return "invalid";
  const tag = editableHtmlTag(codec, target.node);
  const heading = tag !== null && /^h[1-6]$/.test(tag);
  if (heading ? !/^h[1-6]$/.test(root.localName) : root.localName !== tag) return "invalid";
  let content: Fragment;
  if (tag === "pre") {
    const code = root.firstElementChild;
    if (
      root.childNodes.length !== 1 ||
      code?.localName !== "code" ||
      code.attributes.length ||
      !Array.from(code.childNodes).every((child) => child.nodeType === Node.TEXT_NODE)
    )
      return "invalid";
    const text = code.textContent ?? "";
    content = text ? Fragment.from(codec.schema.text(text)) : Fragment.empty;
  } else {
    if (!Array.from(root.childNodes).every(supportedInline)) return "invalid";
    content = parseInline(codec.schema, root.innerHTML, target.node, true);
  }
  const tr = closeHistory(state.tr);
  if (heading && Number(root.localName[1]) !== target.node.attrs.level) {
    tr.setNodeMarkup(target.pos, undefined, {
      ...target.node.attrs,
      level: Number(root.localName[1]),
    });
  }
  if (!content.eq(target.node.content))
    tr.replaceWith(target.pos + 1, target.pos + target.node.nodeSize - 1, content);
  if (tr.docChanged) {
    view.dispatch(tr);
    view.dispatch(closeHistory(view.state.tr));
  }
  return "ok";
}
