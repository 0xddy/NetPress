/** 普通流与受限布局；与服务端 BlockLayout 使用相同的属性和作用域样式。 */
import type { BlockDefinition } from "./definitions";
import type { ThemePreset } from "@netpress/editor-sdk";
import { isBorderLength } from "./border";

export const DEFAULT_BUTTON_WIDTHS: readonly ThemePreset[] = [25, 50, 75, 100].map((width) => ({
  slug: String(width),
  name: String(width),
  value: `${width}%`,
}));

export function buttonWidthValue(value: unknown): string | null {
  if (isBorderLength(value)) return value;
  return typeof value === "string" &&
    value.length <= 128 &&
    value === value.trim() &&
    /^var:preset\|dimension\|[a-z0-9][a-z0-9-]*$/.test(value)
    ? value
    : null;
}

/** 百分比扣除水平间距；局部裸零在访客端不覆盖全局，编辑态仍保留零宽。 */
export function buttonWidthStyle(
  value: unknown,
  presets: readonly ThemePreset[] = DEFAULT_BUTTON_WIDTHS,
  canvas = false,
  global = false,
): string | null {
  const raw = buttonWidthValue(value);
  if (raw === null) return null;
  if (raw === "0" && !canvas && !global) return null;
  const slug = raw.startsWith("var:preset|dimension|") ? raw.slice(21) : null;
  let width = raw;
  if (slug !== null) {
    const resolved =
      presets.find((item) => item.slug === slug)?.value ??
      DEFAULT_BUTTON_WIDTHS.find((item) => item.slug === slug)?.value;
    width = isBorderLength(resolved) ? resolved : `var(--np-dimension-${slug})`;
  }
  if (width === "0") width = "0px";
  const horizontal =
    width.endsWith("%") && width !== "100%"
      ? `calc(${width} - var(--np-style-block-gap,.5em) * (1 - ${width.slice(0, -1)} / 100))`
      : width;
  return `--np-button-width:${horizontal};--np-button-vertical:${global ? horizontal : width};--np-button-basis:${!global && width === "100%" ? "100%" : "auto"}`;
}

export const LAYOUT_FIELDS = [
  "type",
  "contentSize",
  "wideSize",
  "justifyContent",
  "orientation",
  "verticalAlignment",
  "flexWrap",
  "columnCount",
  "rowCount",
  "minimumColumnWidth",
  "autoFit",
  "isManualPlacement",
] as const;
export const LAYOUT_ATTRIBUTES = ["layout", "blockGap", "customBlockGap"] as const;

export function layoutAttributes(definition: BlockDefinition): string[] {
  return [
    ...(definition.supports?.layout ? ["layout"] : []),
    ...(definition.supports?.blockGap ? ["blockGap", "customBlockGap"] : []),
  ];
}

const LENGTH = /^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;
const SLUG = /^[a-z0-9][a-z0-9-]*$/;
const object = (value: unknown): value is Record<string, unknown> =>
  value !== null && typeof value === "object" && !Array.isArray(value);
const text = (value: unknown): string | null => (typeof value === "string" ? value : null);
const length = (value: unknown): string | null =>
  typeof value === "string" && value === value.trim() && LENGTH.test(value) ? value : null;
const slug = (value: unknown): value is string =>
  typeof value === "string" && value === value.trim() && SLUG.test(value);

/** 布局缺省或重置为空时仅用于呈现的默认值，不回写作者数据；未知非对象值不生成 CSS。 */
export function effectiveLayout(
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>>,
): Record<string, unknown> | null {
  const value = attrs.layout ?? definition.attributes.layout?.default;
  if (definition.name === "core/post-template" && value == null &&
      typeof attrs.className === "string" && attrs.className.split(/\s+/).includes("is-grid"))
    return { type: "grid", minimumColumnWidth: "14rem" };
  if (definition.name === "core/post-template" && object(value) && value.type === "grid" && value.columnCount === undefined)
    return { ...value, columnCount: 3 };
  if (definition.name === "core/buttons")
    return value == null ? { type: "flex" } : object(value) ? { type: "flex", ...value } : null;
  return value == null ? {} : object(value) ? value : null;
}

/** 按钮组的单轴间距使用 WordPress 预设引用或安全的非负长度。 */
export function buttonGapValue(value: unknown): string | null {
  if (typeof value !== "string" || value.length > 128 || value !== value.trim()) return null;
  const preset = /^var:preset\|spacing\|([a-z0-9][a-z0-9-]*)$/.exec(value);
  return preset ? `var(--np-spacing-${preset[1]})` : length(value);
}

