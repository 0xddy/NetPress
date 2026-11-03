import { Fragment, type Node as PmNode } from "prosemirror-model";
import { EXTRA_ATTRS, imageSource } from "../schema/schema";
import { imageAnchor, readImageAnchor } from "../schema/image-link";
import { parseInline, serializeInline } from "../serialize/inline";
import type { Codec } from "../serialize/json";
import { onlyAttributes, safeAddress, structuralChildren, supportedInline } from "./figure-html";

// 前台 ImageAttrs.Width / Height 使用 Int32。
const MAX_DIMENSION = 2_147_483_647;

function text(value: unknown): string {
  return typeof value === "string" ? value : "";
}

/** 不把历史的非法尺寸改写为当前编辑器推测的值。 */
function dimensionSource(value: unknown): string | null {
  return typeof value === "number" &&
    Number.isSafeInteger(value) &&
    value > 0 &&
    value <= MAX_DIMENSION
    ? String(value)
    : null;
}

/** 源码仅投影正文；惰性文档中的图片不会因打开源码而请求网络。 */
export function imageHtmlSource(codec: Codec, node: PmNode): string {
  const inert = document.createElement("template").content.ownerDocument;
  const figure = inert.createElement("figure");
  const img = inert.createElement("img");
  // 只使用显式地址和旧 url 回退，不固化媒体库按 size 生成的地址。
  img.setAttribute("src", imageSource(node.attrs));
  const decorative = node.attrs.isDecorative === true;
  img.setAttribute("alt", decorative ? "" : text(node.attrs.alt));
  if (typeof node.attrs.title === "string") img.setAttribute("title", node.attrs.title);
  if (decorative) img.setAttribute("role", "none");
  for (const name of ["width", "height"] as const) {
    const value = dimensionSource(node.attrs[name]);
    if (value !== null) img.setAttribute(name, value);
  }
  const link = imageAnchor(node.attrs);
  if (link) {
    const anchor = inert.createElement("a");
    for (const [key, value] of Object.entries(link)) anchor.setAttribute(key, value);
    anchor.appendChild(img);
    figure.appendChild(anchor);
  } else figure.appendChild(img);
  if (!decorative && node.content.size) {
    const caption = inert.createElement("figcaption");
    caption.innerHTML = serializeInline(codec.schema, node.content);
    figure.appendChild(caption);
  }
  return figure.outerHTML;
}

/** 只更新发生变化的正文字段，保留媒体、外观、锁及历史扩展属性。 */
export function parseImageHtml(codec: Codec, node: PmNode, root: Element): PmNode | null {
  if (root.localName !== "figure" || root.attributes.length) return null;
  const children = structuralChildren(root);
  if (!children || children.length < 1 || children.length > 2) return null;
  let img = children[0]!;
  let link = "";
  let linkAttrs: ReturnType<typeof readImageAnchor> = null;
  if (img.localName === "a") {
    if (
      !onlyAttributes(img, ["href", "target", "rel", "class"]) ||
      (img.hasAttribute("target") && img.getAttribute("target") !== "_blank")
    )
      return null;
    linkAttrs = readImageAnchor(img);
    if (!linkAttrs?.link) return null;
    link = linkAttrs.link;
    const linked = structuralChildren(img);
    if (!linked || linked.length !== 1) return null;
    img = linked[0]!;
  }
  if (
    img.localName !== "img" ||
    img.childNodes.length ||
    !onlyAttributes(img, ["src", "alt", "title", "width", "height", "role"])
  )
    return null;
  const caption = children[1];
  const decorative = img.getAttribute("role") === "none";
  if (
    (img.hasAttribute("role") && !decorative) ||
    (decorative && (link || caption || (img.getAttribute("alt") ?? "") !== ""))
  )
    return null;
  if (
    caption &&
    (caption.localName !== "figcaption" ||
      caption.attributes.length ||
      !Array.from(caption.childNodes).every(supportedInline))
  )
    return null;

  const src = img.getAttribute("src") ?? "";
  if (src !== "" && !safeAddress(src)) return null;
  const attrs = { ...node.attrs };
  if (decorative) attrs.isDecorative = true;
  else if (node.attrs.isDecorative === true) attrs.isDecorative = null;
  if (src !== imageSource(node.attrs)) {
    attrs.src = src;
    // 显式换地址（含清空）才移除旧回退，其他未知属性仍原样保留。
    const oldExtra: unknown = attrs[EXTRA_ATTRS];
    if (oldExtra && typeof oldExtra === "object" && !Array.isArray(oldExtra)) {
      const extra = { ...oldExtra } as Record<string, unknown>;
      delete extra.url;
      attrs[EXTRA_ATTRS] = Object.keys(extra).length ? extra : null;
    }
  }
  const alt = img.getAttribute("alt") ?? "";
  if (alt !== text(node.attrs.alt)) attrs.alt = alt;
  const title = img.getAttribute("title");
  if (title !== node.attrs.title) attrs.title = title;
  if (link !== text(node.attrs.link)) attrs.link = link;
  if (linkAttrs) Object.assign(attrs, linkAttrs);
  for (const name of ["width", "height"] as const) {
    const value = img.getAttribute(name);
    if (value === dimensionSource(node.attrs[name])) continue;
    if (value === null) attrs[name] = null;
    else {
      if (!/^\d+$/.test(value)) return null;
      const size = Number(value);
      if (!Number.isSafeInteger(size) || size <= 0 || size > MAX_DIMENSION) return null;
      attrs[name] = size;
    }
  }
  try {
    const content = caption
      ? parseInline(codec.schema, caption.innerHTML, node, true)
      : Fragment.empty;
    return node.type.createChecked(attrs, content, node.marks);
  } catch {
    return null;
  }
}
