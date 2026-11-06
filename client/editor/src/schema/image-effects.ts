/** 图片边框和阴影属于 img，不能把说明文字或外层布局一并包进效果。 */
import type { BlockDefinition } from "./definitions";
import { borderAttributes, borderColor, borderDeclarations, isBorderLength } from "./border";
import { shadowCss, storedShadow } from "./shadow";

export function imageEffects(
  attrs: Readonly<Record<string, unknown>>,
  definition?: BlockDefinition,
): { className: string; style: string | null } {
  const classes: string[] = [];
  const border =
    !definition || borderAttributes(definition).length ? borderDeclarations(attrs) : {};
  const color = border["border-color"];
  if (color) {
    classes.push("has-border-color");
    const preset = /^var\(--np-color-([a-z0-9][a-z0-9-]*)\)$/.exec(color);
    if (preset) classes.push(`has-${preset[1]}-border-color`);
  }
  const declarations = Object.entries(border).map(([property, value]) => `${property}:${value}`);
  const shadow = !definition || definition.supports?.shadow ? shadowCss(attrs.shadow) : null;
  if (shadow) declarations.push(`box-shadow:${shadow}`);
  return {
    className: classes.join(" "),
    style: declarations.length ? declarations.join(";") : null,
  };
}

/** 从 HTML 读取图片效果；非法已知声明返回 null，尺寸等由调用方的独立白名单校验。 */
export function readImageEffects(image: Element): Record<string, unknown> | null {
  const attrs: Record<string, unknown> = {};
  const seen = new Set<string>();
  for (const declaration of (image.getAttribute("style") ?? "")
    .split(";")
    .filter((part) => part.trim())) {
    const colon = declaration.indexOf(":");
    if (colon < 1) return null;
    const property = declaration.slice(0, colon).trim().toLowerCase();
    const value = declaration.slice(colon + 1).trim();
    if (property !== "box-shadow" && !property.startsWith("border-")) continue;
    if (seen.has(property)) return null;
    seen.add(property);
    if (property === "box-shadow") {
      const shadow = storedShadow(value);
      if (shadow === null) return null;
      attrs.shadow = shadow;
      continue;
    }
    const radius = /^border-(?:(top-left|top-right|bottom-left|bottom-right)-)?radius$/.exec(
      property,
    );
    const edge = /^border-(?:(top|right|bottom|left)-)?(color|width|style)$/.exec(property);
    if (!radius && !edge) return null;
    const name = radius
      ? "borderRadius"
      : "border" + (edge![1] ? edge![1][0]!.toUpperCase() + edge![1].slice(1) : "");
    const key = radius
      ? radius[1]
        ? radius[1].replace(/-([a-z])/g, (_, letter: string) => letter.toUpperCase())
        : "all"
      : edge![2]!;
    let normalized = value;
    if (key === "color") {
      const preset = /^var\((?:--np-color-|--wp--preset--color--)([a-z0-9][a-z0-9-]*)\)$/.exec(
        value,
      );
      if (preset) normalized = `var:preset|color|${preset[1]}`;
      if (!borderColor(normalized)) return null;
    } else if (key === "style") {
      if (!["solid", "dashed", "dotted", "none"].includes(value)) return null;
    } else if (!isBorderLength(value)) return null;
    const record = (attrs[name] ??= {}) as Record<string, unknown>;
    record[key] = normalized;
  }
  if (!(attrs.border as Record<string, unknown> | undefined)?.color) {
    const preset = [...image.classList]
      .map((name) => /^has-([a-z0-9][a-z0-9-]*)-border-color$/.exec(name))
      .find(Boolean);
    if (preset)
      attrs.border = {
        ...(attrs.border as Record<string, unknown> | undefined),
        color: `var:preset|color|${preset[1]}`,
      };
  }
  return attrs;
}
