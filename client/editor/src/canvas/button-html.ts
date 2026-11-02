import type { Node as PmNode } from "prosemirror-model";
import { buttonAlignmentClass } from "../schema/schema";
import { parseInline, serializeInline } from "../serialize/inline";
import type { Codec } from "../serialize/json";
import { onlyAttributes, safeAddress, structuralChildren, supportedInline } from "./figure-html";

const WRAPPER_CLASS = "wp-block-button";
const LINK_CLASS = "wp-block-button__link wp-element-button";

function text(value: unknown): string {
  return typeof value === "string" ? value : "";
}

/** 按类名集合比对固定结构，拒绝模型无法表达的额外样式设置。 */
function hasClasses(element: Element, expected: string): boolean {
  const actual =
    element
      .getAttribute("class")
      ?.trim()
      .split(/[\t\n\f\r ]+/) ?? [];
  const wanted = expected.split(" ");
  return actual.length === wanted.length && wanted.every((name) => actual.includes(name));
}

/** 按钮本身已经是链接，正文不可再嵌套链接。 */
function buttonInline(node: Node): boolean {
  if (node.nodeType === Node.ELEMENT_NODE) {
    const element = node as Element;
    if (element.localName === "a") return false;
    if (!Array.from(element.childNodes).every(buttonInline)) return false;
  }
  return supportedInline(node);
}

/** WP 保存形式只投影可编辑正文；外观、锁、身份和扩展属性留在原节点。 */
export function buttonHtmlSource(codec: Codec, node: PmNode): string {
  const inert = document.createElement("template").content.ownerDocument;
  const wrapper = inert.createElement("div");
  wrapper.className = WRAPPER_CLASS;
  const anchor = inert.createElement("a");
  anchor.className = [
    "wp-block-button__link",
    buttonAlignmentClass(node.attrs.textAlign),
    "wp-element-button",
  ]
    .filter(Boolean)
    .join(" ");
  const url = text(node.attrs.url);
  // 空按钮与 WP 一致省略 href，不把空地址变成额外的保存设置。
  if (url) anchor.setAttribute("href", url);
  const target = text(node.attrs.target);
  if (target && target !== "_self") {
    anchor.setAttribute("target", target);
    // rel 没有独立模型字段，与前台 ButtonBlock 的安全输出策略一致。
    if (target === "_blank") anchor.setAttribute("rel", "noopener");
  }
  anchor.innerHTML = serializeInline(codec.schema, node.content);
  wrapper.appendChild(anchor);
  return wrapper.outerHTML;
}

/** 仅接受能映射回按钮正文、地址和打开方式的源码，拒绝静默丢失设置。 */
export function parseButtonHtml(codec: Codec, node: PmNode, root: Element): PmNode | null {
  if (
    root.localName !== "div" ||
    !onlyAttributes(root, ["class"]) ||
    !hasClasses(root, WRAPPER_CLASS)
  )
    return null;
  const children = structuralChildren(root);
  if (!children || children.length !== 1) return null;
  const anchor = children[0]!;
  const align = ["left", "center", "right"].find((value) =>
    anchor.classList.contains(buttonAlignmentClass(value)),
  );
  const classes = align ? LINK_CLASS + " " + buttonAlignmentClass(align) : LINK_CLASS;
  if (
    anchor.localName !== "a" ||
    !onlyAttributes(anchor, ["class", "href", "target", "rel"]) ||
    !hasClasses(anchor, classes) ||
    !Array.from(anchor.childNodes).every(buttonInline)
  )
    return null;

  const url = anchor.getAttribute("href") ?? "";
  if (url !== "" && !safeAddress(url, true)) return null;
  const target = anchor.getAttribute("target") ?? "_self";
  if (target !== "_self" && target !== "_blank") return null;
  const rel = anchor.getAttribute("rel");
  if (target === "_blank") {
    // WP 的 noopener 与前台固定的 noopener noreferrer 都不开放 opener。
    const tokens = rel?.trim().split(/[\t\n\f\r ]+/) ?? [];
    if (
      !tokens.includes("noopener") ||
      tokens.some((token) => token !== "noopener" && token !== "noreferrer") ||
      new Set(tokens).size !== tokens.length
    )
      return null;
  } else if (rel !== null) return null;

  const attrs = { ...node.attrs };
  if ((align ?? "") !== text(node.attrs.textAlign)) attrs.textAlign = align ?? null;
  if (url !== text(node.attrs.url)) attrs.url = url;
  if (target !== (text(node.attrs.target) || "_self")) attrs.target = target;
  try {
    return node.type.createChecked(
      attrs,
      parseInline(codec.schema, anchor.innerHTML, node, true),
      node.marks,
    );
  } catch {
    return null;
  }
}
