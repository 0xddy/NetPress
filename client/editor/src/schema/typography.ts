/** 与服务端 BlockTypography 对齐的排版属性和 CSS 值。 */
import type { BlockDefinition } from "./definitions";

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

export function typographyAttributes(definition: BlockDefinition): string[] {
  return TYPOGRAPHY_ATTRIBUTES.filter(
    (name) => definition.supports?.[name === "customFontSize" ? "fontSize" : name],
  );
}

export function typographyStyle(
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>>,
): string | null {
  const supports = definition.supports;
  const declarations: string[] = [];
  const text = (name: string) => (typeof attrs[name] === "string" ? (attrs[name] as string) : "");
  const accepts = (pattern: RegExp, value: string) => pattern.test(value) && !value.includes("\n");
  if (supports?.fontSize && !(supports.fitText && attrs.fitText === true)) {
    const custom = text("customFontSize"),
      preset = text("fontSize");
    if (accepts(LENGTH, custom)) declarations.push(`font-size:${custom}`);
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
