/** 最小尺寸与前台共用属性名和 CSS 值范围。 */
import type { BlockDefinition } from "./definitions";

export const MINIMUM_DIMENSIONS = ["minHeight", "minWidth"] as const;
export type MinimumDimension = (typeof MINIMUM_DIMENSIONS)[number];

export function dimensionAttributes(definition: BlockDefinition): MinimumDimension[] {
  return MINIMUM_DIMENSIONS.filter((name) => definition.supports?.[name]);
}

const LENGTH = /^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;

export function dimensionStyle(
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>>,
): string | null {
  const declarations: string[] = [];
  for (const name of dimensionAttributes(definition)) {
    const value = attrs[name];
    if (typeof value === "string" && value === value.trim() && LENGTH.test(value))
      declarations.push(`${name === "minHeight" ? "min-height" : "min-width"}:${value}`);
  }
  return declarations.join(";") || null;
}
/** 图片区块接受的 WordPress 比例；不把未知样式值交给浏览器。 */
export const IMAGE_ASPECT_RATIOS: readonly string[] = [
  "1",
  "4/3",
  "3/4",
  "3/2",
  "2/3",
  "16/9",
  "9/16",
];

export function imageAspectRatio(value: unknown): string | null {
  const ratio = typeof value === "string" ? value.replace(/\s+/g, "") : "";
  return IMAGE_ASPECT_RATIOS.includes(ratio) ? ratio : null;
}
