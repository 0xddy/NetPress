import type { Node as PmNode } from "prosemirror-model";
import { TABLE_CELL, TABLE_ROW, tableCellAlignment, tableFooterCount, tableHeaderRows } from "../schema/canvas";
import { parseInline, serializeInline } from "../serialize/inline";
import type { Codec } from "../serialize/json";
import { onlyAttributes, structuralChildren, supportedInline } from "./figure-html";

// 在建立节点前验证逻辑矩阵，避免 TableMap 按恶意跨度分配巨大数组。
const MAX_ROWS = 1000;
const MAX_COLUMNS = 1000;
const MAX_SLOTS = 100_000;
export const MAX_TABLE_HTML_LENGTH = 1_000_000;

/** 表格源码仅表达正文；外观与区块身份仍由节点属性持有。 */
export function tableHtmlSource(codec: Codec, node: PmNode): string {
  const rows: string[] = [];
  const headers = tableHeaderRows(node);
  node.forEach((row, _offset, index) => {
    const tag = index < headers ? "th" : "td";
    const cells: string[] = [];
    row.forEach((cell) => {
      const align = tableCellAlignment(cell.attrs.align);
      const attributes = [
        align ? ` class="has-text-align-${align}"` : "",
        cell.attrs.colspan > 1 ? ` colspan="${cell.attrs.colspan}"` : "",
        cell.attrs.rowspan > 1 ? ` rowspan="${cell.attrs.rowspan}"` : "",
      ].join("");
      cells.push(`<${tag}${attributes}>${serializeInline(codec.schema, cell.content)}</${tag}>`);
    });
    rows.push(`<tr>${cells.join("")}</tr>`);
  });
  const footerCount = tableFooterCount(node.attrs.footerRowCount, node.childCount, headers);
  const foot = footerCount ? `<tfoot>${rows.splice(rows.length - footerCount).join("")}</tfoot>` : "";
  const head = headers ? `<thead>${rows.splice(0, headers).join("")}</thead>` : "";
  // 说明保持原始富文本值；这里拼接字符串，不把它放入会加载资源的活动 DOM。
  const caption = typeof node.attrs.caption === "string" ? node.attrs.caption : "";
  return `<figure><table>${head}<tbody>${rows.join("")}</tbody>${foot}</table>${caption ? `<figcaption>${caption}</figcaption>` : ""}</figure>`;
}

function span(element: Element, name: "colspan" | "rowspan", maximum: number): number | null {
  const raw = element.getAttribute(name);
  if (raw === null) return 1;
  if (!/^[1-9]\d*$/.test(raw)) return null;
  const value = Number(raw);
  return Number.isSafeInteger(value) && value <= maximum ? value : null;
}

interface Cell {
  readonly element: Element;
  readonly align: ReturnType<typeof tableCellAlignment>;
  readonly colspan: number;
  readonly rowspan: number;
}

function readCell(element: Element, tag: string, remaining: number): Cell | null {
  if (
    element.localName !== tag ||
    !onlyAttributes(element, ["class", "data-align", "colspan", "rowspan"]) ||
    !Array.from(element.childNodes).every(supportedInline)
  )
    return null;
  const className = element.getAttribute("class");
  if (className !== null && !/^has-text-align-(left|center|right)$/.test(className)) return null;
  const classAlign = className
    ? tableCellAlignment(className.slice("has-text-align-".length))
    : null;
  const rawAlign = element.getAttribute("data-align");
  const dataAlign = tableCellAlignment(rawAlign);
  if (
    (rawAlign !== null && dataAlign === null) ||
    (classAlign && dataAlign && classAlign !== dataAlign)
  )
    return null;
  const colspan = span(element, "colspan", MAX_COLUMNS);
  const rowspan = span(element, "rowspan", remaining);
  return colspan && rowspan ? { element, align: classAlign ?? dataAlign, colspan, rowspan } : null;
}

