/**
 * 画布侧的内容模型：存储里是属性、画布里却要能就地编辑的那部分。
 * 区块定义（服务端）不变——这里只是编辑器把哪些属性「展开」成节点内容的约定，`serialize/json.ts` 按它往返：
 * - caption：图片 / 图集的说明（E3「说明文字就地编辑」）——节点内容是行内文字，画成 figcaption；
 * - table：表格的 rows（`[{ cells: [richtext] }]`）——节点内容是行节点，行里是格节点，格里是行内文字。
 * 其余区块按定义走（原子就是原子，容器就是容器）。
 */
import type { BlockDefinition } from "./definitions";

export type CanvasModel =
  | { readonly kind: "default" }
  | { readonly kind: "caption"; readonly attribute: string }
  | { readonly kind: "gallery"; readonly attribute: "caption" }
  | { readonly kind: "playlist"; readonly attribute: "caption" }
  | { readonly kind: "file"; readonly attribute: "fileName" }
  | { readonly kind: "tabs"; readonly attribute: "tabs" }
  | { readonly kind: "table"; readonly attribute: string };

/** 表格的行节点名。 */
export const TABLE_ROW = "np_table_row";
/** 表格的格节点名。 */
export const TABLE_CELL = "np_table_cell";
/** 编辑器用合法的占位网格保留未配置表格；存储仍是空 rows。 */
export const TABLE_SETUP = "npTableSetup";
/** 图库整体说明是画布内的独立富文本行，不作为 JSON 子区块。 */
export const GALLERY_CAPTION = "np_gallery_caption";
/** 播放列表的说明行同样是画布辅助节点，不进入存储子区块。 */
export const PLAYLIST_CAPTION = "np_playlist_caption";

export const DETAILS_SUMMARY = "np_details_summary";
export const FILE_NAME = "np_file_name";
export const FILE_DOWNLOAD = "np_file_download";
export const TAB_LABEL = "np_tab_label";

const DEFAULT: CanvasModel = { kind: "default" };

/** 就地编辑说明文字的区块；说明经属性编解码，不作为子区块保存。 */
const CAPTIONED = new Set(["core/image", "core/gallery", "core/video", "core/audio", "core/embed"]);

/** 一个区块在画布里的内容模型。 */
export function canvasModel(definition: BlockDefinition): CanvasModel {
  if (definition.name === "core/gallery" && definition.content.kind === "blocks")
    return { kind: "gallery", attribute: "caption" };
  if (definition.name === "core/playlist" && definition.content.kind === "blocks")
    return { kind: "playlist", attribute: "caption" };
  if (definition.name === "core/file") return { kind: "file", attribute: "fileName" };
  if (definition.name === "core/tab-list") return { kind: "tabs", attribute: "tabs" };
  if (definition.content.kind !== "none") return DEFAULT;
  if (definition.name === "core/table" && definition.attributes.rows?.type === "array")
    return { kind: "table", attribute: "rows" };
  if (CAPTIONED.has(definition.name) && definition.attributes.caption?.type === "richtext")
    return { kind: "caption", attribute: "caption" };
  return DEFAULT;
}

/** 纯文本属性直接存字面值。旧版内置定义未携带 plain 标记。 */
export function hasPlainInlineContent(definition: BlockDefinition): boolean {
  const { kind, attribute } = definition.content;
  return (
    kind === "inline" &&
    !!attribute &&
    (definition.attributes[attribute]?.plain ??
      ["core/code", "core/markdown"].includes(definition.name))
  );
}

/** 被展开成节点内容的那个属性（不进节点属性、检查器里不出控件）；没有为 null。 */
export function consumedAttribute(definition: BlockDefinition): string | null {
  const model = canvasModel(definition);
  return model.kind === "default" ? null : model.attribute;
}

/** 一行表格数据的形状（与服务端 TableBlock / RichTextSanitizer 的约定一致）。 */
export interface TableRowData {
  readonly cells: readonly string[];
  readonly alignments?: readonly TableCellAlignment[];
  readonly spans?: readonly (TableCellSpan | null)[];
}

/** 合并只记录起始格的跨度；被覆盖的位置不额外存一个格。 */
export interface TableCellSpan {
  readonly colspan?: number;
  readonly rowspan?: number;
}

function boundedSpan(value: unknown, maximum: number): number {
  return typeof value === "number" && Number.isSafeInteger(value) && value > 1
    ? Math.min(value, maximum)
    : 1;
}

export function cellSpan(value: unknown, remainingRows: number): TableCellSpan | null {
  if (!value || typeof value !== "object") return null;
  const colspan = boundedSpan("colspan" in value ? value.colspan : undefined, 1000);
  const rowspan = boundedSpan(
    "rowspan" in value ? value.rowspan : undefined,
    Math.min(remainingRows, 65534),
  );
  return colspan > 1 || rowspan > 1
    ? { ...(colspan > 1 ? { colspan } : {}), ...(rowspan > 1 ? { rowspan } : {}) }
    : null;
}