/** 仅投射已支持的两轴，非法轴不会进入样式或样式粘贴。 */
export function buttonGapRecord(value: unknown): Record<string, string> | null {
  if (!object(value)) return null;
  const entries = ["top", "left"].flatMap((axis) =>
    buttonGapValue(value[axis]) !== null ? [[axis, value[axis] as string]] : [],
  );
  return entries.length ? Object.fromEntries(entries) : null;
}

export function buttonGapStyle(value: unknown, gallery = false): string {
  const gap = buttonGapRecord(value);
  const css = (
    [
      ["top", "row-gap"],
      ["left", "column-gap"],
    ] as const
  )
    .flatMap(([axis, property]) =>
      gap?.[axis] != null ? [`${property}:${buttonGapValue(gap[axis])}`] : [],
    )
    .join(";");
  return gallery && gap?.left != null ? `${css};--np-gallery-column-gap:${buttonGapValue(gap.left)}` : css;
}

/** 区块间距独立于布局，合法预设优先于安全的非负长度。 */
export function blockGapValue(attrs: Readonly<Record<string, unknown>>): string | null {
  return slug(attrs.blockGap)
    ? `var(--np-spacing-${attrs.blockGap})`
    : length(attrs.customBlockGap);
}

/** 双轴布局沿用原生 top/left 命名，旧单值仍同时作用于两轴。 */
export function blockGapAxisValues(
  attrs: Readonly<Record<string, unknown>>,
): Record<string, string> | null {
  if (object(attrs.blockGap)) return buttonGapRecord(attrs.blockGap);
  const value = slug(attrs.blockGap)
    ? `var:preset|spacing|${attrs.blockGap}`
    : length(attrs.customBlockGap);
  return value ? { top: value, left: value } : null;
}

export function blockGapAxesStyle(attrs: Readonly<Record<string, unknown>>, gallery = false): string | null {
  return buttonGapStyle(blockGapAxisValues(attrs), gallery) || null;
}

/** 只修改用户明确选择的布局字段，保留插件扩展字段。null 表示清空。 */
export function layoutPatch(
  current: unknown,
  patch: Readonly<Partial<Record<(typeof LAYOUT_FIELDS)[number], unknown>>>,
): Record<string, unknown> | null {
  const result = object(current) ? { ...current } : {};
  for (const [key, value] of Object.entries(patch)) {
    if (value == null) delete result[key];
    else result[key] = value;
  }
  return Object.keys(result).length ? result : null;
}

/** 复制已支持的布局字段；目标的未知扩展不被来源覆盖。 */
export function copiedLayout(current: unknown, source: unknown, allowJustification = true): unknown {
  if (
    source != null &&
    (!object(source) ||
      (source.type != null &&
        source.type !== "default" &&
        source.type !== "constrained" &&
        source.type !== "flex" &&
        source.type !== "grid"))
  )
    return current;
  return layoutPatch(
    current,
    Object.fromEntries(
      LAYOUT_FIELDS.filter((key) => allowJustification || key !== "justifyContent").map((key) => [key, object(source) ? (source[key] ?? null) : null]),
    ),
  );
}

export function layoutBindingBlocked(
  name: string,
  bindings: Readonly<Record<string, unknown>>,
): boolean {
  return name === "blockGap" || name === "customBlockGap"
    ? Object.hasOwn(bindings, "blockGap") || Object.hasOwn(bindings, "customBlockGap")
    : name === "layout" && Object.hasOwn(bindings, "layout");
}

const horizontalPositions = new Map([
  ["left", "flex-start"],
  ["right", "flex-end"],
  ["center", "center"],
]);
const verticalPositions = new Map([
  ["top", "flex-start"],
  ["bottom", "flex-end"],
  ["center", "center"],
]);

function positiveCount(value: unknown): number {
  return typeof value === "number" && Number.isInteger(value) && value > 0 && value <= 2147483647
    ? value
    : 0;
}

export function readGridSpan(raw: unknown, position?: unknown) {
  if (!object(raw) && !object(position)) return null;
  const columns = object(raw) ? positiveCount(raw.columnSpan) : 0;
  const rows = object(raw) ? positiveCount(raw.rowSpan) : 0;
  const columnStart = object(position) ? positiveCount(position.columnStart) : 0;
  const rowStart = object(position) ? positiveCount(position.rowStart) : 0;
  if (!columns && !rows && !columnStart && !rowStart) return null;
  const base = `np-grid-span-${columns}-${rows}`;
  return {
    columns,
    rows,
    columnStart,
    rowStart,
    className: columnStart || rowStart ? `${base}-at-${columnStart}-${rowStart}` : base,
  };
}