/** 逐行扫描跨度，只保留每列被覆盖到哪一行，不分配二维空矩阵。 */
function rectangular(rows: readonly (readonly Cell[])[]): boolean {
  const occupiedUntil = new Uint32Array(MAX_COLUMNS);
  let width = 0;
  for (let r = 0; r < rows.length; r++) {
    let column = 0;
    for (const cell of rows[r]!) {
      while (column < MAX_COLUMNS && occupiedUntil[column]! > r) column++;
      const end = column + cell.colspan;
      if (end > MAX_COLUMNS || (r > 0 && end > width)) return false;
      for (let c = column; c < end; c++) {
        if (occupiedUntil[c]! > r) return false;
        occupiedUntil[c] = r + cell.rowspan;
      }
      column = end;
    }
    if (r === 0) {
      width = column;
      if (width === 0 || width * rows.length > MAX_SLOTS) return false;
    }
    for (let c = 0; c < width; c++) if (occupiedUntil[c]! <= r) return false;
  }
  return width > 0;
}

/** 严格解析模型能表达的表头、矩形格网及说明；不修补或丢弃额外内容。 */
export function parseTableHtml(codec: Codec, node: PmNode, root: Element): PmNode | null {
  if (root.localName !== "figure" || root.attributes.length) return null;
  const children = structuralChildren(root);
  if (!children || children.length < 1 || children.length > 2) return null;
  const table = children[0]!;
  const caption = children[1];
  if (
    table.localName !== "table" ||
    table.attributes.length ||
    (caption &&
      (caption.localName !== "figcaption" ||
        caption.attributes.length ||
        !Array.from(caption.childNodes).every(supportedInline)))
  )
    return null;
  const sections = structuralChildren(table);
  if (!sections || sections.length < 1 || sections.length > 3) return null;
  const hasHeader = sections[0]!.localName === "thead";
  const hasFooter = sections.at(-1)!.localName === "tfoot";
  if (sections.length !== (hasHeader ? 2 : 1) + (hasFooter ? 1 : 0)) return null;
  const body = sections[hasHeader ? 1 : 0]!;
  if (body.localName !== "tbody" || body.attributes.length) return null;
  const bodyRows = structuralChildren(body);
  if (!bodyRows) return null;
  let headerRows: Element[] = [];
  if (hasHeader) {
    const head = sections[0]!;
    const content = structuralChildren(head);
    if (head.attributes.length || !content?.length) return null;
    headerRows = content;
  }
  const footer = hasFooter ? sections.at(-1)! : null;
  const footerRows = footer ? structuralChildren(footer) : [];
  if (!footerRows || (footer && (footer.attributes.length || footerRows.length === 0))) return null;
  const elements = [...headerRows, ...bodyRows, ...footerRows];
  if (elements.length === 0 || elements.length > MAX_ROWS) return null;
  const rows: Cell[][] = [];
  for (let r = 0; r < elements.length; r++) {
    const element = elements[r]!;
    if (element.localName !== "tr" || element.attributes.length) return null;
    const cells = structuralChildren(element);
    if (!cells || cells.length > MAX_COLUMNS) return null;
    const header = r < headerRows.length;
    const sectionEnd = header ? headerRows.length :
      r < headerRows.length + bodyRows.length ? headerRows.length + bodyRows.length : elements.length;
    const row: Cell[] = [];
    for (const element of cells) {
      const cell = readCell(element, header ? "th" : "td", sectionEnd - r);
      if (!cell) return null;
      row.push(cell);
    }
    rows.push(row);
  }
  if (!rectangular(rows)) return null;
  const cellType = codec.schema.nodes[TABLE_CELL];
  const rowType = codec.schema.nodes[TABLE_ROW];
  if (!cellType || !rowType) return null;
  const shell = cellType.create();
  const attrs: Record<string, unknown> = {
    ...node.attrs, hasHeader, headerRowCount: headerRows.length > 1 ? headerRows.length : 0,
    footerRowCount: footerRows.length,
  };
  // 比较惰性 DOM 的规范值，实体及引号的正常化不应重写未编辑的说明。
  const original = document.createElement("template");
  original.innerHTML = typeof node.attrs.caption === "string" ? node.attrs.caption : "";
  const nextCaption = caption?.innerHTML ?? "";
  if (nextCaption !== original.innerHTML)
    attrs.caption = serializeInline(
      codec.schema,
      parseInline(codec.schema, nextCaption, shell, true),
    );
  return node.type.createChecked(
    attrs,
    rows.map((row) =>
      rowType.createChecked(
        null,
        row.map((cell) =>
          cellType.createChecked(
            { align: cell.align, colspan: cell.colspan, rowspan: cell.rowspan },
            parseInline(codec.schema, cell.element.innerHTML, shell, true),
          ),
        ),
      ),
    ),
    node.marks,
  );
}
