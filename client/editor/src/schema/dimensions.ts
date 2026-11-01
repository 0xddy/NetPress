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
