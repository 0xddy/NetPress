/**
 * 粘贴 HTML 的清洗。Word / Google 文档 / 网页复制出来的 HTML 里全是私有标记（MsoNormal、o:p、
 * 一层层无语义的 span 与 div、行内 style），ProseMirror 解析之前先在这里抹掉，只留结构与行内语义。
 * 只做字符串 → 字符串（`transformPastedHTML` 的签名），不碰 schema。
 */
import { cellSpanFromDOM, tableCellAlignmentFromDOM } from "../schema/canvas";
import { listDomAttrs } from "../schema/list";
import { isAnchor } from "../schema/supports";
import { linkRel } from "../schema/link-rel";
import { readImageAnchor } from "../schema/image-link";
import { inlineImageAttrs } from "../canvas/figure-html";
import { inlineMathAttrs, inlineMathDOM } from "../schema/inline-math";
import { footnoteAttrs, footnoteDOM, footnoteId } from "../schema/footnote";
import { mediaTextDomAttrs, mediaTextLayout } from "../schema/media-text";
import { preservePreHtmlNewlines } from "../serialize/clipboard";

/** 每个标签允许留下的属性；其余（style / class / id / lang / dir ……）一律删掉。 */
const KEEP_ATTRIBUTES: Readonly<Record<string, readonly string[]>> = {
  a: ["href", "title", "target", "rel"],
  img: ["src", "alt"],
  button: ["title", "type"],
  ol: ["start", "reversed"],
  ul: ["start", "reversed"],
};

/** 整段删掉的标签（内容也不要）。 */
const NOISE = new Set(["script", "style", "meta", "link", "title", "base", "noscript", "xml"]);

/** 判断 div 里装的是块还是行内。 */
const BLOCK_TAGS = "address,blockquote,div,dl,figure,h1,h2,h3,h4,h5,h6,hr,li,ol,p,pre,table,ul";

/** 结尾的空白文本（不含 &nbsp;：单个 nbsp 是有意义的文字）。 */
const TRAILING_BLANK = /^[\t\n\r ]*$/;

/** 成串的不换行空格（源码里不直接写这个字符）。 */
const NBSP_RUN = new RegExp(`${String.fromCharCode(0xa0)}{2,}`, "g");

/** Word 列表段落开头的项目符号或编号。 */
const WORD_MARKER = /^\s*(?:([0-9]+|[a-zA-Z])[.)]|[·•▪◦‣*\-o§])\s+/;

/** 清洗粘贴来的 HTML。 */
export function cleanPastedHtml(html: string): string {
  if (!html.trim()) return "";
  const body = new DOMParser().parseFromString(html, "text/html").body;
  if (!body) return "";
  removeComments(body);
  removeNoise(body);
  convertInlineTags(body);
  convertStyledSpans(body);
  convertWordLists(body);
  stripAttributes(body);
  unwrapWrappers(body);
  flattenListItems(body);
  dropTrailingBreaks(body);
  removeEmptyBlocks(body);
  collapseNbsp(body);
  preservePreHtmlNewlines(body);
  return body.innerHTML;
}

function elements(root: ParentNode, selector: string): Element[] {
  return [...root.querySelectorAll(selector)];
}

function tagOf(node: Node): string {
  return node.nodeType === Node.ELEMENT_NODE ? (node as Element).tagName.toLowerCase() : "";
}

function isText(node: Node): node is Text {
  return node.nodeType === Node.TEXT_NODE;
}

/** 只有空白（JS 的 `\s` 含 &nbsp;）。 */
function blank(text: string | null): boolean {
  return /^\s*$/.test(text ?? "");
}

/** 剥壳：孩子升到父节点里，自己删掉。 */
function unwrap(element: Element): void {
  const parent = element.parentNode;
  if (!parent) return;
  while (element.firstChild) parent.insertBefore(element.firstChild, element);
  parent.removeChild(element);
}

/** 换标签：属性与孩子照搬（属性随后会按白名单删）。 */
function rename(element: Element, tag: string): Element {
  const next = element.ownerDocument.createElement(tag);
  for (const attribute of [...element.attributes])
    next.setAttribute(attribute.name, attribute.value);
  while (element.firstChild) next.appendChild(element.firstChild);
  element.replaceWith(next);
  return next;
}