export function cellSpanFromDOM(element: HTMLElement): TableCellSpan | null {
  const row = element.closest("tr");
  const section = row?.parentElement;
  const rows = section
    ? Array.from(section.children).filter((child) => child.tagName === "TR")
    : [];
  const firstRow = element.closest("table")?.rows[0];
  const header =
    section?.tagName !== "THEAD" && row === firstRow &&
    Array.from(row?.cells ?? []).some((cell) => cell.tagName === "TH");
  const table = element.closest("table");
  const flatRows = Array.from(table?.rows ?? []);
  const remaining = table?.hasAttribute("data-footer-rows") && row
    ? Math.max(1, tableSectionRemaining(flatRows.indexOf(row), flatRows.length,
      tableHeaderCount(Number(table.getAttribute("data-header-rows")), flatRows.length, table.hasAttribute("data-header")),
      Number(table.getAttribute("data-footer-rows"))))
    : row && !header ? Math.max(1, rows.length - rows.indexOf(row)) : 1;
  const rowspan = element.getAttribute("rowspan")?.trim();
  const colspan = element.getAttribute("colspan")?.trim();
  return cellSpan(
    {
      colspan: colspan && /^\d+$/.test(colspan) ? Number(colspan) : 1,
      rowspan: rowspan && /^\d+$/.test(rowspan) ? Number(rowspan) || remaining : 1,
    },
    remaining,
  );
}

/** 单元格只接受明确的文字方向。 */
export type TableCellAlignment = "left" | "center" | "right" | null;

export function tableCellAlignment(value: unknown): TableCellAlignment {
  return value === "left" || value === "center" || value === "right" ? value : null;
}

/** 从粘贴或画布 DOM 中提取安全方向，不保留任意样式。 */
export function tableCellAlignmentFromDOM(element: HTMLElement): TableCellAlignment {
  const style = tableCellAlignment(element.style.textAlign.toLowerCase());
  if (style) return style;
  for (const align of ["left", "center", "right"] as const)
    if (element.classList.contains(`has-text-align-${align}`)) return align;
  return tableCellAlignment(element.getAttribute("align")?.toLowerCase());
}

/** 多行表头显式记录行数，旧表格仍用 hasHeader 表示一行。 */
export function tableHeaderCount(value: unknown, rows: number, hasHeader: boolean): number {
  const count = typeof value === "number" && Number.isSafeInteger(value) ? value : 0;
  return Math.min(rows, 1000, Math.max(count, hasHeader ? 1 : 0));
}

export function tableHeaderRows(table: { readonly attrs: Record<string, unknown>; readonly childCount: number }): number {
  return tableHeaderCount(table.attrs.headerRowCount, table.childCount, table.attrs.hasHeader === true);
}

/** 页脚计数只覆盖表头以后的末尾行。 */
export function tableFooterCount(value: unknown, rows: number, headers = 0): number {
  return typeof value === "number" && Number.isSafeInteger(value)
    ? Math.max(0, Math.min(1000, rows - headers, value))
    : 0;
}

/** 当前行到所属 HTML 分组末尾的距离。 */
export function tableSectionRemaining(row: number, rows: number, headers: number, footer: unknown): number {
  if (row < headers) return headers - row;
  const start = rows - tableFooterCount(footer, rows, headers);
  return (row < start ? start : rows) - row;
}

/** 在旧 rows 的补齐规则上读取与格数一致的方向数组。 */
export function readTableRowData(value: unknown, headers = 0, footerRowCount: unknown = 0): TableRowData[] {
  const source = Array.isArray(value) ? value : [];
  const spans: (TableCellSpan | null)[][] = source.map((row, index) =>
    Array.isArray(row?.cells) && Array.isArray(row.spans)
      ? row.cells.map((_: unknown, col: number) =>
          cellSpan(row.spans[col], tableSectionRemaining(index, source.length, headers, footerRowCount)),
        )
      : [],
  );
  // 带跨度时每行存的是实际的格。短行甚至空行可以被前面的格覆盖，不能按最大物理宽度补空格。
  const merged = spans.some((items) => items.some(Boolean));
  const rows: string[][] = merged
    ? source.map((row) =>
        Array.isArray(row?.cells)
          ? row.cells.map((cell: unknown) => (typeof cell === "string" ? cell : ""))
          : [],
      )
    : readTableRows(value);
  return rows.map((cells, index) => {
    const raw = source[index]?.alignments;
    const alignments = cells.map((_, col) =>
      tableCellAlignment(Array.isArray(raw) ? raw[col] : null),
    );
    const sizes = spans[index];
    return {
      cells,
      ...(alignments.some(Boolean) ? { alignments } : {}),
      ...(sizes?.some(Boolean) ? { spans: sizes } : {}),
    };
  });
}

/** 把属性里的 rows 读成规整的二维数组：不是数组 / 格不是字符串的都按空处理；至少一行一格。 */
export function readTableRows(value: unknown): string[][] {
  const rows: string[][] = [];
  if (Array.isArray(value)) {
    for (const row of value) {
      const cells = (row as { cells?: unknown } | null)?.cells;
      rows.push(
        Array.isArray(cells) ? cells.map((cell) => (typeof cell === "string" ? cell : "")) : [],
      );
    }
  }
  if (rows.length === 0) rows.push([]);
  const width = Math.max(1, ...rows.map((row) => row.length));
  return rows.map((row) => [...row, ...Array<string>(width - row.length).fill("")]);
}
