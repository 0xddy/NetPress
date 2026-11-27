/** 图片和表格源码只接受区块模型能表达的结构。 */
import { inlineMathAttrs } from "../schema/inline-math";
import { footnoteAttrs } from "../schema/footnote";

/** 图片不贡献文字，公式按作者 LaTeX 源码贡献文字。 */
export function inlineLiteralText(node: Node): string {
  if (node instanceof Element && node.localName === "sup" && node.hasAttribute("data-fn"))
    return String(footnoteAttrs(node)?.number ?? "");
  if (node.nodeType === Node.TEXT_NODE) return node.textContent ?? "";
  if (node instanceof Element && node.localName === "math")
    return inlineMathAttrs(node)?.latex ?? "";
  if (node instanceof Element && node.localName === "img") return "";
  return Array.from(node.childNodes).map(inlineLiteralText).join("");
}
export function safeInlineImageSource(value: unknown): value is string {
  if (
    typeof value !== "string" ||
    !value ||
    value.length > 4096 ||
    value !== value.trim() ||
    /[\p{Cc}\\"<>]/u.test(value)
  )
    return false;
  if (value.startsWith("/")) return !value.startsWith("//");
  try {
    const url = new URL(value);
    return (
      ["http:", "https:"].includes(url.protocol) && !!url.hostname && !url.username && !url.password
    );
  } catch {
    return false;
  }
}

/** 与 SDK InlineImage.Width 相同，只取正数像素宽度，丢弃其它声明。 */
export function inlineImageWidth(style: unknown): string | null {
  if (typeof style !== "string" || style.length > 4096) return null;
  const match = /(?:^|;)\s*width\s*:\s*([1-9][0-9]{0,8}(?:\.[0-9]{1,4})?)px\s*(?=;|$)/i.exec(style);
  return match ? `${match[1]}px` : null;
}

export function inlineImageAttrs(
  element: Element,
): { src: string; alt: string; className: string; style: string } | null {
  const src = element.getAttribute("src");
  if (!safeInlineImageSource(src)) return null;
  const classes = element.getAttribute("class") ?? "";
  const className =
    classes.length <= 4096
      ? (/(?:^|\s)(wp-image-[1-9][0-9]*)(?=\s|$)/.exec(classes)?.[1] ?? "")
      : "";
  const width = inlineImageWidth(element.getAttribute("style"));
  return {
    src,
    alt: element.getAttribute("alt") ?? "",
    className,
    style: width ? `width: ${width};` : "",
  };
}

const SAFE_DATA_IMAGE = /^data:image\/(?:png|jpeg|jpg|gif|webp|avif);base64,/i;

export function safeAddress(value: string | null, link = false, dataImage = false): boolean {
  if (!value?.trim() || /\p{Cc}/u.test(value) || value.includes("\\")) return false;
  if (dataImage && SAFE_DATA_IMAGE.test(value.trim())) return true;
  try {
    const protocol = new URL(value, "https://netpress.invalid/").protocol;
    return (
      ["http:", "https:"].includes(protocol) || (link && ["mailto:", "tel:"].includes(protocol))
    );
  } catch {
    return false;
  }
}

/** 忽略缩进，拒绝额外正文、注释及其他非元素节点。 */
export function structuralChildren(node: Element): Element[] | null {
  if (
    Array.from(node.childNodes).some(
      (child) =>
        child.nodeType !== Node.ELEMENT_NODE &&
        !(child.nodeType === Node.TEXT_NODE && /^[\t\n\f\r ]*$/.test(child.textContent ?? "")),
    )
  )
    return null;
  return Array.from(node.children);
}

export function onlyAttributes(node: Element, allowed: readonly string[]): boolean {
  return node.getAttributeNames().every((name) => allowed.includes(name));
}

export function supportedInline(node: Node): boolean {
  if (node.nodeType === Node.TEXT_NODE) return true;
  if (node.nodeType !== Node.ELEMENT_NODE) return false;
  const element = node as Element;
  if (element.localName === "sup" && element.hasAttribute("data-fn"))
    return !!footnoteAttrs(element);
  if (element.localName === "math") return !!inlineMathAttrs(element);
  if (element.localName === "img")
    return onlyAttributes(element, ["src", "alt", "class", "style"]) && !!inlineImageAttrs(element);
  if (element.localName === "a") {
    const href = element.getAttribute("href");
    if (!safeAddress(href, true)) return false;
    if (element.hasAttribute("target") && element.getAttribute("target") !== "_blank") return false;
    if (
      element.hasAttribute("rel") &&
      !/^[a-z][a-z0-9-]*(?:\s+[a-z][a-z0-9-]*)*$/i.test(element.getAttribute("rel") ?? "")
    )
      return false;
    if (
      !element.getAttributeNames().every((key) => ["href", "title", "target", "rel"].includes(key))
    )
      return false;
  } else if (element.localName === "bdo") {
    if (
      !onlyAttributes(element, ["lang", "dir"]) ||
      (element.hasAttribute("dir") && !["ltr", "rtl"].includes(element.getAttribute("dir")!))
    )
      return false;
  } else if (element.localName === "abbr") {
    if (!onlyAttributes(element, ["title"])) return false;
  } else if (element.localName === "time") {
    if (!onlyAttributes(element, ["datetime"])) return false;
  } else if (
    ![
      "strong",
      "b",
      "em",
      "i",
      "u",
      "s",
      "del",
      "code",
      "mark",
      "kbd",
      "sub",
      "sup",
      "br",
    ].includes(element.localName) ||
    element.attributes.length
  ) {
    return false;
  }
  return Array.from(element.childNodes).every(supportedInline);
}