function removeComments(root: Element): void {
  const walk = (node: Node): void => {
    for (const child of [...node.childNodes]) {
      if (child.nodeType === Node.COMMENT_NODE) child.parentNode?.removeChild(child);
      else walk(child);
    }
  };
  walk(root);
}

/** script / style / meta ……，以及带命名空间的 Word 标签（o:p、w:sdt、v:shape）。 */
function removeNoise(root: Element): void {
  for (const element of elements(root, "*")) {
    const tag = element.tagName.toLowerCase();
    if (NOISE.has(tag) || tag.includes(":")) element.remove();
  }
}

/** 过时标签换成语义标签；Google 文档拿 `<b style="font-weight:normal">` 当外壳，这种要剥掉。 */
function convertInlineTags(root: Element): void {
  for (const element of elements(root, "b,i,strike")) {
    const style = element.getAttribute("style") ?? "";
    const tag = element.tagName.toLowerCase();
    if (tag === "b" && /(?:^|;)\s*font-weight\s*:\s*(?:normal|lighter|[1-4]00)/i.test(style)) {
      unwrap(element);
      continue;
    }
    if (tag === "i" && /(?:^|;)\s*font-style\s*:\s*normal/i.test(style)) {
      unwrap(element);
      continue;
    }
    rename(element, tag === "b" ? "strong" : tag === "i" ? "em" : "s");
  }
}

/** Google 文档用行内 style 表达粗斜体：span 换成对应的标记标签。 */
function convertStyledSpans(root: Element): void {
  for (const element of elements(root, "span,font")) {
    const style = element.getAttribute("style") ?? "";
    const marks: string[] = [];
    if (/(?:^|;)\s*font-weight\s*:\s*(?:bold|bolder|[6-9]00)/i.test(style)) marks.push("strong");
    if (/(?:^|;)\s*font-style\s*:\s*italic/i.test(style)) marks.push("em");
    if (/(?:^|;)\s*text-decoration[^:]*:[^;]*underline/i.test(style)) marks.push("u");
    if (/(?:^|;)\s*text-decoration[^:]*:[^;]*line-through/i.test(style)) marks.push("s");
    if (marks.length === 0) continue;
    const document_ = element.ownerDocument;
    let inner = document_.createElement(marks[marks.length - 1]!);
    while (element.firstChild) inner.appendChild(element.firstChild);
    for (let index = marks.length - 2; index >= 0; index--) {
      const outer = document_.createElement(marks[index]!);
      outer.appendChild(inner);
      inner = outer;
    }
    element.replaceWith(inner);
  }
}

interface WordItem {
  readonly ordered: boolean;
  readonly start: number;
  /** 项目符号在文本里占的长度。 */
  readonly marker: number;
}

/** Word 的列表段落（class 里有 MsoListParagraph，或 style 里有 mso-list），且文字以符号 / 编号开头。 */
function wordItem(element: Element): WordItem | null {
  if (element.tagName.toLowerCase() !== "p") return null;
  const className = element.getAttribute("class") ?? "";
  const style = element.getAttribute("style") ?? "";
  if (!/MsoList/i.test(className) && !/mso-list\s*:/i.test(style)) return null;
  const match = WORD_MARKER.exec(element.textContent ?? "");
  if (!match) return null;
  const token = match[1];
  const ordered = token !== undefined && /^[0-9]+$/.test(token);
  return { ordered, start: ordered ? Number(token) : 1, marker: match[0].length };
}

/** 从元素开头吃掉 count 个字符（项目符号被几层 span 拆开也能吃干净）。 */
function consumeText(root: Element, count: number): void {
  let left = count;
  const walk = (node: Node): void => {
    if (left <= 0) return;
    if (isText(node)) {
      const text = node.nodeValue ?? "";
      if (text.length <= left) {
        left -= text.length;
        node.parentNode?.removeChild(node);
      } else {
        node.nodeValue = text.slice(left);
        left = 0;
      }
      return;
    }
    for (const child of [...node.childNodes]) walk(child);
  };
  walk(root);
}

