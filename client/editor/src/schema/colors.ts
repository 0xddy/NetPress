/** 颜色能力的预设与自定义属性；与服务端 BlockColors 使用相同优先级。 */
import type { BlockDefinition } from "./definitions";
import { parseGradient } from "./gradient";

export const COLOR_ATTRIBUTES = [
  "backgroundColor",
  "customBackgroundColor",
  "textColor",
  "customTextColor",
] as const;

export function isColorSlug(value: unknown): value is string {
  return typeof value === "string" && /^[a-z0-9][a-z0-9-]*$/.test(value) && value === value.trim();
}

export function isCustomColor(value: unknown): value is string {
  return (
    typeof value === "string" &&
    /^#(?:[\da-f]{3,4}|[\da-f]{6}|[\da-f]{8})$/i.test(value) &&
    value === value.trim()
  );
}

export function supportsGradient(definition: BlockDefinition): boolean {
  return definition.supports?.gradients === true || (definition.supports?.backgroundColor === true && !!definition.attributes.customGradient);
}

/** 同一颜色的两个字段共同受动态绑定控制。 */
export function colorCounterpart(name: string): string | undefined {
  switch (name) {
    case "gradient":
      return "customGradient";
    case "customGradient":
      return "gradient";
    case "textColor":
      return "customTextColor";
    case "customTextColor":
      return "textColor";
    case "backgroundColor":
      return "customBackgroundColor";
    case "customBackgroundColor":
      return "backgroundColor";
    case "overlayTextColor":
      return "customOverlayTextColor";
    case "customOverlayTextColor":
      return "overlayTextColor";
    case "overlayBackgroundColor":
      return "customOverlayBackgroundColor";
    case "customOverlayBackgroundColor":
      return "overlayBackgroundColor";
    default:
      return undefined;
  }
}

export function colorAttrs(
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>>,
  inlinePresets = false,
): {
  readonly classes: readonly string[];
  readonly style: string | null;
} {
  const classes: string[] = [];
  const declarations: string[] = [];
  const supported = supportsGradient(definition);
  const presetGradient = supported && isColorSlug(attrs.gradient) ? attrs.gradient : null;
  const customGradient =
    supported && !presetGradient && parseGradient(attrs.customGradient)
      ? attrs.customGradient
      : null;
  const add = (
    supported: boolean | undefined,
    presetName: string,
    customName: string,
    marker: string,
    property: string,
  ) => {
    if (!supported) return;
    const preset = attrs[presetName],
      custom = attrs[customName];
    const separatorColor = definition.name === "core/separator" && property === "background-color";
    if (isColorSlug(preset)) {
      if (inlinePresets || (property === "color" && preset === "text"))
        declarations.push(`${property}:var(--np-color-${preset})`);
      if (separatorColor && (inlinePresets || preset === "text"))
        declarations.push(`color:var(--np-color-${preset})`);
      classes.push(marker);
      if (
        property !== "background-color" ||
        (!customGradient && !(separatorColor && presetGradient))
      )
        classes.push(`has-${preset}-${property}`);
      if (separatorColor) classes.push("has-text-color", `has-${preset}-color`);
    } else if (isCustomColor(custom)) {
      classes.push(marker);
      declarations.push(`${property}:${custom}`);
      if (separatorColor) {
        classes.push("has-text-color");
        declarations.push(`color:${custom}`);
      }
    }
  };
  add(
    definition.supports?.backgroundColor,
    "backgroundColor",
    "customBackgroundColor",
    "has-background",
    "background-color",
  );
  add(definition.supports?.textColor, "textColor", "customTextColor", "has-text-color", "color");
  if (supported) {
    if (presetGradient || customGradient) {
      const replacesBackground = ["core/table", "core/post-title", "core/post-excerpt", "core/read-more",
        "core/post-author", "core/post-author-name", "core/post-author-biography", "core/post-terms"].includes(definition.name);
      const property = inlinePresets && replacesBackground ? "background" : "background-image";
      if (presetGradient && inlinePresets && definition.name !== "core/separator")
        declarations.push(`${property}:var(--wp--preset--gradient--${presetGradient})`);
      else if (presetGradient) classes.push(`has-${presetGradient}-gradient-background`);
      else if (definition.name !== "core/separator")
        declarations.push(`${property}:${customGradient}`);
      if (!classes.includes("has-background")) classes.push("has-background");
    }
  }
  // 设备或状态上的纯色需要覆盖基础层的渐变。
  if (inlinePresets && !presetGradient && !customGradient &&
      declarations.some((value) => value.startsWith("background-color:")))
    declarations.push("background-image:none");
  return { classes, style: declarations.length ? declarations.join(";") : null };
}
