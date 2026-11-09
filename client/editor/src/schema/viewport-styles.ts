import { BORDER_ATTRIBUTES, BORDER_CORNERS } from "./border";
import { BACKGROUND_ATTRIBUTES } from "./background";
import { SPACING_SIDES, spacingNames } from "./spacing";

export type StyleViewport = "@mobile" | "@tablet";
export type ViewportBreakpoints = Readonly<Partial<Record<"mobile" | "tablet", string>>>;
export const DEFAULT_VIEWPORT_BREAKPOINTS: ViewportBreakpoints = { mobile: "480px", tablet: "782px" };
export const BUTTON_STYLE_STATES = [":hover", ":focus", ":focus-visible", ":active"] as const;
export type BlockStyleState = "" | (typeof BUTTON_STYLE_STATES)[number];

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

const fields = ["orientation", "justifyContent", "verticalAlignment", "flexWrap", "contentSize",
  "wideSize", "columnCount", "minimumColumnWidth", "rowCount", "autoFit"] as const;
const childFields = {
  flexItem: ["selfStretch", "flexSize"],
  gridPosition: ["columnStart", "rowStart"],
  gridSpan: ["columnSpan", "rowSpan"],
} as const;
const dimensions = ["minHeight", "minWidth", "aspectRatio", "buttonWidth"] as const;
const edgeFields = ["color", "style", "width"] as const;

type Pair = readonly [presetName: string, customName: string, presetType: string, ...path: string[]];
const pairs: readonly Pair[] = [
  ["fontSize", "customFontSize", "font-size", "typography", "fontSize"],
  ["textColor", "customTextColor", "color", "color", "text"],
  ["backgroundColor", "customBackgroundColor", "color", "color", "background"],
  ["gradient", "customGradient", "gradient", "color", "gradient"],
  ["blockGap", "customBlockGap", "spacing", "spacing", "blockGap"],
  ...(["padding", "margin"] as const).flatMap(kind =>
    SPACING_SIDES.map((side): Pair => [...spacingNames(kind, side), "spacing", "spacing", kind, side])),
];
const direct = [
  ...typography.map(name => [name, "typography", name] as const),
  ...dimensions.map(name => [name, "dimensions", name === "buttonWidth" ? "width" : name] as const),
  ["shadow", "shadow"], ["buttonGap", "spacing", "blockGap"],
] as const;

function readPath(node: unknown, path: readonly string[]): unknown {
  for (const name of path) node = record(node)[name];
  return node;
}

function updatePath(
  parent: Record<string, unknown>, path: readonly string[], value: unknown,
): void {
  const [name, ...children] = path;
  if (!name) return;
  if (children.length) {
    const group = { ...record(parent[name]) };
    // 旧原生简写的 padding 和 margin 与逐边控件可以无损互换。
    if ((name === "padding" || name === "margin") && typeof parent[name] === "string")
      for (const side of SPACING_SIDES) group[side] = parent[name];
    updatePath(group, children, value);
    value = Object.keys(group).length ? group : undefined;
  }
  if (value === undefined) delete parent[name];
  else parent[name] = value;
}

export function nativeBlockStyle(
  attrs: Readonly<Record<string, unknown>>, viewport: StyleViewport | null, state: BlockStyleState = "",
): Readonly<Record<string, unknown>> {
  const root = record(attrs.viewportStyles);
  const viewportStyle = viewport ? record(root[viewport]) : root;
  return state ? record(viewportStyle[state]) : viewportStyle;
}

/** 只读取当前设备与状态中明示的属性。布局另按基础值合并。 */
export function projectViewportStyles(
  attrs: Readonly<Record<string, unknown>>, viewport: StyleViewport | null, state: BlockStyleState = "",
): Record<string, unknown> {
  const native = nativeBlockStyle(attrs, viewport, state);
  const result: Record<string, unknown> = {};
  for (const [presetName, customName, type, ...path] of pairs) {
    const container = path.length === 3 ? readPath(native, path.slice(0, 2)) : null;
    const value = readPath(native, path) ?? (typeof container === "string" ? container : null);
    if (typeof value !== "string") continue;
    const slug = preset(value, type);
    result[presetName] = slug;
    result[customName] = slug === null ? value : null;
  }
  for (const [name, ...path] of direct) {
    const value = readPath(native, path);
    if (name === "buttonGap" && typeof value !== "object") continue;
    if (name === "buttonWidth" && typeof value === "string") {
      const slug = preset(value, "dimension");
      result[name] = slug === null ? value : `var:preset|dimension|${slug}`;
    } else if (typeof value === "string" || typeof value === "number" || name === "buttonGap" && value) {
      result[name] = typeof value === "number" && name !== "textColumns" ? String(value) : value;
    }
  }
  const gap = readPath(native, ["spacing", "blockGap"]);
  if (gap === null || gap && typeof gap === "object") result.blockGap = gap;
  const family = record(native.typography).fontFamily;
  if (typeof family === "string") result.fontFamily = preset(family, "font-family") ?? family;
  if (Object.keys(record(native.elements)).length) result.elements = native.elements;
  Object.assign(result, pick(record(native.background), BACKGROUND_ATTRIBUTES));
  const border = record(native.border);
  for (const key of BORDER_ATTRIBUTES) {
    if (key === "borderRadius") {
      if (typeof border.radius === "string") result[key] = { all: border.radius };
      else if (Object.keys(record(border.radius)).length) result[key] = border.radius;
      continue;
    }
    const edge = key === "border" ? border : record(border[key.slice(6).toLowerCase()]);
    const value = pick(edge, edgeFields);
    if (typeof value.color === "string") {
      const slug = preset(value.color, "color");
      if (slug !== null) value.color = `var:preset|color|${slug}`;
    }
    if (Object.keys(value).length) result[key] = value;
  }
  const layout = record(native.layout);
  const root = pick(layout, fields);
  if (Object.keys(root).length) result.layout = root;
  for (const [name, keys] of Object.entries(childFields)) {
    const child = pick(layout, keys);
    if (Object.keys(child).length) result[name] = child;
  }
  return result;
}

