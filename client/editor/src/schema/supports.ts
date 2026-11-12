/**
 * supports 的隐含属性（第 6 周）：区块定义的 attributes 之外，服务端包装层还认 align / backgroundColor / textColor /
 * padding / marginTop / marginBottom / anchor / className / style。这里给出：哪些隐含属性要进 ProseMirror 节点属性与存储，
 * 以及画布上节点的 class / id（与 src/NetPress.Blocks/BlockWrapper.cs 的 Build 一致，所见即所得靠它）。
 */
import type { BlockDefinition } from "./definitions";
import { blockCssDeclarations, isBlockCssScopeClass, scopedBlockCss } from "./block-css";
import { colorAttrs } from "./colors";
import { backgroundStyle } from "./background";
import { elementTextColor, scopedElements } from "./elements";
import { borderAttributes, borderDeclarations } from "./border";
import { shadowCss } from "./shadow";
import { spacingAttributes, spacingAttrs } from "./spacing";
import { containerAspectRatio, dimensionAttributes, dimensionStyle } from "./dimensions";
import {
  blockGapValue,
  blockGapAxesStyle,
  flexItemStyle,
  buttonGapStyle,
  layoutAttributes,
  layoutStyle,
  readGridSpan,
} from "./layout";
import { typographyAttributes, canvasTypographyStyle } from "./typography";
import { viewportStyleClass } from "./viewport-css";

