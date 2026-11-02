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

export const LAYOUT_FIELDS = ["type", "contentSize", "wideSize", "justifyContent"] as const;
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

export function buttonGapStyle(value: unknown): string {
  const gap = buttonGapRecord(value);
  return (
    [
      ["top", "row-gap"],
      ["left", "column-gap"],
    ] as const
  )
    .flatMap(([axis, property]) =>
      gap?.[axis] != null ? [`${property}:${buttonGapValue(gap[axis])}`] : [],
    )
    .join(";");
}

/** 区块间距独立于布局，合法预设优先于安全的非负长度。 */
export function blockGapValue(attrs: Readonly<Record<string, unknown>>): string | null {
  return slug(attrs.blockGap)
    ? `var(--np-spacing-${attrs.blockGap})`
    : length(attrs.customBlockGap);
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
export function copiedLayout(current: unknown, source: unknown): unknown {
  if (
    source != null &&
    (!object(source) ||
      (source.type != null && source.type !== "default" && source.type !== "constrained"))
  )
    return current;
  return layoutPatch(
    current,
    Object.fromEntries(
      LAYOUT_FIELDS.map((key) => [key, object(source) ? (source[key] ?? null) : null]),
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

export function layoutStyle(
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>>,
): { className: string; mode: string; css: string } | null {
  if (!definition.supports?.layout) return null;
  if (attrs.layout != null && !object(attrs.layout)) return null;
  const layout = object(attrs.layout) ? attrs.layout : {};
  if (layout.type != null && typeof layout.type !== "string") return null;
  const mode = text(layout.type) ?? "default";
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
  const gap =
    (definition.supports.blockGap ? blockGapValue(attrs) : null) ??
    "var(--np-style-block-gap,1.2rem)";
  const signature = [mode, content ?? "", wide ?? "", justify, gap, left, right].join("|");
  const className = `np-layout-${btoa(signature).replace(/=+$/, "").replaceAll("+", "-").replaceAll("/", "_")}`;
  let css = `.${className}>*{--np-parent-block-gap:${gap};`;
  if (mode === "constrained") {
    css += `--np-parent-content:${content ?? wide ?? "var(--np-layout-content,none)"};`;
    css += `--np-parent-wide:${wide ?? content ?? "var(--np-layout-wide,none)"};`;
    css += `--np-parent-margin-left:${justify === "left" ? "0" : "auto"};`;
    css += `--np-parent-margin-right:${justify === "right" ? "0" : "auto"};`;
    css += `--np-parent-padding-left:${left};--np-parent-padding-right:${right};`;
  }
  return { className, mode: mode === "default" ? "flow" : mode, css: css + "}" };
}
