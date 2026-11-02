import type { Node as PmNode } from "prosemirror-model";
import type { Codec } from "../serialize/json";
import { onlyAttributes, safeAddress, structuralChildren, supportedInline } from "./figure-html";
import { parseTextHtml, textHtmlSource } from "./text-html";

const WRAPPER_CLASS = "wp-block-button";
const LINK_CLASS = "wp-block-button__link wp-element-button";

function text(value: unknown): string {
  return typeof value === "string" ? value : "";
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

/** 外观复用文字区块的安全投影；WP 把作者类和 CSS 标记留在外层。 */
export function buttonHtmlSource(codec: Codec, node: PmNode): string {
  const inert = document.createElement("template").content.ownerDocument;
  const template = inert.createElement("template");
  template.innerHTML = textHtmlSource(codec, node, codec.definitions.get("core/button")!);
  const appearance = template.content.firstElementChild!;
  const authorClasses = text(node.attrs.className).split(/\s+/);
  const outer = [...appearance.classList].filter(
    (name) =>
      name === "has-custom-css" ||
      /^is-style-(?:fill|outline)$/.test(name) ||
      authorClasses.includes(name),
  );
  const wrapper = inert.createElement("div");
  wrapper.className = [WRAPPER_CLASS, ...outer].join(" ");
  const anchor = inert.createElement("a");
  anchor.className = [
    "wp-block-button__link",
    ...[...appearance.classList].filter((name) => !outer.includes(name)),
    "wp-element-button",
  ]
    .filter(Boolean)
    .join(" ");
  if (appearance.hasAttribute("style"))
    anchor.setAttribute("style", appearance.getAttribute("style")!);
  const url = text(node.attrs.url);
  // 空按钮与 WP 一致省略 href，不把空地址变成额外的保存设置。
  if (url) anchor.setAttribute("href", url);
  const target = text(node.attrs.target);
  if (target && target !== "_self") {
    anchor.setAttribute("target", target);
    // rel 没有独立模型字段，与前台 ButtonBlock 的安全输出策略一致。
    if (target === "_blank") anchor.setAttribute("rel", "noopener");
  }
  anchor.innerHTML = appearance.innerHTML;
  wrapper.appendChild(anchor);
  return wrapper.outerHTML;
}

/** 正文、地址和外观一次往返；身份、绑定及未投影的扩展继续由原节点持有。 */
export function parseButtonHtml(codec: Codec, node: PmNode, root: Element): PmNode | null {
  if (
    root.localName !== "div" ||
    !onlyAttributes(root, ["class"]) ||
    !root.classList.contains(WRAPPER_CLASS)
  )
    return null;
  const children = structuralChildren(root);
  if (!children || children.length !== 1) return null;
  const anchor = children[0]!;
  if (
    anchor.localName !== "a" ||
    !onlyAttributes(anchor, ["class", "href", "target", "rel", "style"]) ||
    !LINK_CLASS.split(" ").every((name) => anchor.classList.contains(name)) ||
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

  const projection = root.ownerDocument.createElement("p");
  const names = (element: Element) =>
    (element.getAttribute("class") ?? "").trim().split(/\s+/).filter(Boolean);
  const outer = names(root);
  const inner = names(anchor);
  if (new Set(outer).size !== outer.length || new Set(inner).size !== inner.length) return null;
  const classes = [
    ...outer.filter((name) => name !== WRAPPER_CLASS),
    ...inner.filter((name) => !LINK_CLASS.split(" ").includes(name)),
  ];
  if (classes.length) projection.setAttribute("class", classes.join(" "));
  // 即使清空全部外观，保留一个空 class 让投影解析器明确执行清除。
  else projection.setAttribute("class", "");
  if (anchor.hasAttribute("style")) projection.setAttribute("style", anchor.getAttribute("style")!);
  projection.innerHTML = anchor.innerHTML;
  const parsed = parseTextHtml(codec, node, projection, codec.definitions.get("core/button")!);
  if (!parsed) return null;
  const attrs = { ...parsed.attrs };
  if (url !== text(node.attrs.url)) attrs.url = url;
  if (target !== (text(node.attrs.target) || "_self")) attrs.target = target;
  try {
    return node.type.createChecked(attrs, parsed.content, node.marks);
  } catch {
    return null;
  }
}
