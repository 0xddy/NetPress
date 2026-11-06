/** SDK BlockElements 的存储、净化和选择器镜像。 */
import { borderColor, borderRecord } from "./border";
import { parseGradient } from "./gradient";
import { blockCssScopeName } from "./block-css";
import type { BlockDefinition } from "./definitions";
export const ELEMENT_TARGETS = [
  "link",
  "heading",
  "h1",
  "h2",
  "h3",
  "h4",
  "h5",
  "h6",
  "button",
] as const;
export type ElementTarget = (typeof ELEMENT_TARGETS)[number];
export type ElementField = "text" | "background" | "gradient";
export type Elements = Partial<
  Record<
    ElementTarget,
    {
      color?: Partial<Record<ElementField, string>>;
      ":hover"?: { color: Partial<Record<ElementField, string>> };
    }
  >
>;
export function elementColor(raw: unknown): string | null {
  if (typeof raw !== "string" || raw.length > 256 || raw !== raw.trim()) return null;
  const preset = /^var\(--wp--preset--color--([a-z0-9][a-z0-9-]*)\)$/.exec(raw);
  return borderColor(preset ? `var:preset|color|${preset[1]}` : raw);
}
export function storedElementColor(raw: unknown): string | null {
  const css = elementColor(raw);
  return css?.startsWith("var(--np-color-") ? `var:preset|color|${css.slice(15, -1)}` : css;
}
function gradientCss(raw: unknown): string | null {
  if (typeof raw !== "string") return null;
  if (parseGradient(raw)) return raw;
  if (raw.length > 256 || raw !== raw.trim()) return null;
  const preset =
    /^(?:var:preset\|gradient\|([a-z0-9][a-z0-9-]*)|var\((?:--np-gradient-|--wp--preset--gradient--)([a-z0-9][a-z0-9-]*)\))$/.exec(
      raw,
    );
  return preset ? `var(--np-gradient-${preset[1] ?? preset[2]})` : null;
}
function storedGradient(raw: unknown): string | null {
  const css = gradientCss(raw);
  return css?.startsWith("var(--np-gradient-") ? `var:preset|gradient|${css.slice(18, -1)}` : css;
}
export function normalizeElements(raw: unknown): Elements | null {
  const source = borderRecord(raw),
    result: Elements = {};
  const colors = (entry: unknown, background: boolean) => {
    const rawColor = borderRecord(borderRecord(entry).color),
      color: Partial<Record<ElementField, string>> = {};
    for (const key of background ? (["text", "background"] as const) : (["text"] as const)) {
      const value = storedElementColor(rawColor[key]);
      if (value) color[key] = value;
    }
    const gradient = background ? storedGradient(rawColor.gradient) : null;
    if (gradient) color.gradient = gradient;
    return Object.keys(color).length ? color : null;
  };
  for (const name of ELEMENT_TARGETS) {
    const entry = borderRecord(source[name]),
      color = colors(entry, name !== "link"),
      hover = name === "link" ? colors(entry[":hover"], false) : null;
    if (color || hover)
      result[name] = {
        ...(color ? { color } : {}),
        ...(hover ? { ":hover": { color: hover } } : {}),
      };
  }
  return Object.keys(result).length ? result : null;
}
export function elementTextColor(raw: unknown, target: ElementTarget): string | null {
  return elementColor(borderRecord(borderRecord(borderRecord(raw)[target]).color).text);
}
/** 只编辑一个叶子，保留其它目标和未知元数据，收拢空分支。 */
export function setElementColor(
  raw: unknown,
  target: ElementTarget,
  field: ElementField,
  value: unknown,
  hover = false,
): Record<string, unknown> | null {
  const source = { ...borderRecord(raw) },
    entry = { ...borderRecord(source[target]) };
  const state = hover ? { ...borderRecord(entry[":hover"]) } : entry,
    color = { ...borderRecord(state.color) };
  const stored = field === "gradient" ? storedGradient(value) : storedElementColor(value);
  if (stored) {
    color[field] = stored;
    if (field === "background") delete color.gradient;
    if (field === "gradient") delete color.background;
  } else delete color[field];
  if (Object.keys(color).length) state.color = color;
  else delete state.color;
  if (hover) {
    if (Object.keys(state).length) entry[":hover"] = state;
    else delete entry[":hover"];
  }
  if (Object.keys(entry).length) source[target] = entry;
  else delete source[target];
  return Object.keys(source).length ? source : null;
}
export function setElementTextColor(
  raw: unknown,
  target: ElementTarget,
  value: unknown,
  hover = false,
): Record<string, unknown> | null {
  return setElementColor(raw, target, "text", value, hover);
}
export function resetElement(raw: unknown, target: ElementTarget): Record<string, unknown> | null {
  const source = { ...borderRecord(raw) };
  const entry = { ...borderRecord(source[target]) };
  const clear = (state: Record<string, unknown>, fields: readonly string[]) => {
    const color = { ...borderRecord(state.color) };
    for (const field of fields) delete color[field];
    if (Object.keys(color).length) state.color = color;
    else delete state.color;
  };
  clear(entry, target === "link" ? ["text"] : ["text", "background", "gradient"]);
  if (target === "link" && entry[":hover"]) {
    const hover = { ...borderRecord(entry[":hover"]) };
    clear(hover, ["text"]);
    if (Object.keys(hover).length) entry[":hover"] = hover;
    else delete entry[":hover"];
  }
  if (Object.keys(entry).length) source[target] = entry;
  else delete source[target];
  return Object.keys(source).length ? source : null;
}
/** 入口只按宿主声明开放；旧引用/评论表单保持原有目标。 */
export function editableElementTargets(definition: BlockDefinition): readonly ElementTarget[] {
  const declared = definition.supports?.elementColors ?? [];
  if (declared.length)
    return ELEMENT_TARGETS.filter(
      (target) =>
        declared.includes(target) || (/^h[1-6]$/.test(target) && declared.includes("heading")),
    );
  return definition.attributes.elements &&
    ["core/quote", "core/post-comments-form"].includes(definition.name)
    ? ELEMENT_TARGETS.filter((target) => target !== "button")
    : [];
}