/** 连着的 Word 列表段落合成一个 ul / ol。 */
function convertWordLists(root: Element): void {
  const handled = new Set<Element>();
  for (const paragraph of elements(root, "p")) {
    if (handled.has(paragraph)) continue;
    const first = wordItem(paragraph);
    if (!first) continue;
    const run: { element: Element; item: WordItem }[] = [{ element: paragraph, item: first }];
    let next = paragraph.nextElementSibling;
    while (next) {
      const item = wordItem(next);
      if (!item || item.ordered !== first.ordered) break;
      run.push({ element: next, item });
      handled.add(next);
      next = next.nextElementSibling;
    }
    const list = paragraph.ownerDocument.createElement(first.ordered ? "ol" : "ul");
    if (first.ordered && first.start !== 1) list.setAttribute("start", String(first.start));
    for (const { element, item } of run) {
      consumeText(element, item.marker);
      const listItem = paragraph.ownerDocument.createElement("li");
      while (element.firstChild) listItem.appendChild(element.firstChild);
      list.appendChild(listItem);
    }
    paragraph.replaceWith(list);
    for (const entry of run.slice(1)) entry.element.remove();
  }
}

/** 地址只留 http(s) / mailto / data:image 与相对地址。 */
function safeUrl(value: string): boolean {
  const url = value.trim();
  if (url === "") return false;
  const scheme = /^([a-zA-Z][a-zA-Z0-9+.-]*):/.exec(url);
  if (!scheme) return true;
  const name = scheme[1]!.toLowerCase();
  if (name === "http" || name === "https" || name === "mailto") return true;
  return name === "data" && /^data:image\//i.test(url);
}

function mediaTextRoles(root: Element) {
  const roles = new Map<
    Element,
    { role: "root" | "media" | "content" | "figure"; attrs: Record<string, unknown> }
  >();
  for (const wrapper of elements(
    root,
    "div:is(.wp-block-media-text,.np-media-text,.npe-media-text)",
  )) {
    const content = [...wrapper.children].find((child) =>
      child.matches("div:is(.wp-block-media-text__content,.np-media-text__content)"),
    );
    const figure = [...wrapper.children].find((child) =>
      child.matches("figure:is(.wp-block-media-text__media,.np-media-text__media)"),
    );
    if (!content || !figure) continue;
    const attrs = mediaTextDomAttrs(wrapper as HTMLElement);
    roles.set(wrapper, { role: "root", attrs });
    roles.set(content, { role: "content", attrs });
    roles.set(figure, { role: "figure", attrs });
    const media = figure.querySelector("img,video");
    if (media) roles.set(media, { role: "media", attrs });
  }
  return roles;
}

