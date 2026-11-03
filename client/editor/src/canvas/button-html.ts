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
  if (appearance.hasAttribute("id")) wrapper.setAttribute("id", appearance.getAttribute("id")!);
  const isButton = node.attrs.tagName === "button";
  const anchor = inert.createElement(isButton ? "button" : "a");
  if (isButton)
    anchor.setAttribute(
      "type",
      ["submit", "reset"].includes(node.attrs.type) ? node.attrs.type : "button",
    );
  if (typeof node.attrs.title === "string") anchor.setAttribute("title", node.attrs.title);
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
  if (!isButton && url) anchor.setAttribute("href", url);
  // 源码展示作者的回退值，前台为新窗口追加的安全关系不能写回正文。
  if (!isButton && typeof node.attrs.target === "string")
    anchor.setAttribute("target", node.attrs.target);
  if (!isButton && typeof node.attrs.rel === "string") anchor.setAttribute("rel", node.attrs.rel);
  anchor.innerHTML = appearance.innerHTML;
  wrapper.appendChild(anchor);
  return wrapper.outerHTML;
}

/** 正文、地址和外观一次往返；身份、绑定及未投影的扩展继续由原节点持有。 */
export function parseButtonHtml(codec: Codec, node: PmNode, root: Element): PmNode | null {
  if (
    root.localName !== "div" ||
    !onlyAttributes(root, ["class", "id"]) ||
    !root.classList.contains(WRAPPER_CLASS)
  )
    return null;
  const children = structuralChildren(root);
  if (!children || children.length !== 1) return null;
  const anchor = children[0]!;
  if (
    !["a", "button"].includes(anchor.localName) ||
    !onlyAttributes(
      anchor,
      anchor.localName === "button"
        ? ["class", "type", "title", "style"]
        : ["class", "href", "target", "rel", "title", "style"],
    ) ||
    !LINK_CLASS.split(" ").every((name) => anchor.classList.contains(name)) ||
    !Array.from(anchor.childNodes).every(buttonInline)
  )
    return null;

  const isButton = anchor.localName === "button";
  const buttonType = anchor.getAttribute("type") ?? "button";
  if (isButton && !["button", "submit", "reset"].includes(buttonType)) return null;
  const url = anchor.getAttribute("href") ?? "";
  if (url !== "" && !safeAddress(url, true)) return null;
  const target = anchor.getAttribute("target");
  const rel = anchor.getAttribute("rel");
  const tokens = (rel?.trim().split(/[\t\n\f\r ]+/) ?? []).filter(Boolean);
  if (tokens.some((token) => !/^[a-z][a-z0-9-]*$/i.test(token))) return null;
  if (target?.toLowerCase() === "_blank") {
    // 与行内链接共用令牌语法；新窗口不允许作者显式授予 opener。
    const lowered = tokens.map((token) => token.toLowerCase());
    if (lowered.includes("opener") || new Set(lowered).size !== lowered.length) return null;
  }

  const projection = root.ownerDocument.createElement("p");
  if (root.hasAttribute("id")) projection.setAttribute("id", root.getAttribute("id")!);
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
  const attrs: Record<string, unknown> = {
    ...parsed.attrs,
    tagName: isButton ? "button" : "a",
    type: isButton ? buttonType : node.attrs.type,
    title: anchor.getAttribute("title"),
  };
  if (!isButton && url !== text(node.attrs.url)) attrs.url = url;
  if (!isButton && target !== node.attrs.target) attrs.target = target;
  if (!isButton && rel !== node.attrs.rel) attrs.rel = rel;
  try {
    return node.type.createChecked(attrs, parsed.content, node.marks);
  } catch {
    return null;
  }
}
