/** 与服务端 BlockTypography 对齐的排版属性和 CSS 值。 */
import type { BlockDefinition } from "./definitions";
import type { ThemePalette } from "@netpress/editor-sdk";
import { canvasViewportCss } from "./canvas-css";

export const TYPOGRAPHY_ATTRIBUTES = [
  "fontSize",
  "customFontSize",
  "fontFamily",
  "fontWeight",
  "fontStyle",
  "lineHeight",
  "letterSpacing",
  "textDecoration",
  "textTransform",
  "textIndent",
  "textColumns",
  "writingMode",
  "fitText",
] as const;

const SLUG = /^[a-z0-9][a-z0-9-]*$/;
const LENGTH = /^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh))$/;
const NUMBER = /^(?:\d+(?:\.\d+)?|\.\d+)$/;
const WEIGHT = /^(?:normal|bold|[1-9]\d{0,2}|1000)$/;
const SPACING = /^(?:normal|0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;
const FLUID_LENGTH = /^(\d+(?:\.\d+)?|\.\d+)(px|em|rem)$/;

export type FluidTypography = NonNullable<ThemePalette["fluidTypography"]>;

/** 与主题服务的 WordPress 流体字号算法一致，正文里的作者值照常保存。 */
export function fluidFontSize(size: string, range: FluidTypography): string {
  const metric = FLUID_LENGTH.exec(size);
  if (!metric || metric[0] !== size) return size;
  const preferred = Number(metric[1]);
  const unit = metric[2]!;
  const scale = unit === "px" ? 1 : 16;
  const pixels = preferred * scale;
  if (!Number.isFinite(pixels) || preferred > 100000 || pixels <= range.minFontSize) return size;
  const round = (value: number) => Number(value.toFixed(3));
  const low = Math.max(range.minFontSize / scale, round(preferred * Math.min(0.75, Math.max(0.25, 1 - 0.075 * Math.log2(pixels)))));
  const lowPixels = low * scale;
  const slope = round(100 * (pixels - lowPixels) / (range.maxViewport - range.minViewport));
  return `clamp(${round(low)}${unit}, ${round(lowPixels / 16)}rem + ((1vw - ${round(range.minViewport / (100 * scale))}${unit}) * ${slope}), ${preferred}${unit})`;
}

export function canvasFontSizeProperty(size: unknown): string | null {
  return typeof size === "string" && FLUID_LENGTH.exec(size)?.[0] === size
    ? `--npe-font-size-${size.replaceAll(".", "_")}` : null;
}

export function typographyAttributes(definition: BlockDefinition): string[] {
  return TYPOGRAPHY_ATTRIBUTES.filter(
    (name) => definition.supports?.[name === "customFontSize" ? "fontSize" : name],
  );
}

export function typographyStyle(
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>>,
  resolveSize: (size: string) => string = (size) => size,
): string | null {
  const supports = definition.supports;
  const declarations: string[] = [];
  const text = (name: string) => (typeof attrs[name] === "string" ? (attrs[name] as string) : "");
  const accepts = (pattern: RegExp, value: string) => pattern.test(value) && !value.includes("\n");
  if (supports?.fontSize && !(supports.fitText && attrs.fitText === true)) {
    const custom = text("customFontSize"),
      preset = text("fontSize");
    if (accepts(LENGTH, custom)) declarations.push(`font-size:${resolveSize(custom)}`);
    else if (accepts(SLUG, preset)) declarations.push(`font-size:var(--np-font-size-${preset})`);
  }
  const family = text("fontFamily");
  if (supports?.fontFamily && accepts(SLUG, family))
    declarations.push(`font-family:var(--np-font-family-${family})`);
  const add = (
    supported: boolean | undefined,
    name: string,
    property: string,
    valid: (value: string) => boolean,
  ) => {
    const value = text(name);
    if (supported && valid(value)) declarations.push(`${property}:${value}`);
  };
  add(supports?.fontWeight, "fontWeight", "font-weight", (value) => accepts(WEIGHT, value));
  add(supports?.fontStyle, "fontStyle", "font-style", (value) =>
    ["normal", "italic"].includes(value),
  );
  add(supports?.lineHeight, "lineHeight", "line-height", (value) => accepts(NUMBER, value));
  add(supports?.letterSpacing, "letterSpacing", "letter-spacing", (value) =>
    accepts(SPACING, value),
  );
  add(supports?.textDecoration, "textDecoration", "text-decoration", (value) =>
    ["none", "underline", "line-through"].includes(value),
  );
  add(supports?.textTransform, "textTransform", "text-transform", (value) =>
    ["none", "uppercase", "lowercase", "capitalize"].includes(value),
  );
  add(supports?.textIndent, "textIndent", "text-indent", (value) =>
    accepts(/^(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|ch|%|vw|vh))$/, value),
  );
  add(supports?.writingMode, "writingMode", "writing-mode", (value) =>
    ["horizontal-tb", "vertical-rl", "vertical-lr"].includes(value),
  );
  const columns = attrs.textColumns;
  if (
    supports?.textColumns &&
    (typeof columns === "number" || typeof columns === "string") &&
    /^\d+$/.test(String(columns)) &&
    Number.isInteger(Number(columns)) &&
    Number(columns) > 0 &&
    Number(columns) <= 2147483647
  )
    declarations.push(`column-count:${Number(columns)}`);
  return declarations.length ? declarations.join(";") : null;
}

export function canvasTypographyStyle(definition: BlockDefinition, attrs: Readonly<Record<string, unknown>>): string | null {
  const style = typographyStyle(definition, attrs, (size) => {
    const property = canvasFontSizeProperty(size);
    return property ? `var(${property},${size})` : size;
  });
  return style === null ? null : canvasViewportCss(style, true);
}