const SLUG = /^[a-z0-9][a-z0-9-]*$/;
const CLASS_TOKEN = /^[A-Za-z_][A-Za-z0-9_-]*$/;
const INVALID_ANCHOR_CHARACTER = /[\s#\p{Cc}]/u;

/** 锚点合法吗（页内链接用的 id）。 */
export function isAnchor(value: string): boolean {
  return value.length > 0 && !INVALID_ANCHOR_CHARACTER.test(value);
}

/** 将输入中的空白、片段分隔符和控制字符改为连字符。 */
export function normalizeAnchor(value: string): string | null {
  return value.replace(/[\s#\p{Cc}]/gu, "-") || null;
}

/** 自定义类合法吗（空格分开的 token）。 */
export function isClassName(value: string): boolean {
  return value
    .trim()
    .split(/\s+/)
    .every((token) => token === "" || CLASS_TOKEN.test(token));
}

/** 这个定义支持自定义类吗（服务端缺省支持；本地镜像没有 supports 也算支持）。 */
export function supportsClassName(definition: BlockDefinition): boolean {
  return definition.supports?.className !== false;
}

/**
 * 定义的 attributes 之外还要带的隐含属性名（按固定顺序，存储时也按这个顺序）。
 * `align` 只在定义自己没有 align 属性而 supports 有对齐时才算隐含。`style`（样式变体）总带着。
 */
export function supportAttributes(definition: BlockDefinition): string[] {
  const supports = definition.supports;
  const names: string[] = [];
  if (supports?.elementColors?.length) names.push("elements");
  if (supports?.shadow) names.push("shadow");
  if (supports?.borderControls?.length) names.push(...borderAttributes(definition));
  if (supports?.gradients) names.push("gradient", "customGradient");
  if (supports?.aspectRatio) names.push("aspectRatio");
  if (!("align" in definition.attributes) && supports?.align && supports.align.length > 0)
    names.push("align");
  if (supports?.backgroundColor) names.push("backgroundColor", "customBackgroundColor");
  if (supports?.textColor) names.push("textColor", "customTextColor");
  // 每个区块都可以成为 Flex 或 Grid 的直接子项。
  names.push(...typographyAttributes(definition), "viewportStyles");
  names.push(...spacingAttributes(definition));
  names.push(...dimensionAttributes(definition));
  names.push(...layoutAttributes(definition));
  if (supports?.anchor) names.push("anchor");
  if (supportsClassName(definition)) names.push("className");
  names.push("style", "lock", "templateLock", "gridSpan", "gridPosition", "flexItem");
  return names;
}

function text(attrs: Readonly<Record<string, unknown>>, name: string): string | null {
  const value = attrs[name];
  return typeof value === "string" && value !== "" ? value : null;
}

/** 画布节点的 class 与 id（与前台包装层相同的类名，主题样式表才认得）。 */
export function wrapperAttrs(
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>>,
): { readonly class: string | null; readonly id: string | null; readonly style: string | null } {
  const supports = definition.supports;
  const table = definition.name === "core/table";
  const classes: string[] = [];
  const supportsElements = !!definition.attributes.elements || !!supports?.elementColors?.length;
  if (supports?.fitText && attrs.fitText === true) classes.push("has-fit-text");
  const ratio = supports?.aspectRatio ? containerAspectRatio(attrs.aspectRatio) : null;
  if (ratio !== null && ratio !== "auto") classes.push("has-aspect-ratio");
  const gridSpan = readGridSpan(attrs.gridSpan, attrs.gridPosition);
  if (gridSpan) classes.push(gridSpan.className);
  const layout = definition.name !== "core/cover" ? layoutStyle(definition, attrs) : null;
  const childGap =
    supports?.blockGap && !supports.layout && !supports.blockGapAxes ? blockGapValue(attrs) : null;
  if (layout) classes.push(`is-layout-${layout.mode}`, layout.className);
  const align = text(attrs, "align");
  if (align && align !== "none" && supports?.align?.includes(align) && SLUG.test(align))
    classes.push(`align${align}`);
  const hasWidth =
    (attrs.blockWidth === "wide" || attrs.blockWidth === "full") &&
    definition.attributes.blockWidth?.values?.includes(attrs.blockWidth);
  if (hasWidth) classes.push(`align${attrs.blockWidth}`);
  const colors = table ? { classes: [], style: null } : colorAttrs(definition, attrs);
  classes.push(...colors.classes);
  const spacing = spacingAttrs(definition, attrs);
  classes.push(...spacing.classes);
  const style = text(attrs, "style");
  if (style && SLUG.test(style) && definition.styles?.some((s) => s.name === style))
    classes.push(`is-style-${style}`);
  const custom = text(attrs, "className");
  if (supportsClassName(definition) && custom)
    for (const token of custom.trim().split(/\s+/))
      if (
        !(hasWidth && (token === "alignwide" || token === "alignfull")) &&
        token !== "has-fit-text" &&
        !(definition.attributes.customCss && token === "has-custom-css") &&
        !(supportsElements && token === "has-link-color") &&
        !isBlockCssScopeClass(token) &&
        CLASS_TOKEN.test(token)
      )
        classes.push(token);
  const imageTarget =
    definition.name === "core/image" || definition.name === "core/post-featured-image";
  const border = borderAttributes(definition).length ? borderDeclarations(attrs) : {};
  if (imageTarget && Object.keys(border).length) classes.push("has-custom-border");
  const borderColor = border["border-color"];
  if (borderColor && !imageTarget && !table) {
    classes.push("has-border-color");
    const preset = /^var\(--np-color-([a-z0-9][a-z0-9-]*)\)$/.exec(borderColor);
    if (preset) classes.push(`has-${preset[1]}-border-color`);
  }
  const css = !table && definition.attributes.customCss ? blockCssDeclarations(attrs.customCss) : null;
  const scoped = !table && definition.attributes.customCss ? scopedBlockCss(attrs.customCss) : null;
  if ((css || scoped) && !classes.includes("has-custom-css")) classes.push("has-custom-css");
  if (scoped) classes.push(scoped.className);
  const elements = supportsElements ? scopedElements(attrs.elements) : null;
  if (elements) classes.push(elements.className);
  const viewport = viewportStyleClass(definition, attrs);
  if (viewport) classes.push(viewport);
  if (supportsElements && elementTextColor(attrs.elements, "link")) classes.push("has-link-color");
  const anchor = text(attrs, "anchor");
  const id = supports?.anchor && anchor && isAnchor(anchor) ? anchor : null;
  return {
    class: classes.length > 0 ? classes.join(" ") : null,
    id,
    style:
      [
        canvasTypographyStyle(definition, attrs),
        !imageTarget && supports?.shadow && shadowCss(attrs.shadow)
          ? `box-shadow:${shadowCss(attrs.shadow)}`
          : null,
        colors.style,
        backgroundStyle(definition, attrs),
        spacing.style,
        dimensionStyle(definition, attrs),
        flexItemStyle(attrs.flexItem),
        childGap !== null ? `--np-child-block-gap:${childGap}` : null,
        supports?.blockGap && supports.blockGapAxes ? blockGapAxesStyle(attrs, definition.name === "core/gallery") : null,
        definition.name === "core/buttons" ? buttonGapStyle(attrs.buttonGap) : null,
        Object.entries(imageTarget || table ? {} : border)
          .map(([property, value]) => `${property}:${value}`)
          .join(";"),
        css,
      ]
        .filter(Boolean)
        .join(";") || null,
  };
}
