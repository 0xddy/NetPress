/** WordPress 列表编号与经典 HTML 的 type 记号。 */
export const LIST_STYLES = [
  "decimal",
  "upper-alpha",
  "lower-alpha",
  "upper-roman",
  "lower-roman",
] as const;
const htmlTypes = new Map([
  ["1", "decimal"],
  ["A", "upper-alpha"],
  ["a", "lower-alpha"],
  ["I", "upper-roman"],
  ["i", "lower-roman"],
]);

export function listStart(value: string | null): number | null {
  if (!value || !/^[+-]?\d+$/.test(value.trim())) return null;
  const number = Number(value);
  return Number.isInteger(number) && number >= -2147483648 && number <= 2147483647 ? number : null;
}

export function listNumberStyle(value: unknown): string | null {
  return typeof value === "string" && LIST_STYLES.some((style) => style === value) ? value : null;
}

export function listDomAttrs(element: HTMLElement) {
  return {
    ordered: element.localName === "ol",
    start: listStart(element.getAttribute("start")),
    reversed: element.hasAttribute("reversed"),
    type:
      listNumberStyle(element.style.listStyleType) ??
      listNumberStyle(element.getAttribute("data-np-list-type")) ??
      htmlTypes.get(element.getAttribute("type") ?? "") ??
      null,
  };
}