function stripAttributes(root: Element): void {
  const mediaText = mediaTextRoles(root);
  const protectedNodes = new Set<Element>();
  for (const element of elements(root, "*")) {
    if (protectedNodes.has(element)) continue;
    if (!root.contains(element)) continue;
    if (element.matches("ol.wp-block-footnotes")) {
      for (const attr of [...element.attributes]) element.removeAttribute(attr.name);
      element.className = "wp-block-footnotes";
      for (const li of Array.from(element.children)) {
        const body = li.querySelector(":scope > span[id]");
        const id = footnoteId(body?.id);
        if (!body || !id) {
          li.remove();
          continue;
        }
        const text = document.createElement("span"),
          back = document.createElement("a");
        text.id = id;
        text.innerHTML = cleanPastedHtml(body.innerHTML);
        back.href = `#${id}-link`;
        back.textContent = "↩︎";
        for (const attr of [...li.attributes]) li.removeAttribute(attr.name);
        li.replaceChildren(text, document.createTextNode(" "), back);
      }
      for (const child of element.querySelectorAll("*")) protectedNodes.add(child);
      continue;
    }
    if (element.localName === "sup" && element.hasAttribute("data-fn")) {
      const attrs = footnoteAttrs(element);
      if (attrs) element.replaceWith(footnoteDOM(attrs));
      else element.remove();
      continue;
    }
    if (element.localName === "math") {
      const attrs = inlineMathAttrs(element);
      if (attrs) element.replaceWith(inlineMathDOM(attrs));
      else element.remove();
      continue;
    }
    if (element.localName === "img") {
      const attrs = inlineImageAttrs(element);
      if (!attrs) {
        element.remove();
        continue;
      }
      for (const attribute of [...element.attributes]) element.removeAttribute(attribute.name);
      if (attrs.className) element.setAttribute("class", attrs.className);
      if (attrs.style) element.setAttribute("style", attrs.style);
      element.setAttribute("src", attrs.src);
      element.setAttribute("alt", attrs.alt);
      const media = mediaText.get(element);
      if (media) {
        if (
          typeof media.attrs.mediaId === "number" &&
          Number.isSafeInteger(media.attrs.mediaId) &&
          media.attrs.mediaId > 0
        )
          element.classList.add(`wp-image-${media.attrs.mediaId}`);
        if (media.attrs.imageFill)
          element.setAttribute("style", `object-position:${mediaTextLayout(media.attrs).point}`);
      }
      continue;
    }
    const media = mediaText.get(element);
    if (media?.role === "media" && element.localName === "video") {
      const source = element.getAttribute("src");
      for (const attribute of [...element.attributes]) element.removeAttribute(attribute.name);
      if (source && safeUrl(source)) element.setAttribute("src", source);
      element.setAttribute("controls", "");
      continue;
    }
    const isCell = ["td", "th"].includes(element.tagName.toLowerCase());
    const list =
      element.localName === "ol" || element.localName === "ul"
        ? listDomAttrs(element as HTMLElement)
        : null;
    const align = isCell ? tableCellAlignmentFromDOM(element as HTMLElement) : null;
    const span = isCell ? cellSpanFromDOM(element as HTMLElement) : null;
    const preKind = element.localName === "pre"
      ? element.matches(".wp-block-verse,.np-block-verse") ? "np-block-verse"
        : element.matches(".wp-block-preformatted,.np-block-preformatted") ? "np-block-preformatted" : null
      : null;
    const preAnchor = preKind ? element.getAttribute("id") : null;
    const preAlign = preKind === "np-block-verse" ? ["left", "center", "right"].find((value) => element.classList.contains(`has-text-align-${value}`)) : null;
    const language =
      element.localName === "pre"
        ? (element.getAttribute("data-language") ??
          Array.from(element.querySelector("code")?.classList ?? [])
            .find((name) => name.startsWith("language-"))
            ?.slice(9))
        : null;
    const imageLink =
      element.matches("figure > a") &&
      element.childElementCount === 1 &&
      element.firstElementChild?.localName === "img"
        ? readImageAnchor(element)
        : null;
    // 只保留已知按钮结构类，不能让网页粘贴附带任意作者样式或事件。
    const buttonClass = [...element.classList].filter((name) =>
      [
        "wp-block-buttons",
        "np-block-buttons",
        "npe-buttons",
        "wp-block-button",
        "np-button-box",
        "wp-block-button__link",
        "wp-element-button",
        "np-block-button",
        "npe-button",
      ].includes(name),
    );
    const buttonAnchor = element.matches(
      "div:is(.wp-block-button,.np-button-box,.np-block-button-box)",
    )
      ? element.getAttribute("id")
      : null;
    const keep = KEEP_ATTRIBUTES[element.tagName.toLowerCase()] ?? [];
    for (const attribute of [...element.attributes]) {
      const name = attribute.name.toLowerCase();
      if (!keep.includes(name) && !(imageLink && name === "class"))
        element.removeAttribute(attribute.name);
      else if ((name === "href" || name === "src") && !safeUrl(attribute.value))
        element.removeAttribute(attribute.name);
    }
    if (buttonClass.length) element.setAttribute("class", buttonClass.join(" "));
    if (preKind) element.setAttribute("class", preKind + (preAlign ? ` has-text-align-${preAlign}` : ""));
    if (preAnchor && isAnchor(preAnchor)) element.setAttribute("id", preAnchor);
    if (buttonAnchor && isAnchor(buttonAnchor)) element.setAttribute("id", buttonAnchor);
    if (
      element.localName === "button" &&
      !["button", "submit", "reset"].includes(element.getAttribute("type") ?? "")
    )
      element.setAttribute("type", "button");
    if (element.localName === "a") {
      const newTab = element.getAttribute("target") === "_blank";
      if (!newTab) element.removeAttribute("target");
      const rel = imageLink ? imageLink.rel : linkRel(element.getAttribute("rel"), newTab);
      if (rel) element.setAttribute("rel", rel);
      else element.removeAttribute("rel");
    }
    if (list) {
      if (list.start === null) element.removeAttribute("start");
      else element.setAttribute("start", String(list.start));
      if (list.type) element.setAttribute("data-np-list-type", list.type);
    }
    if (language && /^[A-Za-z0-9_+#.-]+$/.test(language))
      element.setAttribute("data-language", language);
    if (align) element.setAttribute("class", `has-text-align-${align}`);
    if (span?.colspan) element.setAttribute("colspan", String(span.colspan));
    if (span?.rowspan) element.setAttribute("rowspan", String(span.rowspan));
    if (media?.role === "root") {
      const layout = mediaTextLayout(media.attrs);
      element.setAttribute("class", layout.classes);
      element.setAttribute("style", `grid-template-columns:${layout.columns}`);
    } else if (media?.role === "content" || media?.role === "figure") {
      element.setAttribute(
        "class",
        media.role === "content" ? "np-media-text__content" : "np-media-text__media",
      );
    }
  }
}

/** span / font 一律剥掉；div 装着块就剥掉，只装行内就当段落，空的删掉。 */
function unwrapWrappers(root: Element): void {
  // 倒序：里层先处理完，外层再判断自己装的是块还是行内
  for (const element of elements(root, "span,font,div").reverse()) {
    if (
      element.closest("ol.wp-block-footnotes") ||
      element.matches(
        ".wp-block-buttons,.np-block-buttons,.npe-buttons,.wp-block-button,.np-button-box,.np-block-button,.npe-button,.np-media-text,.np-media-text__content",
      )
    )
      continue;
    if (element.tagName.toLowerCase() !== "div") {
      unwrap(element);
      continue;
    }
    if (element.querySelector(BLOCK_TAGS)) unwrap(element);
    else if (blank(element.textContent) && !element.querySelector("img,math,br,hr"))
      element.remove();
    else rename(element, "p");
  }
}

/** 列表项里的段落拍平（列表项的内容模型是「一段文字 + 嵌套列表」）。 */
function flattenListItems(root: Element): void {
  for (const listItem of elements(root, "li")) {
    const paragraphs = [...listItem.children].filter((child) => tagOf(child) === "p");
    paragraphs.forEach((paragraph, index) => {
      if (index > 0)
        paragraph.parentNode?.insertBefore(paragraph.ownerDocument.createElement("br"), paragraph);
      unwrap(paragraph);
    });
  }
}

/** 段落结尾的 <br> 串删掉。 */
function dropTrailingBreaks(root: Element): void {
  for (const block of elements(root, "p,li,h1,h2,h3,h4,h5,h6,blockquote,td,th")) {
    let last: ChildNode | null = block.lastChild;
    while (last) {
      if (isText(last) && TRAILING_BLANK.test(last.nodeValue ?? "")) {
        const previous: ChildNode | null = last.previousSibling;
        last.remove();
        last = previous;
        continue;
      }
      if (tagOf(last) === "br") {
        const previous: ChildNode | null = last.previousSibling;
        last.remove();
        last = previous;
        continue;
      }
      break;
    }
  }
}

/** 空段落（Word 的 `<p><o:p>&nbsp;</o:p></p>`）与空列表删掉。 */
function removeEmptyBlocks(root: Element): void {
  for (const block of elements(root, "p,h1,h2,h3,h4,h5,h6")) {
    if (blank(block.textContent) && !block.querySelector("img,math,br,hr")) block.remove();
  }
  for (const list of elements(root, "ul,ol")) {
    if (!list.querySelector("li") && !list.matches("ol.wp-block-footnotes")) list.remove();
  }
}

/** 成串的 &nbsp;（Word 用它缩进）收成一个空格；pre 里的空白不动。 */
function collapseNbsp(root: Element): void {
  const walk = (node: Node): void => {
    if (isText(node)) {
      const value = node.nodeValue ?? "";
      const collapsed = value.replace(NBSP_RUN, " ");
      if (collapsed !== value) node.nodeValue = collapsed;
      return;
    }
    if (tagOf(node) === "pre") return;
    for (const child of [...node.childNodes]) walk(child);
  };
  walk(root);
}