/** 容器收窄时，跨度过大的子块占满现有列，不隐式新建列。 */
export function gridItemCss(
  parentClass: string,
  layout: Readonly<Record<string, unknown>>,
  span: NonNullable<ReturnType<typeof readGridSpan>>,
) {
  const selector = `.npe-canvas .${parentClass}>.${span.className}`;
  const { columns, rows, columnStart, rowStart } = span;
  let css = selector + "{";
  const track = (start: number, size: number) =>
    [start ? String(start) : "", size ? `span ${size}` : ""].filter(Boolean).join(" / ");
  if (columns || columnStart) css += `grid-column:${track(columnStart, columns)};`;
  if (rows || rowStart) css += `grid-row:${track(rowStart, rows)};`;
  css += "}";
  const minimum = length(layout.minimumColumnWidth);
  if ((columns || columnStart) && (minimum != null || !positiveCount(layout.columnCount))) {
    const lastColumn = Math.max(1, columnStart) + Math.max(1, columns) - 1;
    const value = minimum ?? "12rem";
    const unit = value.match(/(px|rem|em)$/)?.[1] ?? "rem";
    const width = value.replace(/[a-z%]+$/, "") + unit;
    const gap = unit === "px" ? "24px" : "1.5" + unit;
    const threshold =
      lastColumn === 1
        ? `2 * ${width} + ${gap} - 1${unit}`
        : `${lastColumn} * ${width} + ${lastColumn - 1} * ${gap}`;
    css += `@container (max-width:calc(${threshold})){${selector}{grid-column:${columns > 1 ? "1/-1" : "auto"};grid-row:auto}}`;
  }
  return css;
}

/** 一条轴可分配剩余间距，另一条轴可拉伸子项；方向决定两者的角色。 */
function flexPosition(
  value: unknown,
  positions: ReadonlyMap<string, string>,
  mainAxis: boolean,
  fallback: string,
): string {
  const distributed = mainAxis ? "space-between" : "stretch";
  if (value === distributed) return distributed;
  return typeof value === "string" ? (positions.get(value) ?? fallback) : fallback;
}

