import { borderDeclarations } from "../schema/border";
import type { ThemePalette } from "../inspector/controls/types";

const edges = ["border", "borderTop", "borderRight", "borderBottom", "borderLeft"] as const;
const corners = ["all", "topLeft", "topRight", "bottomRight", "bottomLeft"] as const;
const parts = ["width", "style", "color"] as const;
export const borderRows = [...edges, "borderRadius"] as const;
export type BorderRow = (typeof borderRows)[number];
export type BorderKey =
  | `${(typeof edges)[number]}${Capitalize<(typeof parts)[number]>}`
  | "borderRadius"
  | "borderTopLeftRadius"
  | "borderTopRightRadius"
  | "borderBottomRightRadius"
  | "borderBottomLeftRadius";
type Values = Partial<Record<BorderKey, string>>;
const capped = (key: string) => key[0]!.toUpperCase() + key.slice(1);
const propertyName = (row: BorderRow, part: string): BorderKey =>
  (row === "borderRadius"
    ? part === "all"
      ? row
      : "border" + capped(part) + "Radius"
    : row + capped(part)) as BorderKey;

export const borderFields = Object.fromEntries(borderRows.map((row) => [row, [row]])) as Record<
  BorderRow,
  string[]
>;
export const borderCss = Object.fromEntries(
  borderRows.flatMap((row) =>
    (row === "borderRadius" ? corners : parts).map((part) => {
      const name = propertyName(row, part);
      return [name, name.replace(/[A-Z]/g, (letter) => "-" + letter.toLowerCase())];
    }),
  ),
) as Record<BorderKey, string>;

export function isBorderRow(id: string): id is BorderRow {
  return Object.hasOwn(borderFields, id);
}

export function borderReviewValues(
  attrs: Readonly<Record<string, unknown>>,
  row: BorderRow,
): Values | null {
  const record = attrs[row];
  if (!record || typeof record !== "object" || Array.isArray(record)) return null;
  const accepted: readonly string[] = row === "borderRadius" ? corners : parts;
  // 原节点还有无法呈现在这一行的扩展数据时，不允许将整份记录从本块清除。
  if (Object.keys(record).some((key) => !accepted.includes(key))) return null;
  const css = borderDeclarations({ [row]: record });
  const result: Values = {};
  let any = false;
  for (const part of accepted) {
    const name = propertyName(row, part);
    const value = css[borderCss[name]];
    if (!value && (record as Record<string, unknown>)[part] != null) return null;
    result[name] = value ?? "";
    any ||= !!value;
  }
  return any ? result : null;
}

export function describeBorder(row: BorderRow, values: Values, palette: ThemePalette): string {
  const part = (field: string) => values[propertyName(row, field)];
  if (row === "borderRadius") {
    const individual = corners.slice(1).map((corner) => part(corner));
    return individual.some(Boolean)
      ? individual
          .map((value) => value || part("all"))
          .filter(Boolean)
          .join(" ")
      : part("all") || "—";
  }
  const width = part("width"),
    style = part("style"),
    color = part("color");
  if (!width && !style && !color) return "—";
  const slug = color?.match(/^var\(--np-color-([a-z0-9-]+)\)$/)?.[1] ?? color;
  const label = palette.colors.find((item) => item.slug === slug)?.name ?? color;
  return [width, style || "solid", label].filter(Boolean).join(" ");
}
