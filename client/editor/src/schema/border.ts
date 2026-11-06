/** 与 SDK BlockBorder 共用的安全边框投影；只允许数值、线型及颜色，不读取资源。 */
import type { BlockDefinition } from "./definitions";
import { isCustomColor } from "./colors";

export const BORDER_ATTRIBUTES = [
  "border",
  "borderTop",
  "borderRight",
  "borderBottom",
  "borderLeft",
  "borderRadius",
] as const;
export type BorderAttribute = (typeof BORDER_ATTRIBUTES)[number];
export const BORDER_CORNERS = ["topLeft", "topRight", "bottomLeft", "bottomRight"] as const;
export function borderRecord(value: unknown): Record<string, unknown> {
  return value !== null && typeof value === "object" && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : {};
}
export function isBorderLength(value: unknown): value is string {
  return (
    typeof value === "string" &&
    value.length <= 64 &&
    /^(?:0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh|%))$/.test(value) &&
    value === value.trim()
  );
}
export function borderColor(value: unknown): string | null {
  if (typeof value !== "string" || value.length > 256 || value !== value.trim()) return null;
  if (isCustomColor(value)) return value;
  const preset =
    /^(?:var:preset\|color\|([a-z0-9][a-z0-9-]*)|var\(--np-color-([a-z0-9][a-z0-9-]*)\))$/.exec(
      value,
    );
  return preset ? `var(--np-color-${preset[1] ?? preset[2]})` : null;
}
export function borderAttributes(definition: BlockDefinition): BorderAttribute[] {
  const controls = definition.supports?.borderControls;
  if (controls?.length)
    return [
      ...(controls.some((name) => ["color", "width", "style"].includes(name))
        ? BORDER_ATTRIBUTES.slice(0, 5)
        : []),
      ...(controls.includes("radius") ? (["borderRadius"] as const) : []),
    ];
  return BORDER_ATTRIBUTES.filter((name) => definition.attributes[name]?.type === "object");
}
export function borderBindingBlocked(
  name: string,
  bindings: Readonly<Record<string, unknown>>,
): boolean {
  return name === "border"
    ? BORDER_ATTRIBUTES.slice(0, 5).some((key) => !!bindings[key])
    : !!bindings[name] || (name !== "borderRadius" && !!bindings.border);
}
/** 复制时仅保留 SDK 接受的字段和值，扩展元数据不作为 CSS 复制。 */
export function safeBorderRecord(name: string, value: unknown): Record<string, string> | null {
  const record = borderRecord(value),
    result: Record<string, string> = {};
  for (const key of name === "borderRadius"
    ? ["all", ...BORDER_CORNERS]
    : ["color", "style", "width"]) {
    const entry = record[key];
    if (
      (key === "color" && borderColor(entry)) ||
      (key === "style" &&
        typeof entry === "string" &&
        ["solid", "dashed", "dotted", "none"].includes(entry)) ||
      ((key === "width" || name === "borderRadius") && isBorderLength(entry))
    )
      result[key] = entry as string;
  }
  return Object.keys(result).length ? result : null;
}
export function borderDeclarations(
  attrs: Readonly<Record<string, unknown>>,
): Record<string, string> {
  const result: Record<string, string> = {};
  const addEdge = (name: string) => {
    const prefix = name.replace(/[A-Z]/g, (letter) => `-${letter.toLowerCase()}`);
    const edge = safeBorderRecord(name, attrs[name]);
    if (edge?.color) result[`${prefix}-color`] = borderColor(edge.color)!;
    if (edge?.style) result[`${prefix}-style`] = edge.style;
    if (edge?.width) result[`${prefix}-width`] = edge.width;
  };
  addEdge("border");
  const radius = safeBorderRecord("borderRadius", attrs.borderRadius);
  for (const key of ["all", ...BORDER_CORNERS]) {
    if (radius?.[key])
      result[
        key === "all"
          ? "border-radius"
          : `border-${key.replace(/[A-Z]/g, (letter) => `-${letter.toLowerCase()}`)}-radius`
      ] = radius[key]!;
  }
  for (const name of BORDER_ATTRIBUTES.slice(1, 5)) addEdge(name);
  return result;
}