function pick(value: Readonly<Record<string, unknown>>, keys: readonly string[]): Record<string, unknown> {
  return Object.fromEntries(keys.filter(key => Object.hasOwn(value, key)).map(key => [key, value[key]]));
}

export function isViewportStyleAttribute(name: string): boolean {
  return name === "fontFamily" || name === "elements" || name === "layout" || Object.hasOwn(childFields, name) ||
    pairs.some(pair => pair[0] === name || pair[1] === name) ||
    direct.some(([key]) => key === name) || BORDER_ATTRIBUTES.some(key => key === name) ||
    BACKGROUND_ATTRIBUTES.some(key => key === name);
}

/** 一次控件变更写入一份原生补丁，未识别的原生属性继续往返。 */
export function writeViewportStyles(
  attrs: Readonly<Record<string, unknown>>, viewport: StyleViewport | null,
  patch: Readonly<Record<string, unknown>>, state: BlockStyleState = "",
): Readonly<Record<string, unknown>> | null {
  const states = { ...record(attrs.viewportStyles) };
  const path = [...(viewport ? [viewport] : []), ...(state ? [state] : [])];
  if (!path.length) return states;
  const current = { ...nativeBlockStyle(attrs, viewport, state) };
  for (const [presetName, customName, type, ...target] of pairs) {
    if (!Object.hasOwn(patch, presetName) && !Object.hasOwn(patch, customName)) continue;
    const custom = patch[customName];
    const slug = patch[presetName];
    const value = custom || (typeof slug === "string" && slug ? `var:preset|${type}|${slug}` : slug || undefined);
    updatePath(current, target, value);
  }
  for (const [name, ...target] of direct) {
    if (Object.hasOwn(patch, name)) updatePath(current, target, patch[name] ?? undefined);
  }
  if (Object.hasOwn(patch, "fontFamily")) {
    const value = patch.fontFamily;
    updatePath(current, ["typography", "fontFamily"], value ? `var:preset|font-family|${String(value)}` : undefined);
  }
  if (Object.hasOwn(patch, "elements")) updatePath(current, ["elements"], patch.elements ?? undefined);
  for (const name of BACKGROUND_ATTRIBUTES) {
    if (Object.hasOwn(patch, name)) updatePath(current, ["background", name], patch[name] ?? undefined);
  }
  for (const key of BORDER_ATTRIBUTES) {
    if (!Object.hasOwn(patch, key)) continue;
    const next = record(patch[key]);
    if (key === "borderRadius") {
      const radius = { ...record(record(current.border).radius) };
      for (const corner of BORDER_CORNERS) delete radius[corner];
      if (typeof next.all === "string") updatePath(current, ["border", "radius"], next.all);
      else {
        Object.assign(radius, pick(next, BORDER_CORNERS));
        updatePath(current, ["border", "radius"], Object.keys(radius).length ? radius : undefined);
      }
    } else {
      const target = key === "border" ? ["border"] : ["border", key.slice(6).toLowerCase()];
      for (const field of edgeFields) updatePath(current, [...target, field], next[field] ?? undefined);
    }
  }
  writeLayout("layout", fields);
  for (const [name, keys] of Object.entries(childFields)) writeLayout(name, keys);
  updatePath(states, path, Object.keys(current).length ? current : undefined);
  return Object.keys(states).length ? states : null;

  function writeLayout(name: string, keys: readonly string[]) {
    if (!Object.hasOwn(patch, name)) return;
    const base = record(attrs[name]);
    const next = record(patch[name]);
    const layout = record(current.layout);
    for (const key of keys) {
      if (!Object.hasOwn(next, key) && !Object.hasOwn(layout, key)) continue;
      const value = next[key] ?? null;
      updatePath(current, ["layout", key], value === (base[key] ?? null) ? undefined : value);
    }
  }
}

export function isViewportTypographyAttribute(name: string): boolean {
  return name === "fontSize" || name === "customFontSize" || name === "fontFamily" || typography.includes(name);
}
