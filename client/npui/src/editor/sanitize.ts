// 行内 HTML 清洗。区块里的富文本只允许 strong / em / a / code / br（与 CoreBlockRenderer 的受限行内 HTML 一致）。
// 别的标签一律脱壳（只留里面的文字），script / style 这类连文字一起扔；a 只留 href（协议受限）与 title。
// 用 <template> 解析，内容不进文档、不执行脚本、不发请求。

/** 留下的标签。 */
const ALLOWED = new Set(["STRONG", "EM", "A", "CODE", "BR"]);

/** 整个扔掉（连里面的文字）的标签。 */
const DROPPED = new Set(["SCRIPT", "STYLE", "TEMPLATE", "NOSCRIPT", "IFRAME", "OBJECT", "EMBED", "SVG", "MATH"]);

/** 脱壳时前后补一个空格的块级标签（粘贴多段文字时不会粘成一团）。 */
const BLOCKISH = new Set(["P", "DIV", "LI", "TR", "H1", "H2", "H3", "H4", "H5", "H6", "BLOCKQUOTE", "PRE", "SECTION", "ARTICLE"]);

/** a 上留下的属性。 */
const LINK_ATTRS = new Set(["href", "title"]);

function safeHref(value: string): string | null {
  const href = value.trim();
  if (href.length === 0) {
    return null;
  }

  if (/^(?:https?:|mailto:|tel:)/i.test(href)) {
    return href;
  }

  if (/^[/#?]/.test(href)) {
    return href;
  }

  // 还带协议的（javascript:、data: …）一律丢；其余当相对路径
  return /^[a-z][a-z0-9+.-]*:/i.test(href) ? null : href;
}

function unwrap(element: Element, spaced: boolean): void {
  const parent = element.parentNode;
  if (parent === null) {
    return;
  }

  if (spaced) {
    parent.insertBefore(element.ownerDocument.createTextNode(" "), element);
  }

  while (element.firstChild !== null) {
    parent.insertBefore(element.firstChild, element);
  }

  if (spaced) {
    parent.insertBefore(element.ownerDocument.createTextNode(" "), element);
  }

  parent.removeChild(element);
}

function cleanLink(element: Element): void {
  for (const name of [...element.getAttributeNames()]) {
    if (!LINK_ATTRS.has(name)) {
      element.removeAttribute(name);
    }
  }

  const href = element.getAttribute("href");
  const safe = href === null ? null : safeHref(href);
  if (safe === null) {
    element.removeAttribute("href");
  } else {
    element.setAttribute("href", safe);
  }
}

function clean(parent: ParentNode): void {
  for (const node of [...parent.childNodes]) {
    if (node.nodeType === Node.TEXT_NODE) {
      // 换行与连续空白并成一个空格（HTML 里本来也是这么显示的）
      node.nodeValue = (node.nodeValue ?? "").replace(/\s+/g, " ");
      continue;
    }

    if (!(node instanceof Element)) {
      // 注释之类：扔掉
      node.parentNode?.removeChild(node);
      continue;
    }

    const tag = node.tagName.toUpperCase();
    if (DROPPED.has(tag)) {
      node.remove();
      continue;
    }

    clean(node);
    if (!ALLOWED.has(tag)) {
      unwrap(node, BLOCKISH.has(tag));
      continue;
    }

    if (tag === "A") {
      cleanLink(node);
      continue;
    }

    for (const name of [...node.getAttributeNames()]) {
      node.removeAttribute(name);
    }
  }
}

/** 把相邻文字里的连续空白再并一次（脱壳时前后补的空格可能撞在一起）。 */
function collapse(parent: ParentNode): void {
  for (const node of parent.childNodes) {
    if (node.nodeType === Node.TEXT_NODE) {
      node.nodeValue = (node.nodeValue ?? "").replace(/\s+/g, " ");
    } else if (node instanceof Element) {
      collapse(node);
    }
  }
}

/** 清洗一段行内 HTML，只留允许的标签。 */
export function sanitizeInline(html: string): string {
  const template = document.createElement("template");
  template.innerHTML = html;
  clean(template.content);
  template.content.normalize();
  collapse(template.content);
  return template.innerHTML.trim();
}

/** 纯文本 → 行内 HTML（转义，换行并成空格）。 */
export function textToInline(text: string): string {
  const host = document.createElement("span");
  host.textContent = text.replace(/\s+/g, " ");
  return host.innerHTML;
}
