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
  | { readonly kind: "table"; readonly attribute: string };

/** 表格的行节点名。 */
export const TABLE_ROW = "np_table_row";
/** 表格的格节点名。 */
export const TABLE_CELL = "np_table_cell";

const DEFAULT: CanvasModel = { kind: "default" };

/** 就地编辑说明文字的区块。视频没有说明属性，嵌入也没有。 */
const CAPTIONED = new Set(["core/image", "core/gallery"]);

/** 一个区块在画布里的内容模型。 */
export function canvasModel(definition: BlockDefinition): CanvasModel {
  if (definition.content.kind !== "none") return DEFAULT;
  if (definition.name === "core/table" && definition.attributes.rows?.type === "array")
    return { kind: "table", attribute: "rows" };
  if (CAPTIONED.has(definition.name) && definition.attributes.caption?.type === "richtext")
    return { kind: "caption", attribute: "caption" };
  return DEFAULT;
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

/** 在旧 rows 的补齐规则上读取与格数一致的方向数组。 */
export function readTableRowData(value: unknown): TableRowData[] {
  return readTableRows(value).map((cells, index) => {
    const raw = Array.isArray(value) ? value[index]?.alignments : undefined;
    const alignments = cells.map((_, col) =>
      tableCellAlignment(Array.isArray(raw) ? raw[col] : null),
    );
    return alignments.some(Boolean) ? { cells, alignments } : { cells };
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
