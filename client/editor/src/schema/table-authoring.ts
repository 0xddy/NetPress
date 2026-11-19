/** 表格颜色/边框作用于内层 table；figure 的作者排版、间距和身份由 wrapperAttrs 提供。 */
import { blockCssDeclarations, scopedBlockCss } from "./block-css";
import { borderAttributes, borderDeclarations } from "./border";
import { colorAttrs } from "./colors";
import type { BlockDefinition } from "./definitions";

export function tableAppearanceAttrs(
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>>,
): { readonly class: string | null; readonly style: string | null } {
  const colors = colorAttrs(definition, attrs);
  const classes = [...colors.classes];
  if (attrs.hasFixedLayout === true) classes.push("has-fixed-layout");
  const borders = borderAttributes(definition).length ? borderDeclarations(attrs) : {};
  const radius = borderAttributes(definition).includes("borderRadius");
  const border = Object.entries(borders).filter(([name]) => radius || !name.includes("radius"));
  if (borders["border-color"]) {
    classes.push("has-border-color");
    const preset = /^var\(--np-color-([a-z0-9][a-z0-9-]*)\)$/.exec(borders["border-color"]);
    if (preset) classes.push(`has-${preset[1]}-border-color`);
  }
  const css = definition.attributes.customCss ? blockCssDeclarations(attrs.customCss) : null;
  const scoped = definition.attributes.customCss ? scopedBlockCss(attrs.customCss) : null;
  if (css || scoped) classes.push("has-custom-css");
  if (scoped) classes.push(scoped.className);
  return {
    class: classes.length ? classes.join(" ") : null,
    style:
      [
        colors.style,
        attrs.hasFixedLayout === true ? "table-layout:fixed" : null,
        border.map(([name, value]) => `${name}:${value}`).join(";"),
        css,
      ]
        .filter(Boolean)
        .join(";") || null,
  };
}
