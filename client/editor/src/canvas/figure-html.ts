/** 图片和表格源码只接受区块模型能表达的结构。 */
export function safeAddress(value: string | null, link = false): boolean {
  if (!value?.trim() || /\p{Cc}/u.test(value) || value.includes("\\")) return false;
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