export function elementSelectors(scope: string, target: "link" | "heading" | "button"): string {
  return target === "link"
    ? `${scope} a:where(:not(.np-button,.wp-element-button,.wp-block-button__link))`
    : target === "button"
      ? `${scope} :is(.np-button,.wp-element-button,.wp-block-button__link)`
      : [1, 2, 3, 4, 5, 6].map((n) => `${scope} h${n}`).join(",");
}
export function scopedElements(
  raw: unknown,
  canvasPrefix?: string,
): { className: string; stylesheet: string } | null {
  if (canvasPrefix !== undefined && canvasPrefix !== ".npe-canvas") return null;
  const source = normalizeElements(raw);
  if (!source) return null;
  let template = "";
  const rule = (selector: string, colors: Partial<Record<ElementField, string>> | undefined) => {
    if (colors)
      template += `${selector}{${Object.entries(colors)
        .map(
          ([key, value]) =>
            `${key === "gradient" ? "background-image" : key === "text" ? "color" : "background-color"}:${key === "gradient" ? gradientCss(value) : elementColor(value)}`,
        )
        .join(";")}}`;
  };
  for (const target of ELEMENT_TARGETS) {
    const entry = source[target];
    if (!entry) continue;
    const selector =
      target === "link" || target === "heading" || target === "button"
        ? elementSelectors("&", target)
        : `& ${target}`;
    rule(selector, entry.color);
    if (target === "link") {
      const self = "&:where(a:not(.np-button,.wp-element-button,.wp-block-button__link))";
      rule(self, entry.color);
      rule(selector + ":hover", entry[":hover"]?.color);
      rule(self + ":hover", entry[":hover"]?.color);
    }
  }
  const className = blockCssScopeName("elements|" + template);
  return {
    className,
    stylesheet: template.replaceAll("&", `${canvasPrefix ? canvasPrefix + " " : ""}.${className}`),
  };
}
