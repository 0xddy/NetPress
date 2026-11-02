import { Fragment, type Node as PmNode } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import type { EditorView } from "prosemirror-view";
import { hasBindings } from "../bindings/service";
import { findById } from "../serialize/ids";
import { parseInline, serializeInline } from "../serialize/inline";
import type { Codec } from "../serialize/json";
import { buttonHtmlSource, parseButtonHtml } from "./button-html";
import { videoHtmlSource, parseVideoHtml, embedHtmlSource, parseEmbedHtml } from "./media-html";
import { imageHtmlSource, parseImageHtml } from "./image-html";
import { MAX_TABLE_HTML_LENGTH, parseTableHtml, tableHtmlSource } from "./table-html";
import { parseSeparatorHtml, separatorHtmlSource } from "./separator-html";
import { supportedInline } from "./figure-html";
import { definitionOf } from "./blocks";
import { parseTextHtml, textHtmlSource } from "./text-html";

/** 菜单判断只需读取类型和绑定，不必在每次输入时序列化正文。 */
export function editableHtmlTag(codec: Codec, node: PmNode): string | null {
  if (!node.attrs.id || hasBindings(node)) return null;
  const name = definitionOf(codec, node.type)?.name;
  if (name === "core/freeform") return "#fragment";
  if (name === "core/separator") return node.attrs.tagName === "div" ? "div" : "hr";
  if (name === "core/button") return "div";
  if (
    name === "core/image" ||
    name === "core/table" ||
    name === "core/video" ||
    name === "core/embed"
  )
    return "figure";
  if (name === "core/code") return "pre";
  if (name === "core/paragraph") return "p";
  if (name === "core/heading") {
    const level = node.attrs.level ?? 2;
    if (!Number.isInteger(level) || level < 1 || level > 6) return null;
    return `h${level}`;
  }
  return null;
}

/** 源码投影本块可编辑的正文和外观；身份、锁及未表现的元数据继续由原节点持有。 */
export function blockHtmlSource(codec: Codec, node: PmNode): string | null {
  const tag = editableHtmlTag(codec, node);
  if (!tag) return null;
  switch (definitionOf(codec, node.type)?.name) {
    case "core/freeform":
      return typeof node.attrs.html === "string" ? node.attrs.html : "";
    case "core/separator":
      return separatorHtmlSource(node);
    case "core/button":
      return buttonHtmlSource(codec, node);
    case "core/image":
      return imageHtmlSource(codec, node);
    case "core/table":
      return tableHtmlSource(codec, node);
    case "core/video":
      return videoHtmlSource(codec, node);
    case "core/embed":
      return embedHtmlSource(codec, node);
    case "core/paragraph":
    case "core/heading":
      return textHtmlSource(codec, node, definitionOf(codec, node.type)!);
  }
  const body = serializeInline(codec.schema, node.content);
  return tag === "pre" ? `<pre><code>${body}</code></pre>` : `<${tag}>${body}</${tag}>`;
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
  const type = definitionOf(codec, target.node.type)?.name;
  const next =
    type === "core/freeform"
      ? target.node.type.createChecked(
          { ...target.node.attrs, html: source },
          target.node.content,
          target.node.marks,
        )
      : parseStaticHtml(codec, target.node, type, source);
  if (!next) return "invalid";
  const tr = closeHistory(state.tr);
  if (!target.node.sameMarkup(next))
    tr.setNodeMarkup(target.pos, undefined, next.attrs, next.marks);
  if (!next.content.eq(target.node.content))
    tr.replaceWith(target.pos + 1, target.pos + target.node.nodeSize - 1, next.content);
  if (tr.docChanged) {
    view.dispatch(tr);
    view.dispatch(closeHistory(view.state.tr));
  }
  return "ok";
}

export function parseStaticHtml(
  codec: Codec,
  node: PmNode,
  type: string | undefined,
  source: string,
): PmNode | null {
  if (type === "core/table" && source.length > MAX_TABLE_HTML_LENGTH) return null;
  const template = document.createElement("template");
  template.innerHTML = source.replace(/^[\t\n\f\r ]+|[\t\n\f\r ]+$/g, "");
  const root = template.content.firstElementChild;
  if (template.content.childNodes.length !== 1 || !root) return null;
  const tag = editableHtmlTag(codec, node);
  if (type === "core/separator") return parseSeparatorHtml(node, root);
  const heading = tag !== null && /^h[1-6]$/.test(tag);
  if (heading ? !/^h[1-6]$/.test(root.localName) : root.localName !== tag) return null;
  let next: PmNode | null;
  if (type === "core/button") next = parseButtonHtml(codec, node, root);
  else if (type === "core/video") next = parseVideoHtml(codec, node, root);
  else if (type === "core/embed") next = parseEmbedHtml(codec, node, root);
  else if (type === "core/paragraph" || type === "core/heading")
    next = parseTextHtml(codec, node, root, definitionOf(codec, node.type)!);
  else if (root.attributes.length) return null;
  else if (tag === "figure")
    next =
      type === "core/image" ? parseImageHtml(codec, node, root) : parseTableHtml(codec, node, root);
  else if (tag === "pre") {
    const code = root.firstElementChild;
    if (
      root.childNodes.length !== 1 ||
      code?.localName !== "code" ||
      code.attributes.length ||
      !Array.from(code.childNodes).every((child) => child.nodeType === Node.TEXT_NODE)
    )
      return null;
    const text = code.textContent ?? "";
    next = node.copy(text ? Fragment.from(codec.schema.text(text)) : Fragment.empty);
  } else {
    if (!Array.from(root.childNodes).every(supportedInline)) return null;
    const attrs = heading ? { ...node.attrs, level: Number(root.localName[1]) } : node.attrs;
    next = node.type.createChecked(
      attrs,
      parseInline(codec.schema, root.innerHTML, node, true),
      node.marks,
    );
  }
  return next;
}
