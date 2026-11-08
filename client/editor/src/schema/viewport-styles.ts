import { blockCssScopeName } from "./block-css";
import type { BlockDefinition } from "./definitions";
import { typographyStyle } from "./typography";

export type StyleViewport = "@mobile" | "@tablet";

const viewports: readonly [StyleViewport, string][] = [
  ["@mobile", "(width <= 480px)"],
  ["@tablet", "(480px < width <= 782px)"],
];
const typography = ["fontWeight", "fontStyle", "lineHeight", "letterSpacing", "textDecoration", "textTransform", "textIndent", "textColumns", "writingMode"];

function record(value: unknown): Readonly<Record<string, unknown>> {
  return value && typeof value === "object" && !Array.isArray(value)
    ? value as Record<string, unknown> : {};
}

function preset(value: string, type: string): string | null {
  const native = `var:preset|${type}|`;
  if (value.startsWith(native)) return value.slice(native.length);
  const css = `var(--wp--preset--${type}--`;
  return value.startsWith(css) && value.endsWith(")") ? value.slice(css.length, -1) : null;
}

/** 把设备内的原生样式值投影到现有排版控件。仅返回显式覆盖。 */
export function viewportTypography(attrs: Readonly<Record<string, unknown>>, viewport: StyleViewport): Record<string, unknown> {
  const raw = record(record(record(attrs.viewportStyles)[viewport]).typography);
  const values: Record<string, unknown> = {};
  for (const name of typography) {
    const value = raw[name];
    if (typeof value === "string" || typeof value === "number")
      values[name] = name === "textColumns" ? value : String(value);
  }
  if (typeof raw.fontSize === "string") {
    const slug = preset(raw.fontSize, "font-size");
    values.fontSize = slug;
    values.customFontSize = slug === null ? raw.fontSize : null;
  }
  if (typeof raw.fontFamily === "string")
    values.fontFamily = preset(raw.fontFamily, "font-family") ?? raw.fontFamily;
  return values;
}

export function isViewportTypographyAttribute(name: string): boolean {
  return name === "fontSize" || name === "customFontSize" || name === "fontFamily" || typography.includes(name);
}

/** 写入原生的按设备排版对象。清空值会恢复基础样式。 */
export function writeViewportTypography(attrs: Readonly<Record<string, unknown>>, viewport: StyleViewport, patch: Readonly<Record<string, unknown>>): Readonly<Record<string, unknown>> | null {
  const states = { ...record(attrs.viewportStyles) };
  const state = { ...record(states[viewport]) };
  const values = { ...record(state.typography) };
  for (const name of [...typography, "fontFamily"]) {
    if (!Object.hasOwn(patch, name)) continue;
    const value = patch[name];
    if (value === null || value === undefined || value === "") delete values[name];
    else values[name] = name === "fontFamily" ? `var:preset|font-family|${String(value)}` : value;
  }
  if (Object.hasOwn(patch, "fontSize") || Object.hasOwn(patch, "customFontSize")) {
    if (patch.customFontSize) values.fontSize = patch.customFontSize;
    else if (patch.fontSize) values.fontSize = `var:preset|font-size|${String(patch.fontSize)}`;
    else delete values.fontSize;
  }
  if (Object.keys(values).length) state.typography = values;
  else delete state.typography;
  if (Object.keys(state).length) states[viewport] = state;
  else delete states[viewport];
  return Object.keys(states).length ? states : null;
}

export function viewportTypographyCss(definition: BlockDefinition, attrs: Readonly<Record<string, unknown>>): { className: string; stylesheet: string } | null {
  if (!attrs.viewportStyles) return null;
  const rules = viewports.flatMap(([key, condition]) => {
    const declarations = typographyStyle(definition, viewportTypography(attrs, key));
    return declarations ? [{ key, condition, declarations }] : [];
  });
  if (!rules.length) return null;
  const className = blockCssScopeName("viewport|" + rules.map(rule => `${rule.key}{${rule.declarations}}`).join("|"));
  const stylesheet = rules.map(({ condition, declarations }) => {
    const important = declarations.split(";").map(value => `${value}!important`).join(";");
    return `@container npe-canvas-width ${condition}{.npe-canvas .${className}{${important}}}`;
  }).join("");
  return { className, stylesheet };
}