export function layoutStyle(
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>>,
): { className: string; mode: string; css: string } | null {
  if (!definition.supports?.layout) return null;
  const layout = effectiveLayout(definition, attrs);
  if (!layout) return null;
  if (layout.type != null && typeof layout.type !== "string") return null;
  const mode = text(layout.type) ?? "default";
  const defaultGap =
    definition.name === "core/post-template"
      ? "var(--np-post-template-gap,1.25em)"
      : definition.name === "core/term-template"
        ? "1.25em"
        : null;
  if (mode === "flex") {
    const column = layout.orientation === "vertical";
    const across = flexPosition(
      layout.justifyContent,
      horizontalPositions,
      !column,
      column ? "flex-start" : "normal",
    );
    let down = flexPosition(
      layout.verticalAlignment,
      verticalPositions,
      column,
      column ? "normal" : "center",
    );
    // 导航转为竖排时，同一菜单对齐值也决定主轴上的位置。
    if (definition.name === "core/navigation" && column && down === "normal") {
      down = flexPosition(layout.justifyContent, horizontalPositions, true, "normal");
      if (down === "flex-start") down = "normal";
    }
    const wrap = layout.flexWrap === "nowrap" ? "nowrap" : "wrap";
    const authoredGap = definition.supports.blockGap ? blockGapValue(attrs) : null;
    const inheritedGap = authoredGap === null;
    const gap = authoredGap ?? defaultGap ?? "var(--np-style-block-gap,.5em)";
    // 默认间距让位于主题逐轴设置；作者指定的间距继续使用正常权重，与前台一致。
    const pagination = definition.name === "core/query-pagination";
    const edgeMargin = pagination ? `;--np-query-pagination-edge-margin:${!column && across === "space-between" ? "auto" : "0px"}` : "";
    const rules = `display:flex;flex-direction:${column ? "column" : "row"};flex-wrap:${wrap};align-items:${column ? across : down};justify-content:${column ? down : across}${inheritedGap ? "" : `;gap:${gap}`}${edgeMargin}`;
    const className = layoutClassName(
      ["flex", column ? "column" : "row", wrap, across, down, gap, ...(inheritedGap ? ["inherited"] : []),
        ...(pagination ? ["query-pagination"] : [])].join("|"),
    );
    return { className, mode, css: `.${className}{${rules}}${inheritedGap ? `:where(.${className}){gap:${gap}}` : ""}` };
  }
  if (mode === "grid") {
    const count = positiveCount(layout.columnCount);
    const rows = count > 0 ? positiveCount(layout.rowCount) : 0;
    const minimum = length(layout.minimumColumnWidth);
    const stackOnPhone = definition.name === "core/post-template" && count > 0 && minimum === null;
    const placement = layout.autoFit === true ? "auto-fit" : "auto-fill";
    const gap =
      (definition.supports.blockGap ? blockGapValue(attrs) : null) ??
      defaultGap ??
      "var(--np-style-block-gap,1.2rem)";
    let track = `min(${minimum ?? "12rem"},100%)`;
    if (count > 0 && minimum != null)
      track = `max(${track},(100% - (${gap} * ${count - 1})) / ${count})`;
    const columns =
      count > 0 && minimum == null
        ? `repeat(${count},minmax(0,1fr))`
        : `repeat(${placement},minmax(${track},1fr))`;
    const signature = ["grid", count, rows, minimum, placement, gap].join("|");
    const className = layoutClassName(signature + (stackOnPhone ? "|post-template-compact" : ""));
    let css = `.${className}{display:grid;gap:${gap};grid-template-columns:${columns}`;
    if (count === 0 || minimum != null) css += ";container-type:inline-size";
    if (rows > 0) css += `;grid-template-rows:repeat(${rows},minmax(1rem,auto))`;
    css += "}";
    if (stackOnPhone)
      css += `@container npe-canvas-width (width <= 600px){.npe-canvas .${className}{grid-template-columns:1fr}}`;
    return { className, mode, css };
  }
  if (mode !== "default" && mode !== "constrained") return null;
  const content = length(layout.contentSize);
  const wide = length(layout.wideSize);
  const justify =
    layout.justifyContent === "left" || layout.justifyContent === "right"
      ? layout.justifyContent
      : "center";
  const padding = (side: "Left" | "Right") => {
    if (!definition.supports?.padding) return "0px";
    let preset = text(attrs[`padding${side}`]);
    const custom = text(attrs[`customPadding${side}`]);
    if (preset === null && custom === null) preset = text(attrs.padding);
    return slug(preset) ? `var(--np-spacing-${preset},0px)` : (length(custom) ?? "0px");
  };
  const left = padding("Left");
  const right = padding("Right");
  const authoredGap = definition.supports.blockGap ? blockGapValue(attrs) : null;
  const gap =
    authoredGap ??
    defaultGap ??
    "var(--np-style-block-gap,1.2rem)";
  const signature = [mode, content ?? "", wide ?? "", justify, gap, left, right].join("|") +
    (authoredGap !== null ? "|authored-gap" : "");
  const className = layoutClassName(signature);
  let css = `.${className}>*{--np-parent-block-gap:${gap};`;
  if (mode === "constrained") {
    css += `--np-parent-content:${content ?? wide ?? "var(--np-layout-content,none)"};`;
    css += `--np-parent-wide:${wide ?? content ?? "var(--np-layout-wide,none)"};`;
    css += `--np-parent-margin-left:${justify === "left" ? "0" : "auto"};`;
    css += `--np-parent-margin-right:${justify === "right" ? "0" : "auto"};`;
    css += `--np-parent-padding-left:${left};--np-parent-padding-right:${right};`;
  }
  return { className, mode: mode === "default" ? "flow" : mode, css: css + authoredFlowMargins(authoredGap !== null) + "}" };
}

export const authoredFlowMargins = (authored: boolean): string => authored
  ? "--np-parent-flow-margin-start:var(--np-flow-first-child-margin,var(--np-parent-block-gap));--np-parent-flow-margin-end:0px"
  : "--np-parent-flow-margin-start:initial;--np-parent-flow-margin-end:initial";

function layoutClassName(signature: string): string {
  return `np-layout-${btoa(signature).replace(/=+$/, "").replaceAll("+", "-").replaceAll("/", "_")}`;
}

/** Flex 子项尺寸与服务端 BlockLayout.FlexItemCss 保持一致。 */
export function flexItemStyle(value: unknown): string | null {
  if (!object(value)) return null;
  if (value.selfStretch === "fill") return "flex-grow:1";
  const basis = buttonGapValue(value.flexSize);
  if (!["fixed", "fixedNoShrink"].includes(String(value.selfStretch)) || basis === null)
    return null;
  return `flex-basis:${basis};box-sizing:border-box${value.selfStretch === "fixedNoShrink" ? ";flex-shrink:0" : ""}`;
}

export function spacerStyle(attrs: Readonly<Record<string, unknown>>): string {
  const mode = object(attrs.flexItem) ? attrs.flexItem.selfStretch : null;
  return [
    mode === "fit" || mode === "fill" ? null : `height:${buttonGapValue(attrs.height) ?? "100px"}`,
    buttonGapValue(attrs.width) !== null ? `width:${buttonGapValue(attrs.width)}` : null,
  ]
    .filter(Boolean)
    .join(";");
}
