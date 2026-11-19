/** WP 脚注只接受非零 UUID 与正整数编号。 */
export function footnoteId(raw: unknown): string | null {
  return typeof raw === "string" &&
    /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(raw) &&
    !/^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(raw)
    ? raw.toLowerCase()
    : null;
}
export function footnoteAttrs(element: Element): { id: string; number: number } | null {
  const id = footnoteId(element.getAttribute("data-fn"));
  const raw = element.textContent ?? "";
  const number = /^[0-9]+$/.test(raw) ? Number(raw) : 0;
  return id && Number.isSafeInteger(number) && number > 0 && number <= 2147483647
    ? { id, number }
    : null;
}
export interface Footnote {
  readonly id: string;
  readonly content: string;
}
export function footnoteDOM(attrs: { id: string; number: number }): HTMLElement {
  const sup = document.createElement("sup"),
    a = document.createElement("a");
  sup.setAttribute("data-fn", attrs.id);
  sup.className = "fn";
  a.href = `#${attrs.id}`;
  a.id = `${attrs.id}-link`;
  a.textContent = String(attrs.number);
  sup.append(a);
  return sup;
}
export function footnoteNotes(raw: unknown): Footnote[] {
  const seen = new Set<string>();
  return Array.isArray(raw)
    ? raw.flatMap((value) => {
        const id = footnoteId(value?.id);
        if (!id || seen.has(id)) return [];
        seen.add(id);
        return [{ id, content: typeof value.content === "string" ? value.content : "" }];
      })
    : [];
}
